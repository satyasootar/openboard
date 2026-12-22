//! The app's own updates, from the GitHub releases of `openboard_core::update::REPOSITORY`: ask for
//! the newest release, and when it is newer download its archive, check it, put its `openboard` in
//! place of this one, and start again. The rules for reading a release are the core's.
//!
//! It runs `curl`, `sha256sum`, and `tar` rather than carrying an HTTP client, TLS, and gzip in the
//! binary: every desktop this runs on has them.

use std::ffi::OsStr;
use std::path::Path;
use std::process::Command;

use gtk::prelude::*;
use gtk::{gio, glib};
use gtk4 as gtk;
use openboard_core::update::{AppUpdate, latest_release_url, newer_release};

use crate::{A, dialogs, ui};

/// The version a release build stamps in (`OPENBOARD_VERSION`, set by `release.yml`).
const STAMPED: Option<&str> = option_env!("OPENBOARD_VERSION");
const ASSET: &str = "OpenBoard-linux-x86_64.tar.gz";

pub fn version() -> &'static str {
    STAMPED.unwrap_or(env!("CARGO_PKG_VERSION"))
}

/// Whether the launch should look for an update: a release build (one built from the source has no
/// version to compare and would be replaced by a download), the setting on, not yet today, and not
/// while trying things out on another store.
pub fn due(app: &A) -> bool {
    let s = app.st.borrow();
    STAMPED.is_some() && s.updates && s.checked != ui::today() && std::env::var_os("OPENBOARD_STORE").is_none()
}

/// Looks for a newer release and offers it. `quiet` says nothing when there is none or the check fails.
pub fn check(app: &A, quiet: bool) {
    let a = app.clone();
    glib::spawn_future_local(async move {
        let found = gio::spawn_blocking(latest).await.unwrap_or_else(|_| Err("The check stopped.".into()));
        a.st.borrow_mut().checked = ui::today();
        a.save_settings();
        match found {
            Ok(Some(update)) => offer(&a, update),
            Ok(None) if !quiet => notice(&a, "OpenBoard is up to date", &format!("You have version {}.", version())),
            Err(error) if !quiet => notice(&a, "Couldn't check for updates", &error),
            _ => {}
        }
    });
}

fn notice(app: &A, message: &str, detail: &str) {
    gtk::AlertDialog::builder().message(message).detail(detail).modal(true).build().show(Some(&app.win));
}

fn offer(app: &A, update: AppUpdate) {
    let Ok(exe) = std::env::current_exe() else { return };
    let detail = format!(
        "You have version {}. OpenBoard downloads the new one, checks it, replaces {}, and starts again. Your data isn't touched.",
        version(),
        exe.display()
    );
    let a = app.clone();
    dialogs::confirm(
        app,
        &format!("OpenBoard {} is available", update.version),
        &detail,
        "Install and Restart",
        move || {
            let (a, update, exe) = (a.clone(), update.clone(), exe.clone());
            // ponytail: no progress bar; the archive is a few megabytes. Add one if the download grows.
            glib::spawn_future_local(async move {
                let (page, target) = (update.page_url.clone(), exe.clone());
                let done = gio::spawn_blocking(move || install(&update, &target)).await;
                match done.unwrap_or_else(|_| Err("The install stopped.".into())) {
                    Ok(()) => restart(&a, &exe),
                    Err(error) => notice(
                        &a,
                        "Couldn't install the update",
                        &format!("{error}\n\nYou can download it from {page}"),
                    ),
                }
            });
        },
    );
}

/// Starts the new program once this one has gone (a second copy would only wake this one), and quits.
fn restart(app: &A, exe: &Path) {
    let wait = r#"while kill -0 "$1" 2>/dev/null; do sleep 0.2; done; exec "$2""#;
    let started = Command::new("sh").args(["-c", wait, "sh", &std::process::id().to_string()]).arg(exe).spawn();
    if started.is_err() {
        notice(app, "The update is installed", "Start OpenBoard again to use it.");
    } else if let Some(application) = app.win.application() {
        application.quit();
    }
}

fn run(program: &str, args: &[&OsStr]) -> Result<String, String> {
    let output = Command::new(program).args(args).output().map_err(|error| format!("{program}: {error}"))?;
    if output.status.success() {
        Ok(String::from_utf8_lossy(&output.stdout).into_owned())
    } else {
        Err(format!("{program}: {}", String::from_utf8_lossy(&output.stderr).trim()))
    }
}

fn curl(args: &[&str]) -> Result<String, String> {
    let mut all: Vec<&OsStr> = ["--silent", "--show-error", "--location", "--max-time", "300"].map(OsStr::new).into();
    all.extend(args.iter().map(OsStr::new));
    run("curl", &all)
}

fn latest() -> Result<Option<AppUpdate>, String> {
    // The archive holds an x86-64 program.
    if !cfg!(target_arch = "x86_64") {
        return Ok(None);
    }
    let url = latest_release_url();
    let answer = curl(&["--header", "Accept: application/vnd.github+json", "--write-out", "\n%{http_code}", &url])?;
    let (json, code) = answer.rsplit_once('\n').unwrap_or((&answer, ""));
    match code {
        "200" => Ok(newer_release(json.into(), version().into(), ASSET.into())),
        // No release published yet.
        "404" => Ok(None),
        _ => Err(format!("GitHub answered {code}.")),
    }
}

fn install(update: &AppUpdate, exe: &Path) -> Result<(), String> {
    let folder = glib::user_cache_dir().join("OpenBoard/update");
    let _ = std::fs::remove_dir_all(&folder);
    std::fs::create_dir_all(&folder).map_err(|error| format!("{}: {error}", folder.display()))?;
    let archive = folder.join(ASSET);
    curl(&["--fail", "--output", &archive.to_string_lossy(), &update.download_url])?;
    replace(&archive, &update.sha256, exe)
}

/// Checks the archive against the release's SHA-256, unpacks it in its folder, and puts its
/// `openboard` in place of `exe`. A refused or broken archive leaves `exe` as it was.
fn replace(archive: &Path, sha256: &str, exe: &Path) -> Result<(), String> {
    let folder = archive.parent().ok_or("The download has no folder.")?;
    if !sha256.is_empty() {
        let sum = run("sha256sum", &[archive.as_os_str()])?;
        if !sum.split_whitespace().next().is_some_and(|sum| sum.eq_ignore_ascii_case(sha256)) {
            let _ = std::fs::remove_file(archive);
            return Err("The download doesn't match the release's checksum, so it wasn't installed.".into());
        }
    }
    run("tar", &[OsStr::new("-xzf"), archive.as_os_str(), OsStr::new("-C"), folder.as_os_str()])?;
    // A copy beside the old program, then a rename over it: the running one keeps its file until it
    // exits, and a copy that fails halfway changes nothing.
    let staged = exe.with_extension("new");
    std::fs::copy(folder.join("OpenBoard/openboard"), &staged)
        .and_then(|_| std::fs::rename(&staged, exe))
        .map_err(|error| format!("{}: {error}", exe.display()))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn an_archive_replaces_the_program_only_when_its_checksum_matches() {
        let folder = std::env::temp_dir().join(format!("openboard-update-test-{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&folder);
        std::fs::create_dir_all(folder.join("pack/OpenBoard")).unwrap();
        std::fs::write(folder.join("pack/OpenBoard/openboard"), "new").unwrap();
        let archive = folder.join(ASSET);
        run(
            "tar",
            &["-czf", archive.to_str().unwrap(), "-C", folder.join("pack").to_str().unwrap(), "OpenBoard"]
                .map(OsStr::new),
        )
        .unwrap();
        let sum = run("sha256sum", &[archive.as_os_str()]).unwrap();
        let sum = sum.split_whitespace().next().unwrap().to_uppercase();
        let exe = folder.join("openboard");
        std::fs::write(&exe, "old").unwrap();

        replace(&archive, &sum, &exe).unwrap();
        assert_eq!(std::fs::read_to_string(&exe).unwrap(), "new");

        std::fs::write(&exe, "old").unwrap();
        assert!(replace(&archive, &"0".repeat(64), &exe).unwrap_err().contains("checksum"));
        assert_eq!(std::fs::read_to_string(&exe).unwrap(), "old");
        assert!(!archive.exists(), "a refused download is deleted");
        let _ = std::fs::remove_dir_all(&folder);
    }
}
