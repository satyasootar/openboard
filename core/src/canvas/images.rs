//! Images on canvases: files in `<images folder>/<project>/canvas/<32 hex>.<ext>` beside the store,
//! checked the way work item images are (`attachments::check`). The name is a hash of the content,
//! so the same picture on three canvases of a project is one file. There is no table: a canvas's
//! document names the files it shows, and deleting a canvas removes the files no other canvas of
//! the project names (`remove_unused`).

use std::collections::HashSet;
use std::path::PathBuf;

use crate::attachments;
use crate::error::CoreError;

/// The project's folder for canvas images. None of the folders on the way may be a link.
fn folder(store_path: &str, project_id: &str, create: bool) -> Result<PathBuf, CoreError> {
    let root = attachments::root(store_path)?;
    let project = root.join(attachments::key(project_id));
    let folder = project.join("canvas");
    for directory in [&root, &project, &folder] {
        if create {
            std::fs::create_dir_all(directory)?;
        }
        if attachments::is_link(directory) {
            return Err(CoreError::invalid("The images folder cannot be a link."));
        }
    }
    Ok(folder)
}

/// Where the project's canvas images are, for the app, which draws them itself.
pub(crate) fn folder_path(store_path: &str, project_id: &str) -> Option<String> {
    folder(store_path, project_id, false).ok().map(|folder| folder.to_string_lossy().into_owned())
}

/// Copies the image at `source` (an absolute path) into the project's folder unless a file with the
/// same content is there already. Returns its name and, when the file says, its size in pixels.
pub(crate) fn add(store_path: &str, project_id: &str, source: &str) -> Result<(String, Option<(u32, u32)>), CoreError> {
    let (bytes, extension) = attachments::check(source)?;
    let digest = attachments::sha256(&bytes);
    let stem: String = digest[..16].iter().map(|byte| format!("{byte:02x}")).collect();
    let name = format!("{stem}.{extension}");
    let folder = folder(store_path, project_id, true)?;
    let path = folder.join(&name);
    if !path.is_file() {
        let pending = folder.join(format!("{}.tmp", uuid::Uuid::new_v4().simple()));
        let written = std::fs::write(&pending, &bytes).and_then(|()| std::fs::rename(&pending, &path));
        if let Err(error) = written {
            let _ = std::fs::remove_file(&pending);
            return Err(error.into());
        }
    }
    Ok((name, dimensions(&bytes)))
}

/// The file of an image a node names. The name is checked before it is joined to a path.
pub(crate) fn path(store_path: &str, project_id: &str, name: &str) -> Result<PathBuf, CoreError> {
    if attachments::media_type(name).is_none() {
        return Err(CoreError::invalid(format!("'{name}' is not a canvas image. Add one with 'file', a path.")));
    }
    let path = folder(store_path, project_id, false)?.join(name);
    if !path.is_file() {
        return Err(CoreError::invalid(format!(
            "The image '{name}' is not on this device (export files leave images out). Add it again with 'file'."
        )));
    }
    Ok(path)
}

pub(crate) fn media_type(name: &str) -> &'static str {
    attachments::media_type(name).unwrap_or("application/octet-stream")
}

/// Deletes the project's canvas images that `used` doesn't name. Errors are ignored: a file left
/// behind does no harm and goes with the project.
pub(crate) fn remove_unused(store_path: &str, project_id: &str, used: &HashSet<String>) {
    let Ok(folder) = folder(store_path, project_id, false) else { return };
    let Ok(entries) = std::fs::read_dir(folder) else { return };
    for entry in entries.filter_map(Result::ok) {
        let name = entry.file_name().to_string_lossy().into_owned();
        if attachments::media_type(&name).is_some() && !used.contains(&name) {
            let _ = std::fs::remove_file(entry.path());
        }
    }
}

/// Width and height in pixels from a PNG's, GIF's, or JPEG's header. WebP is left out: its three
/// layouts are more code than a default size is worth.
pub(crate) fn dimensions(bytes: &[u8]) -> Option<(u32, u32)> {
    let big = |at: usize| Some(u32::from(u16::from_be_bytes([*bytes.get(at)?, *bytes.get(at + 1)?])));
    if bytes.starts_with(&[0x89, b'P', b'N', b'G']) {
        let word = |at: usize| Some(u32::from_be_bytes(bytes.get(at..at + 4)?.try_into().ok()?));
        return Some((word(16)?, word(20)?));
    }
    if bytes.starts_with(b"GIF") {
        let small = |at: usize| Some(u32::from(u16::from_le_bytes([*bytes.get(at)?, *bytes.get(at + 1)?])));
        return Some((small(6)?, small(8)?));
    }
    if bytes.starts_with(&[0xFF, 0xD8]) {
        let mut at = 2;
        while *bytes.get(at)? == 0xFF {
            let marker = *bytes.get(at + 1)?;
            // The start-of-frame segments carry the size; C4, C8, and CC are other tables.
            if (0xC0..=0xCF).contains(&marker) && ![0xC4, 0xC8, 0xCC].contains(&marker) {
                return Some((big(at + 7)?, big(at + 5)?));
            }
            at += 2 + big(at + 2)? as usize;
        }
    }
    None
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::attachments::tests::{PNG, file, scratch};

    #[test]
    fn the_same_picture_is_one_file_and_unused_ones_go() {
        let (folder, store) = scratch("canvas-images");
        let first = file(&folder, "a.png", PNG);
        let copy = file(&folder, "b.png", PNG);
        let other = file(&folder, "c.gif", b"GIF89a\x10\x00\x08\x00rest");
        let (name, _) = add(&store, "p1", &first).unwrap();
        assert_eq!(add(&store, "p1", &copy).unwrap().0, name, "named by content");
        let (gif, size) = add(&store, "p1", &other).unwrap();
        assert_eq!(size, Some((16, 8)));
        let stored = super::folder(&store, "p1", false).unwrap();
        assert_eq!(std::fs::read_dir(&stored).unwrap().count(), 2);
        assert_eq!(std::fs::read(path(&store, "p1", &name).unwrap()).unwrap(), PNG);
        // Another project has its own folder; a name that isn't one of ours names nothing.
        assert!(path(&store, "p2", &name).is_err());
        assert!(path(&store, "p1", "..\\..\\OpenBoard.sqlite").is_err());
        let text = file(&folder, "notes.png", b"just text");
        assert!(add(&store, "p1", &text).unwrap_err().to_string().contains("not a PNG"));
        remove_unused(&store, "p1", &HashSet::from([gif.clone()]));
        assert!(path(&store, "p1", &name).is_err() && path(&store, "p1", &gif).is_ok());
        std::fs::remove_dir_all(folder).unwrap();
    }

    #[test]
    fn sizes_are_read_from_the_headers() {
        let mut png = vec![0x89, b'P', b'N', b'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, b'I', b'H', b'D', b'R'];
        png.extend([0, 0, 3, 32, 0, 0, 2, 88]);
        assert_eq!(dimensions(&png), Some((800, 600)));
        let jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 0, 4, 1, 2, 0xFF, 0xC0, 0, 11, 8, 0, 100, 0, 200, 3];
        assert_eq!(dimensions(&jpeg), Some((200, 100)));
        assert_eq!(dimensions(crate::attachments::tests::PNG), None, "a cut file has no size, and nothing panics");
        assert_eq!(dimensions(b"RIFF\x04\x00\x00\x00WEBPVP8 "), None);
    }
}
