//! Reading a GitHub release for the apps' own update check. The Mac and Linux apps fetch
//! `releases/latest` of [`REPOSITORY`] themselves and hand the answer here; the Windows app has the
//! same rules in C# (`Updater.cs`).

use serde_json::Value;

/// The repository whose releases the apps update from.
pub const REPOSITORY: &str = "satyasootar/openboard";

/// A published release newer than the running app, with the download for this platform.
#[derive(Debug, Clone, PartialEq, Eq, uniffi::Record)]
pub struct AppUpdate {
    pub version: String,
    pub download_url: String,
    /// The download's SHA-256 as GitHub reports it, in hex; empty when it reports none.
    pub sha256: String,
    pub page_url: String,
}

/// Where the app asks for the newest release.
#[uniffi::export]
pub fn latest_release_url() -> String {
    format!("https://api.github.com/repos/{REPOSITORY}/releases/latest")
}

/// The update in GitHub's answer for `releases/latest`, or none: a draft or prerelease, a version
/// that isn't newer than `current`, a release without the file named `asset`, or a download that
/// isn't one of this repository's release downloads.
#[uniffi::export]
pub fn newer_release(release_json: String, current: String, asset: String) -> Option<AppUpdate> {
    let release: Value = serde_json::from_str(&release_json).ok()?;
    if release["draft"] == true || release["prerelease"] == true {
        return None;
    }
    let tag = release["tag_name"].as_str()?.trim_start_matches(['v', 'V']);
    if numbers(tag)? <= numbers(&current)? {
        return None;
    }
    let found = release["assets"].as_array()?.iter().find(|a| a["name"] == asset.as_str())?;
    let download_url = found["browser_download_url"].as_str()?;
    if !download_url.starts_with(&format!("https://github.com/{REPOSITORY}/releases/download/")) {
        return None;
    }
    let digest = found["digest"].as_str().unwrap_or_default();
    let sha256 = digest.strip_prefix("sha256:").unwrap_or_default().to_ascii_lowercase();
    let page = format!("https://github.com/{REPOSITORY}/releases");
    Some(AppUpdate {
        version: tag.to_string(),
        download_url: download_url.to_string(),
        sha256,
        page_url: release["html_url"].as_str().unwrap_or(&page).to_string(),
    })
}

/// `0.3.0` as `[0, 3, 0, 0]`: four numbers, so `0.3` and `0.3.0` are the same version. What follows
/// a `+` or `-` (a build's commit, a prerelease name) doesn't count.
fn numbers(version: &str) -> Option<[u64; 4]> {
    let plain = version.trim().split(['+', '-']).next()?;
    let mut parts = [0u64; 4];
    let mut count = 0;
    for part in plain.split('.') {
        *parts.get_mut(count)? = part.parse().ok()?;
        count += 1;
    }
    (count > 0).then_some(parts)
}

#[cfg(test)]
mod tests {
    use super::*;

    fn release(tag: &str, asset: &str, extra: &str) -> String {
        format!(
            r#"{{"tag_name":"{tag}","html_url":"https://github.com/{REPOSITORY}/releases/tag/{tag}"{extra},
            "assets":[{{"name":"{asset}","digest":"sha256:ABC123",
            "browser_download_url":"https://github.com/{REPOSITORY}/releases/download/{tag}/{asset}"}}]}}"#
        )
    }

    fn check(json: &str, current: &str) -> Option<AppUpdate> {
        newer_release(json.into(), current.into(), "OpenBoard-linux-x86_64.tar.gz".into())
    }

    #[test]
    fn a_newer_release_with_this_platforms_file_is_an_update() {
        let update = check(&release("v0.4.0", "OpenBoard-linux-x86_64.tar.gz", ""), "0.3.0+abc1234").unwrap();
        assert_eq!(update.version, "0.4.0");
        assert_eq!(update.sha256, "abc123");
        assert!(update.download_url.ends_with("/v0.4.0/OpenBoard-linux-x86_64.tar.gz"));
        assert!(update.page_url.ends_with("/releases/tag/v0.4.0"));
    }

    #[test]
    fn what_is_not_an_update() {
        let asset = "OpenBoard-linux-x86_64.tar.gz";
        assert_eq!(check(&release("v0.3.0", asset, ""), "0.3.0"), None, "the same version");
        assert_eq!(check(&release("v0.3", asset, ""), "0.3.0"), None, "the same version, written shorter");
        assert_eq!(check(&release("v0.2.9", asset, ""), "0.3.0"), None, "an older version");
        assert!(check(&release("v0.10.0", asset, ""), "0.9.0").is_some(), "numbers, not text");
        assert_eq!(check(&release("v0.4.0", asset, r#","draft":true"#), "0.3.0"), None, "a draft");
        assert_eq!(check(&release("v0.4.0", asset, r#","prerelease":true"#), "0.3.0"), None, "a prerelease");
        assert_eq!(check(&release("v0.4.0", "OpenBoard.dmg", ""), "0.3.0"), None, "no file for this platform");
        assert_eq!(check(&release("nightly", asset, ""), "0.3.0"), None, "a tag that is no version");
        assert_eq!(check("not json", "0.3.0"), None);
        let elsewhere = release("v0.4.0", asset, "")
            .replace("github.com/satyasootar/openboard/releases/download", "example.com/files");
        assert_eq!(check(&elsewhere, "0.3.0"), None, "a download from somewhere else");
    }
}
