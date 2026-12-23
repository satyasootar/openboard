//! Images attached to work items: files in a folder beside the store, `Screenshots/<project>/<task>/
//! <32 hex>.<ext>`, the same folder the Windows app has always pasted screenshots into.
//!
//! The folder is the source of truth: there is no table. The store records a History entry for each
//! image added or removed (`ProjectStore::add_attachment`), which names the actor and makes the apps
//! reload. Known ceiling: no captions or original file names, order is by file time, and export,
//! import, and sync leave images out. A table is worth it when one of those should carry them.

use std::path::{Path, PathBuf};

use crate::error::CoreError;

/// The largest image taken, in bytes.
pub const MAX_BYTES: u64 = 10 * 1024 * 1024;

/// One attached image.
#[derive(Debug, Clone, PartialEq, serde::Serialize)]
pub struct Attachment {
    /// Its file name, `<32 hex>.<ext>`: what `get_attachment` and `remove_attachment` take.
    pub name: String,
    pub path: String,
    pub size: u64,
    /// `image/png`, `image/jpeg`, `image/webp`, or `image/gif`.
    pub media_type: String,
}

/// An image's extension and media type from its first bytes; the file's name says nothing.
pub(crate) fn kind(bytes: &[u8]) -> Option<(&'static str, &'static str)> {
    if bytes.starts_with(&[0x89, b'P', b'N', b'G', 0x0D, 0x0A, 0x1A, 0x0A]) {
        Some(("png", "image/png"))
    } else if bytes.starts_with(&[0xFF, 0xD8, 0xFF]) {
        Some(("jpg", "image/jpeg"))
    } else if bytes.starts_with(b"GIF87a") || bytes.starts_with(b"GIF89a") {
        Some(("gif", "image/gif"))
    } else if bytes.len() >= 12 && &bytes[..4] == b"RIFF" && &bytes[8..12] == b"WEBP" {
        Some(("webp", "image/webp"))
    } else {
        None
    }
}

pub(crate) fn media_type(name: &str) -> Option<&'static str> {
    let (stem, extension) = name.rsplit_once('.')?;
    if stem.len() != 32 || !stem.bytes().all(|byte| byte.is_ascii_hexdigit()) {
        return None;
    }
    match extension {
        "png" => Some("image/png"),
        "jpg" => Some("image/jpeg"),
        "gif" => Some("image/gif"),
        "webp" => Some("image/webp"),
        _ => None,
    }
}

/// Where a store keeps its images: `Screenshots` beside `OpenBoard.sqlite`, `<file>.screenshots`
/// beside a store with another name (test stores share a folder). `None` for a store in memory.
pub(crate) fn root(store_path: &str) -> Result<PathBuf, CoreError> {
    let path = Path::new(store_path);
    let (Some(folder), Some(file)) = (path.parent(), path.file_name().and_then(|name| name.to_str())) else {
        return Err(CoreError::invalid("This store has no folder for images."));
    };
    if store_path == crate::store::IN_MEMORY {
        return Err(CoreError::invalid("This store has no folder for images."));
    }
    Ok(folder.join(if file.eq_ignore_ascii_case("OpenBoard.sqlite") {
        "Screenshots".to_string()
    } else {
        format!("{file}.screenshots")
    }))
}

/// A folder name for an id: the id itself when it is a UUID as the store writes them, otherwise its
/// SHA-256 in hex, so an imported id can never name a path.
pub(crate) fn key(id: &str) -> String {
    let uuid = id.len() == 36 && uuid::Uuid::try_parse(id).is_ok_and(|parsed| parsed.hyphenated().to_string() == id);
    if uuid { id.to_string() } else { sha256(id.as_bytes()).iter().map(|byte| format!("{byte:02X}")).collect() }
}

pub(crate) fn is_link(path: &Path) -> bool {
    std::fs::symlink_metadata(path).is_ok_and(|found| found.file_type().is_symlink())
}

/// The task's folder. None of the folders on the way may be a link (a junction, a symbolic link):
/// an image is never written or read through one.
fn folder(store_path: &str, project_id: &str, task_id: &str, create: bool) -> Result<PathBuf, CoreError> {
    let root = root(store_path)?;
    let project = root.join(key(project_id));
    let folder = project.join(key(task_id));
    for directory in [&root, &project, &folder] {
        if create {
            std::fs::create_dir_all(directory)?;
        }
        if is_link(directory) {
            return Err(CoreError::invalid("The images folder cannot be a link."));
        }
    }
    Ok(folder)
}

/// The first folder on the way to `path` that is a link (a junction, a symbolic link), if any.
/// macOS keeps `/tmp`, `/var`, and `/etc` as links into `/private`, and its temporary folder is
/// under `/var`: those three are the system's own and don't count.
pub(crate) fn linked_folder(path: &Path) -> Option<&Path> {
    path.ancestors().skip(1).find(|folder| {
        let system = cfg!(target_os = "macos") && ["/tmp", "/var", "/etc"].iter().any(|own| *folder == Path::new(own));
        !system && is_link(folder)
    })
}

/// Reads an image to attach and checks it: an absolute path to a PNG, JPEG, WebP, or GIF file (by
/// its first bytes) of at most 10 MB, not a link and not reached through a linked folder, so the
/// path names the one file that is read. Returns its bytes and the extension it gets.
pub(crate) fn check(source: &str) -> Result<(Vec<u8>, &'static str), CoreError> {
    let path = Path::new(source);
    if !path.is_absolute() {
        return Err(CoreError::invalid(format!("'{source}' is not an absolute path.")));
    }
    let found =
        std::fs::symlink_metadata(path).map_err(|_| CoreError::invalid(format!("There is no file at '{source}'.")))?;
    if found.file_type().is_symlink() {
        return Err(CoreError::invalid(format!("'{source}' is a link. Give the path of the image itself.")));
    }
    if let Some(folder) = linked_folder(path) {
        return Err(CoreError::invalid(format!(
            "'{source}' goes through '{}', which is a link to another folder. Give the path the image is really at.",
            folder.display()
        )));
    }
    if !found.is_file() {
        return Err(CoreError::invalid(format!("'{source}' is not a file.")));
    }
    if found.len() > MAX_BYTES {
        return Err(CoreError::invalid(format!(
            "'{source}' is {:.1} MB. An image can be 10 MB at most.",
            found.len() as f64 / (1024.0 * 1024.0)
        )));
    }
    let bytes =
        std::fs::read(path).map_err(|error| CoreError::invalid(format!("Couldn't read '{source}': {error}")))?;
    match kind(&bytes) {
        Some((extension, _)) => Ok((bytes, extension)),
        None => Err(CoreError::invalid(format!("'{source}' is not a PNG, JPEG, WebP, or GIF image."))),
    }
}

fn attachment(path: PathBuf) -> Option<(std::time::SystemTime, Attachment)> {
    let name = path.file_name()?.to_str()?.to_string();
    let media_type = media_type(&name)?;
    let found = std::fs::symlink_metadata(&path).ok()?;
    if !found.is_file() {
        return None;
    }
    let made = found.created().or_else(|_| found.modified()).unwrap_or(std::time::UNIX_EPOCH);
    let attachment = Attachment {
        name,
        path: path.to_string_lossy().into_owned(),
        size: found.len(),
        media_type: media_type.into(),
    };
    Some((made, attachment))
}

/// The task's images, newest first.
pub(crate) fn list(store_path: &str, project_id: &str, task_id: &str) -> Result<Vec<Attachment>, CoreError> {
    let folder = folder(store_path, project_id, task_id, false)?;
    let Ok(entries) = std::fs::read_dir(&folder) else { return Ok(Vec::new()) };
    let mut found: Vec<_> = entries.filter_map(|entry| attachment(entry.ok()?.path())).collect();
    found.sort_by(|a, b| b.0.cmp(&a.0).then_with(|| a.1.name.cmp(&b.1.name)));
    Ok(found.into_iter().map(|(_, attachment)| attachment).collect())
}

/// Copies the image at `source` into the task's folder: written as a temporary file, then renamed,
/// so a failure leaves nothing behind and a reader never sees half an image.
pub(crate) fn add(store_path: &str, project_id: &str, task_id: &str, source: &str) -> Result<Attachment, CoreError> {
    let (bytes, extension) = check(source)?;
    let folder = folder(store_path, project_id, task_id, true)?;
    let stem = uuid::Uuid::new_v4().simple().to_string();
    let pending = folder.join(format!("{stem}.tmp"));
    let path = folder.join(format!("{stem}.{extension}"));
    let written = std::fs::write(&pending, &bytes).and_then(|()| std::fs::rename(&pending, &path));
    if let Err(error) = written {
        let _ = std::fs::remove_file(&pending);
        return Err(error.into());
    }
    attachment(path).map(|(_, attachment)| attachment).ok_or_else(|| CoreError::invalid("The image wasn't saved."))
}

fn named(store_path: &str, project_id: &str, task_id: &str, name: &str) -> Result<Attachment, CoreError> {
    // The name is checked before it is joined to a path, so `..\other.png` names nothing.
    let known = media_type(name).is_some();
    let found = if known { list(store_path, project_id, task_id)? } else { Vec::new() };
    found
        .into_iter()
        .find(|attachment| attachment.name == name)
        .ok_or_else(|| CoreError::invalid(format!("This item has no image '{name}'.")))
}

/// One image and its bytes.
pub(crate) fn read(
    store_path: &str,
    project_id: &str,
    task_id: &str,
    name: &str,
) -> Result<(Attachment, Vec<u8>), CoreError> {
    let attachment = named(store_path, project_id, task_id, name)?;
    let bytes = std::fs::read(&attachment.path)?;
    Ok((attachment, bytes))
}

pub(crate) fn remove(store_path: &str, project_id: &str, task_id: &str, name: &str) -> Result<(), CoreError> {
    let attachment = named(store_path, project_id, task_id, name)?;
    Ok(std::fs::remove_file(attachment.path)?)
}

/// Deletes a deleted task's folder, or with no task a deleted project's. Errors are ignored: the
/// rows are already gone, and files left behind do no harm.
pub(crate) fn remove_folder(store_path: &str, project_id: &str, task_id: Option<&str>) {
    let Ok(root) = root(store_path) else { return };
    let project = root.join(key(project_id));
    let folder = task_id.map_or(project.clone(), |task_id| project.join(key(task_id)));
    if [&root, &project, &folder].into_iter().any(|directory| is_link(directory)) {
        return;
    }
    let _ = std::fs::remove_dir_all(folder);
}

/// The bytes a project's images take, for Settings.
pub(crate) fn project_bytes(store_path: &str, project_id: &str) -> u64 {
    let Ok(root) = root(store_path) else { return 0 };
    let Ok(tasks) = std::fs::read_dir(root.join(key(project_id))) else { return 0 };
    let files = tasks.filter_map(Result::ok).filter(|task| !is_link(&task.path())).filter_map(|task| {
        let files = std::fs::read_dir(task.path()).ok()?;
        Some(files.filter_map(Result::ok).filter_map(|file| std::fs::symlink_metadata(file.path()).ok()))
    });
    files.flatten().filter(|found| found.is_file()).map(|found| found.len()).sum()
}

/// Base64, for an image sent to an MCP client.
pub(crate) fn base64(bytes: &[u8]) -> String {
    const ALPHABET: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    let mut text = String::with_capacity(bytes.len().div_ceil(3) * 4);
    for chunk in bytes.chunks(3) {
        let group = u32::from(chunk[0]) << 16
            | u32::from(chunk.get(1).copied().unwrap_or(0)) << 8
            | u32::from(chunk.get(2).copied().unwrap_or(0));
        for position in 0..4 {
            if position <= chunk.len() {
                text.push(ALPHABET[(group >> (18 - 6 * position) & 63) as usize] as char);
            } else {
                text.push('=');
            }
        }
    }
    text
}

/// SHA-256 (FIPS 180-4), for `key`: the folder names the Windows app gave ids that aren't UUIDs.
pub(crate) fn sha256(message: &[u8]) -> [u8; 32] {
    const K: [u32; 64] = [
        0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5, 0xd807aa98,
        0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174, 0xe49b69c1, 0xefbe4786,
        0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da, 0x983e5152, 0xa831c66d, 0xb00327c8,
        0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967, 0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13,
        0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85, 0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819,
        0xd6990624, 0xf40e3585, 0x106aa070, 0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a,
        0x5b9cca4f, 0x682e6ff3, 0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7,
        0xc67178f2,
    ];
    let mut state: [u32; 8] =
        [0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a, 0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19];
    let mut padded = message.to_vec();
    padded.push(0x80);
    while padded.len() % 64 != 56 {
        padded.push(0);
    }
    padded.extend_from_slice(&(message.len() as u64 * 8).to_be_bytes());
    for block in padded.chunks(64) {
        let mut w = [0u32; 64];
        for (index, word) in block.chunks(4).enumerate() {
            w[index] = u32::from_be_bytes([word[0], word[1], word[2], word[3]]);
        }
        for index in 16..64 {
            let s0 = w[index - 15].rotate_right(7) ^ w[index - 15].rotate_right(18) ^ (w[index - 15] >> 3);
            let s1 = w[index - 2].rotate_right(17) ^ w[index - 2].rotate_right(19) ^ (w[index - 2] >> 10);
            w[index] = w[index - 16].wrapping_add(s0).wrapping_add(w[index - 7]).wrapping_add(s1);
        }
        let [mut a, mut b, mut c, mut d, mut e, mut f, mut g, mut h] = state;
        for index in 0..64 {
            let s1 = e.rotate_right(6) ^ e.rotate_right(11) ^ e.rotate_right(25);
            let choose = (e & f) ^ (!e & g);
            let first = h.wrapping_add(s1).wrapping_add(choose).wrapping_add(K[index]).wrapping_add(w[index]);
            let s0 = a.rotate_right(2) ^ a.rotate_right(13) ^ a.rotate_right(22);
            let majority = (a & b) ^ (a & c) ^ (b & c);
            (h, g, f, e, d, c, b, a) =
                (g, f, e, d.wrapping_add(first), c, b, a, first.wrapping_add(s0.wrapping_add(majority)));
        }
        for (value, add) in state.iter_mut().zip([a, b, c, d, e, f, g, h]) {
            *value = value.wrapping_add(add);
        }
    }
    let mut digest = [0u8; 32];
    for (index, value) in state.iter().enumerate() {
        digest[index * 4..index * 4 + 4].copy_from_slice(&value.to_be_bytes());
    }
    digest
}

#[cfg(test)]
pub(crate) mod tests {
    use super::*;

    /// The smallest files that pass as each kind: the first bytes are what is checked.
    pub(crate) const PNG: &[u8] = &[0x89, b'P', b'N', b'G', 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
    pub(crate) const JPEG: &[u8] = &[0xFF, 0xD8, 0xFF, 0xE0, 1, 2];
    pub(crate) const GIF: &[u8] = b"GIF89a\x01\x02";
    pub(crate) const WEBP: &[u8] = b"RIFF\x04\x00\x00\x00WEBPVP8 ";

    /// A new folder with a store path in it and an image file to attach.
    pub(crate) fn scratch(name: &str) -> (PathBuf, String) {
        let folder = std::env::temp_dir().join(format!("openboard-{name}-{}", uuid::Uuid::new_v4()));
        std::fs::create_dir_all(&folder).unwrap();
        let store = folder.join("OpenBoard.sqlite").to_string_lossy().into_owned();
        (folder, store)
    }

    pub(crate) fn file(folder: &Path, name: &str, bytes: &[u8]) -> String {
        let path = folder.join(name);
        std::fs::write(&path, bytes).unwrap();
        path.to_string_lossy().into_owned()
    }

    #[test]
    fn sha256_and_base64_match_their_published_examples() {
        let hex = |bytes: [u8; 32]| bytes.iter().map(|byte| format!("{byte:02x}")).collect::<String>();
        assert_eq!(hex(sha256(b"abc")), "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
        assert_eq!(hex(sha256(b"")), "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855");
        let two_blocks = b"abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq";
        assert_eq!(hex(sha256(two_blocks)), "248d6a61d20638b8e5c026930c3e6039a33ce45964ff2167f6ecedd419db06c1");
        for (plain, encoded) in [("", ""), ("f", "Zg=="), ("fo", "Zm8="), ("foo", "Zm9v"), ("foobar", "Zm9vYmFy")] {
            assert_eq!(base64(plain.as_bytes()), encoded);
        }
    }

    #[test]
    fn images_are_added_listed_read_and_removed_in_the_windows_apps_folders() {
        let (folder, store) = scratch("attachments");
        let project = "9be9b948-ce2d-4e87-8de9-0f39e1d04d0d";
        let mut names = Vec::new();
        for (name, bytes, media_type) in [
            ("a.png", PNG, "image/png"),
            ("b.jpeg", JPEG, "image/jpeg"),
            ("c.gif", GIF, "image/gif"),
            ("d", WEBP, "image/webp"),
        ] {
            let added = add(&store, project, "imported-task", &file(&folder, name, bytes)).unwrap();
            assert_eq!((added.media_type.as_str(), added.size), (media_type, bytes.len() as u64));
            assert_eq!(read(&store, project, "imported-task", &added.name).unwrap().1, bytes);
            names.push(added.name);
        }
        // A UUID names its folder; any other id is hashed, as `ScreenshotFiles.cs` did.
        let task_folder = std::fs::read_dir(folder.join("Screenshots").join(project)).unwrap().next().unwrap().unwrap();
        let task_key = task_folder.file_name().to_string_lossy().into_owned();
        assert_eq!((task_key.len(), task_key == task_key.to_uppercase()), (64, true), "{task_key}");
        let listed = list(&store, project, "imported-task").unwrap();
        assert_eq!(listed.len(), 4);
        assert_eq!(project_bytes(&store, project), (PNG.len() + JPEG.len() + GIF.len() + WEBP.len()) as u64);

        remove(&store, project, "imported-task", &names[1]).unwrap();
        let left: Vec<String> = list(&store, project, "imported-task").unwrap().into_iter().map(|a| a.name).collect();
        assert_eq!(left.len(), 3);
        assert!(!left.contains(&names[1]));
        // Only a name this folder has: nothing outside it can be read or removed.
        std::fs::write(folder.join("Screenshots").join("0123456789abcdef0123456789abcdef.png"), PNG).unwrap();
        for name in ["../0123456789abcdef0123456789abcdef.png", "missing.png", &names[1]] {
            assert!(read(&store, project, "imported-task", name).is_err(), "{name}");
            assert!(remove(&store, project, "imported-task", name).is_err(), "{name}");
        }
        // A screenshot the Windows app pasted before the core took over.
        let old = task_folder.path().join("0f29864a44f14595978421f398325c30.png");
        std::fs::write(&old, PNG).unwrap();
        assert!(list(&store, project, "imported-task").unwrap().iter().any(|a| a.path == old.to_string_lossy()));

        remove_folder(&store, project, Some("imported-task"));
        assert!(list(&store, project, "imported-task").unwrap().is_empty());
        assert!(!task_folder.path().exists());
        std::fs::remove_dir_all(folder).unwrap();
    }

    #[test]
    fn a_refused_image_leaves_nothing_behind() {
        let (folder, store) = scratch("attachments-refused");
        let text = file(&folder, "notes.png", b"just text, renamed");
        let big = file(&folder, "big.png", &[PNG, &vec![0u8; MAX_BYTES as usize]].concat());
        let missing = folder.join("missing.png").to_string_lossy().into_owned();
        let cases = [
            (text.as_str(), "is not a PNG, JPEG, WebP, or GIF image"),
            (big.as_str(), "10 MB at most"),
            (missing.as_str(), "There is no file"),
            ("relative.png", "not an absolute path"),
            (folder.to_str().unwrap(), "is not a file"),
        ];
        for (source, why) in cases {
            let error = add(&store, "project", "task", source).unwrap_err().to_string();
            assert!(error.contains(why), "{source}: {error}");
        }
        assert!(!folder.join("Screenshots").exists(), "nothing is made for a refused image");
        // A store with another name keeps its images beside it under its own name.
        let other = folder.join("test.sqlite").to_string_lossy().into_owned();
        add(&other, "project", "task", &file(&folder, "ok.png", PNG)).unwrap();
        assert!(folder.join("test.sqlite.screenshots").is_dir());
        assert!(add(crate::store::IN_MEMORY, "project", "task", &file(&folder, "ok.png", PNG)).is_err());
        std::fs::remove_dir_all(folder).unwrap();
    }

    /// Makes `link` a link to the folder `target`: a junction on Windows (it needs no privilege,
    /// unlike a symbolic link there), a symbolic link elsewhere.
    fn link_folder(target: &Path, link: &Path) {
        #[cfg(windows)]
        {
            let made =
                std::process::Command::new("cmd").args(["/c", "mklink", "/J"]).arg(link).arg(target).output().unwrap();
            assert!(made.status.success(), "{}", String::from_utf8_lossy(&made.stderr));
        }
        #[cfg(not(windows))]
        std::os::unix::fs::symlink(target, link).unwrap();
    }

    #[test]
    fn a_source_through_a_linked_folder_is_refused() {
        let (folder, store) = scratch("attachments-source-link");
        let real = folder.join("real");
        std::fs::create_dir_all(real.join("deeper")).unwrap();
        let image = file(&real, "ok.png", PNG);
        file(&real.join("deeper"), "ok.png", PNG);
        let link = folder.join("link");
        link_folder(&real, &link);
        // The file is there through the link, and it is an image: only the way to it is wrong.
        assert_eq!(std::fs::read(link.join("ok.png")).unwrap(), PNG);
        for through in [link.join("ok.png"), link.join("deeper").join("ok.png")] {
            let error = add(&store, "project", "task", &through.to_string_lossy()).unwrap_err().to_string();
            assert!(error.contains("which is a link to another folder"), "{error}");
            assert!(error.contains(&*link.to_string_lossy()), "the message names the linked folder: {error}");
        }
        assert!(!folder.join("Screenshots").exists(), "nothing is made for a refused image");
        // The same file by its real path is taken.
        add(&store, "project", "task", &image).unwrap();
        #[cfg(windows)]
        std::fs::remove_dir(&link).unwrap();
        #[cfg(not(windows))]
        std::fs::remove_file(&link).unwrap();
        std::fs::remove_dir_all(folder).unwrap();
    }

    #[cfg(windows)]
    #[test]
    fn a_linked_images_folder_is_refused() {
        let (folder, store) = scratch("attachments-link");
        let elsewhere = folder.join("elsewhere");
        std::fs::create_dir_all(&elsewhere).unwrap();
        // A junction needs no privilege, unlike a symbolic link.
        let made = std::process::Command::new("cmd")
            .args(["/c", "mklink", "/J"])
            .arg(folder.join("Screenshots"))
            .arg(&elsewhere)
            .output()
            .unwrap();
        assert!(made.status.success(), "{}", String::from_utf8_lossy(&made.stderr));
        let error = add(&store, "project", "task", &file(&folder, "ok.png", PNG)).unwrap_err().to_string();
        assert!(error.contains("cannot be a link"), "{error}");
        assert!(list(&store, "project", "task").is_err());
        assert_eq!(std::fs::read_dir(&elsewhere).unwrap().count(), 0, "nothing was written through the link");
        std::fs::remove_dir(folder.join("Screenshots")).unwrap();
        std::fs::remove_dir_all(folder).unwrap();
    }
}
