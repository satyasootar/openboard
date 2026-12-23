//! Prototypes: small clickable web pages (plain HTML, CSS, JavaScript) that belong to a project.
//! An agent writes the files, the app runs them in a web view, the user comments, and the agent
//! saves the next version.
//!
//! Records are in three tables (`prototype`, `prototype_version`, `prototype_comment`). The files
//! are in a folder beside the store, `Prototypes/<project>/<prototype>/`:
//!
//! - `files/<sha-256>`: every file once, named by the hash of its content. A version is only a list
//!   of path, hash, and size, so twenty versions that change one file cost twenty files, and
//!   variants that share a stylesheet share one file.
//! - `files/<sha-256>.delta`: the same, kept as its difference from a newer file. When a version
//!   replaces a file, the old content is rewritten as "the new one, except this stretch" (`pack`),
//!   so an edit of a few lines costs a few lines. Only an older file ever points at a newer one,
//!   so the newest version reads without any of this and there is no loop.
//! - `run/<version><variant>/`: one version under its real file names, made when it is asked for
//!   (`materialize`) and safe to delete: the folder the web view serves. Whole files are hard links
//!   to `files/`, so they cost no space and no copying; a file kept as a difference is written out.
//!   Files in `files/` are read-only, so an editor that opens the run folder can't change a stored
//!   file through its link.
//!
//! Files are checked on the way in like images are (`attachments`): only the kinds in `KINDS`, by
//! name and by content; a path is plain names under the prototype's own folder (`clean_path`); a
//! file on disk is never read through a link or a linked folder; nothing is written through one.
//! Every check is made before anything is written, so a refused call saves nothing.
//!
//! Every change is in the project's History (`entity_change`, as `prototype`) with its actor.
//! Prototypes are local to this device: they are not in the change feed, and the export file has
//! the records and comments but not the files.

use std::collections::{BTreeMap, HashSet};
use std::path::{Path, PathBuf};

use rusqlite::{Connection, OptionalExtension, Row, params};
use serde::{Deserialize, Serialize};
use serde_json::{Map, Value, json};

use crate::agent::Tool;
use crate::attachments;
use crate::db;
use crate::error::CoreError;
use crate::model::{Project, required_text};
use crate::store::ProjectStore;

/// The largest file taken, and the largest version (all its files together), in bytes.
pub const MAX_FILE: u64 = 1024 * 1024;
pub const MAX_VERSION: u64 = 5 * 1024 * 1024;
/// How many files a version may have.
pub const MAX_FILES: usize = 200;
/// How many versions of a prototype are kept; saving one more drops the oldest.
pub const KEPT_VERSIONS: i64 = 20;
/// The kinds of file a prototype may have, by extension.
pub const KINDS: [&str; 11] = ["html", "css", "js", "json", "svg", "png", "jpg", "jpeg", "webp", "gif", "woff2"];
const STATES: [(&str, &str); 3] = [("draft", "Draft"), ("review", "In review"), ("approved", "Approved")];

pub(crate) fn create_tables(conn: &Connection) -> Result<(), CoreError> {
    conn.execute_batch(
        r"
        CREATE TABLE IF NOT EXISTS prototype (
            id               TEXT PRIMARY KEY,
            project_id       TEXT NOT NULL REFERENCES project(id) ON DELETE CASCADE,
            number           INTEGER NOT NULL,
            name             TEXT NOT NULL,
            description      TEXT NOT NULL DEFAULT '',
            state            TEXT NOT NULL DEFAULT 'draft',
            approved_version INTEGER,
            tweaks           TEXT NOT NULL DEFAULT '{}',
            variant          TEXT NOT NULL DEFAULT '',
            task_id          TEXT REFERENCES task(id) ON DELETE SET NULL,
            errors           TEXT NOT NULL DEFAULT '',
            created_at       INTEGER NOT NULL,
            updated_at       INTEGER NOT NULL,
            created_by       TEXT NOT NULL DEFAULT '',
            archived_at      INTEGER,
            UNIQUE (project_id, number)
        );
        CREATE TABLE IF NOT EXISTS prototype_version (
            prototype_id TEXT NOT NULL REFERENCES prototype(id) ON DELETE CASCADE,
            number       INTEGER NOT NULL,
            variant      TEXT NOT NULL DEFAULT 'A',
            at           INTEGER NOT NULL,
            actor        TEXT NOT NULL DEFAULT '',
            note         TEXT NOT NULL DEFAULT '',
            files        TEXT NOT NULL DEFAULT '[]',
            PRIMARY KEY (prototype_id, number, variant)
        ) WITHOUT ROWID;
        CREATE TABLE IF NOT EXISTS prototype_comment (
            id           TEXT PRIMARY KEY,
            prototype_id TEXT NOT NULL REFERENCES prototype(id) ON DELETE CASCADE,
            number       INTEGER NOT NULL,
            version      INTEGER NOT NULL DEFAULT 0,
            variant      TEXT NOT NULL DEFAULT 'A',
            text         TEXT NOT NULL,
            selector     TEXT NOT NULL DEFAULT '',
            element_text TEXT NOT NULL DEFAULT '',
            place        TEXT NOT NULL DEFAULT '',
            state        TEXT NOT NULL DEFAULT 'open',
            reply        TEXT NOT NULL DEFAULT '',
            created_at   INTEGER NOT NULL,
            actor        TEXT NOT NULL DEFAULT '',
            resolved_at  INTEGER,
            resolved_by  TEXT NOT NULL DEFAULT ''
        );
        CREATE INDEX IF NOT EXISTS prototype_by_project ON prototype (project_id);
        CREATE INDEX IF NOT EXISTS prototype_comment_by_prototype ON prototype_comment (prototype_id);
        ",
    )?;
    Ok(())
}

// MARK: Records

/// One file of a version: where the page asks for it, the hash that names its content, its size.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
pub struct PrototypeFile {
    pub path: String,
    pub hash: String,
    pub size: u64,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct Prototype {
    pub id: String,
    pub project_id: String,
    /// `3` in `WEB-P3`, the id agents use.
    #[serde(default)]
    pub number: i64,
    pub name: String,
    #[serde(default)]
    pub description: String,
    /// `draft`, `review`, or `approved`.
    #[serde(default)]
    pub state: String,
    /// The version that was approved, while the state is `approved`.
    #[serde(default)]
    pub approved_version: Option<i64>,
    /// The values the user left the tweaks at, by knob name.
    #[serde(default)]
    pub tweaks: Value,
    /// The variant the user picked of the newest version; empty when none was picked.
    #[serde(default)]
    pub variant: String,
    #[serde(default)]
    pub task_id: Option<String>,
    /// The JavaScript errors of the last run in the app: `{version, variant, at, messages}`.
    #[serde(default)]
    pub errors: Value,
    #[serde(default)]
    pub created_at: i64,
    #[serde(default)]
    pub updated_at: i64,
    #[serde(default)]
    pub created_by: String,
    #[serde(default)]
    pub archived_at: Option<i64>,
    /// Read from its versions and comments, never written: the newest version, that version's
    /// variants, and the comments still open.
    #[serde(default)]
    pub version: i64,
    #[serde(default)]
    pub variants: Vec<String>,
    #[serde(default)]
    pub open_comments: i64,
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct PrototypeVersion {
    pub prototype_id: String,
    pub number: i64,
    #[serde(default = "variant_a")]
    pub variant: String,
    #[serde(default)]
    pub at: i64,
    #[serde(default)]
    pub actor: String,
    #[serde(default)]
    pub note: String,
    #[serde(default)]
    pub files: Vec<PrototypeFile>,
}

fn variant_a() -> String {
    "A".into()
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
pub struct PrototypeComment {
    pub id: String,
    pub prototype_id: String,
    /// `2` in "comment 2": what `resolve_prototype_comment` takes.
    #[serde(default)]
    pub number: i64,
    #[serde(default)]
    pub version: i64,
    #[serde(default = "variant_a")]
    pub variant: String,
    pub text: String,
    /// The element it points at: a CSS selector, the element's own text, and its place on the page
    /// (JSON: `x`, `y`, `width`, `height`). All empty for general feedback.
    #[serde(default)]
    pub selector: String,
    #[serde(default)]
    pub element_text: String,
    #[serde(default)]
    pub place: String,
    /// `open` or `resolved`.
    #[serde(default)]
    pub state: String,
    #[serde(default)]
    pub reply: String,
    #[serde(default)]
    pub created_at: i64,
    #[serde(default)]
    pub actor: String,
    #[serde(default)]
    pub resolved_at: Option<i64>,
    #[serde(default)]
    pub resolved_by: String,
}

/// A file given to `create_prototype` or `save_prototype_version`: its text, or with `source` the
/// absolute path of a file on disk to read (how images come in).
#[derive(Debug, Clone, Default, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct NewFile {
    pub path: String,
    #[serde(default)]
    pub text: Option<String>,
    #[serde(default)]
    pub source: Option<String>,
}

/// What `save_prototype_version` takes.
#[derive(Debug, Clone, Default, Deserialize)]
#[serde(deny_unknown_fields)]
pub struct VersionChange {
    #[serde(default)]
    pub files: Vec<NewFile>,
    /// A folder on disk whose files are the whole version.
    #[serde(default)]
    pub folder: Option<String>,
    /// The files given are the whole version; without it the others carry over.
    #[serde(default)]
    pub replace: bool,
    /// Paths that don't carry over.
    #[serde(default)]
    pub remove: Vec<String>,
    /// `B` or `C`: another variant of the newest version instead of a new version.
    #[serde(default)]
    pub variant: Option<String>,
    #[serde(default)]
    pub note: String,
}

/// A prototype in the export file: the record, its versions (file lists only), and its comments.
#[derive(Debug, Clone, Serialize, Deserialize)]
pub(crate) struct Exported {
    #[serde(flatten)]
    pub prototype: Prototype,
    #[serde(default)]
    pub versions: Vec<PrototypeVersion>,
    #[serde(default)]
    pub comments: Vec<PrototypeComment>,
}

const COLUMNS: &str = "p.id, p.project_id, p.number, p.name, p.description, p.state, p.approved_version, p.tweaks, \
     p.variant, p.task_id, p.errors, p.created_at, p.updated_at, p.created_by, p.archived_at, \
     COALESCE((SELECT max(v.number) FROM prototype_version v WHERE v.prototype_id = p.id), 0), \
     COALESCE((SELECT group_concat(v.variant, '') FROM prototype_version v WHERE v.prototype_id = p.id AND v.number = \
               (SELECT max(w.number) FROM prototype_version w WHERE w.prototype_id = p.id)), ''), \
     (SELECT count(*) FROM prototype_comment c WHERE c.prototype_id = p.id AND c.state = 'open')";

fn from_row(row: &Row) -> rusqlite::Result<Prototype> {
    let parsed = |text: String| serde_json::from_str::<Value>(&text).unwrap_or(Value::Null);
    let mut variants: Vec<String> = row.get::<_, String>(16)?.chars().map(String::from).collect();
    variants.sort();
    Ok(Prototype {
        id: row.get(0)?,
        project_id: row.get(1)?,
        number: row.get(2)?,
        name: row.get(3)?,
        description: row.get(4)?,
        state: row.get(5)?,
        approved_version: row.get(6)?,
        tweaks: match parsed(row.get(7)?) {
            Value::Object(values) => Value::Object(values),
            _ => json!({}),
        },
        variant: row.get(8)?,
        task_id: row.get(9)?,
        errors: parsed(row.get(10)?),
        created_at: row.get(11)?,
        updated_at: row.get(12)?,
        created_by: row.get(13)?,
        archived_at: row.get(14)?,
        version: row.get(15)?,
        variants,
        open_comments: row.get(17)?,
    })
}

fn read(conn: &Connection, id: &str) -> Result<Prototype, CoreError> {
    let sql = format!("SELECT {COLUMNS} FROM prototype p WHERE p.id = ?1");
    conn.prepare_cached(&sql)?.query_row([id], from_row).optional()?.ok_or_else(|| CoreError::not_found(id))
}

fn list(conn: &Connection, project_id: Option<&str>, archived: bool) -> Result<Vec<Prototype>, CoreError> {
    let sql = format!(
        "SELECT {COLUMNS} FROM prototype p WHERE (?1 IS NULL OR p.project_id = ?1)
         AND (p.archived_at IS NOT NULL) = ?2 ORDER BY p.project_id, p.number DESC"
    );
    let rows =
        conn.prepare_cached(&sql)?.query_map(params![project_id, archived], from_row)?.collect::<Result<_, _>>()?;
    Ok(rows)
}

fn version_from_row(row: &Row) -> rusqlite::Result<PrototypeVersion> {
    Ok(PrototypeVersion {
        prototype_id: row.get(0)?,
        number: row.get(1)?,
        variant: row.get(2)?,
        at: row.get(3)?,
        actor: row.get(4)?,
        note: row.get(5)?,
        files: serde_json::from_str(&row.get::<_, String>(6)?).unwrap_or_default(),
    })
}

/// A prototype's versions, newest first, each version's variants in order.
fn versions(conn: &Connection, prototype_id: &str) -> Result<Vec<PrototypeVersion>, CoreError> {
    let rows = conn
        .prepare_cached(
            "SELECT prototype_id, number, variant, at, actor, note, files FROM prototype_version
             WHERE prototype_id = ?1 ORDER BY number DESC, variant",
        )?
        .query_map([prototype_id], version_from_row)?
        .collect::<Result<_, _>>()?;
    Ok(rows)
}

fn write_version(conn: &Connection, version: &PrototypeVersion) -> Result<(), CoreError> {
    conn.prepare_cached(
        "INSERT OR REPLACE INTO prototype_version (prototype_id, number, variant, at, actor, note, files)
         VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7)",
    )?
    .execute(params![
        version.prototype_id,
        version.number,
        version.variant,
        version.at,
        version.actor,
        version.note,
        serde_json::to_string(&version.files).unwrap_or_default()
    ])?;
    Ok(())
}

fn comment_from_row(row: &Row) -> rusqlite::Result<PrototypeComment> {
    Ok(PrototypeComment {
        id: row.get(0)?,
        prototype_id: row.get(1)?,
        number: row.get(2)?,
        version: row.get(3)?,
        variant: row.get(4)?,
        text: row.get(5)?,
        selector: row.get(6)?,
        element_text: row.get(7)?,
        place: row.get(8)?,
        state: row.get(9)?,
        reply: row.get(10)?,
        created_at: row.get(11)?,
        actor: row.get(12)?,
        resolved_at: row.get(13)?,
        resolved_by: row.get(14)?,
    })
}

fn comments(conn: &Connection, prototype_id: &str) -> Result<Vec<PrototypeComment>, CoreError> {
    let rows = conn
        .prepare_cached(
            "SELECT id, prototype_id, number, version, variant, text, selector, element_text, place, state, reply,
                    created_at, actor, resolved_at, resolved_by
             FROM prototype_comment WHERE prototype_id = ?1 ORDER BY number",
        )?
        .query_map([prototype_id], comment_from_row)?
        .collect::<Result<_, _>>()?;
    Ok(rows)
}

fn write_comment(conn: &Connection, comment: &PrototypeComment) -> Result<(), CoreError> {
    conn.prepare_cached(
        "INSERT OR REPLACE INTO prototype_comment (id, prototype_id, number, version, variant, text, selector,
             element_text, place, state, reply, created_at, actor, resolved_at, resolved_by)
         VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12, ?13, ?14, ?15)",
    )?
    .execute(params![
        comment.id,
        comment.prototype_id,
        comment.number,
        comment.version,
        comment.variant,
        comment.text,
        comment.selector,
        comment.element_text,
        comment.place,
        comment.state,
        comment.reply,
        comment.created_at,
        comment.actor,
        comment.resolved_at,
        comment.resolved_by
    ])?;
    Ok(())
}

fn write(conn: &Connection, prototype: &Prototype) -> Result<(), CoreError> {
    conn.prepare_cached(
        "INSERT INTO prototype (id, project_id, number, name, description, state, approved_version, tweaks, variant,
             task_id, errors, created_at, updated_at, created_by, archived_at)
         VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12, ?13, ?14, ?15)
         ON CONFLICT (id) DO UPDATE SET name = excluded.name, description = excluded.description,
             state = excluded.state, approved_version = excluded.approved_version, tweaks = excluded.tweaks,
             variant = excluded.variant, task_id = excluded.task_id, errors = excluded.errors,
             updated_at = excluded.updated_at, archived_at = excluded.archived_at",
    )?
    .execute(params![
        prototype.id,
        prototype.project_id,
        prototype.number,
        prototype.name,
        prototype.description,
        prototype.state,
        prototype.approved_version,
        if prototype.tweaks.is_object() { prototype.tweaks.to_string() } else { "{}".into() },
        prototype.variant,
        prototype.task_id,
        if prototype.errors.is_null() { String::new() } else { prototype.errors.to_string() },
        prototype.created_at,
        prototype.updated_at,
        prototype.created_by,
        prototype.archived_at
    ])?;
    Ok(())
}

/// A History entry of the prototype, in its project's History.
fn record(
    conn: &Connection,
    prototype: &Prototype,
    field: &str,
    old: &str,
    new: &str,
    actor: &str,
) -> Result<(), CoreError> {
    conn.prepare_cached(
        "INSERT INTO entity_change (entity, entity_id, project_id, at, field, old_value, new_value, actor)
         VALUES ('prototype', ?1, ?2, ?3, ?4, ?5, ?6, ?7)",
    )?
    .execute(params![prototype.id, prototype.project_id, db::now_millis(), field, old, new, actor])?;
    Ok(())
}

fn state_name(state: &str) -> &'static str {
    STATES.iter().find(|(word, _)| *word == state).map_or("Draft", |(_, name)| name)
}

/// `draft`, `review`, or `approved` from a word people use ("In review", "in-review").
fn parse_state(text: &str) -> Result<&'static str, CoreError> {
    let wanted = text.trim().to_lowercase().replace(['-', '_'], " ");
    let wanted = if wanted == "in review" { "review" } else { wanted.as_str() };
    STATES
        .iter()
        .find(|(word, _)| *word == wanted)
        .map(|(word, _)| *word)
        .ok_or_else(|| CoreError::invalid(format!("State '{text}' is not one of draft, review, approved.")))
}

fn parse_variant(text: &str) -> Result<String, CoreError> {
    let variant = text.trim().to_uppercase();
    if ["A", "B", "C"].contains(&variant.as_str()) {
        Ok(variant)
    } else {
        Err(CoreError::invalid(format!("Variant '{text}' is not one of A, B, C.")))
    }
}

// MARK: What a file may be

/// A file's path inside its prototype, checked: plain names joined by `/`, each of letters, digits,
/// `.`, `_`, and `-`, so it names one file under the prototype's own folder on every system, ending
/// in one of the kinds in `KINDS`. `..`, a leading `/`, a drive, and a backslash that would climb
/// out are all refused here, before the path is ever joined to a folder.
pub(crate) fn clean_path(path: &str) -> Result<String, CoreError> {
    let refuse = |why: &str| CoreError::invalid(format!("'{path}' is not a file name a prototype can have: {why}."));
    let path = path.trim().replace('\\', "/");
    if path.is_empty() || path.len() > 200 {
        return Err(refuse("it is empty or longer than 200 characters"));
    }
    for part in path.split('/') {
        let stem = part.split('.').next().unwrap_or("").to_ascii_uppercase();
        let reserved = matches!(stem.as_str(), "CON" | "PRN" | "AUX" | "NUL")
            || (stem.len() == 4
                && (stem.starts_with("COM") || stem.starts_with("LPT"))
                && stem.ends_with(|last: char| last.is_ascii_digit()));
        if part.is_empty() || part.starts_with('.') || part.ends_with('.') {
            return Err(refuse(
                "every part is a name that doesn't start or end with a dot, with no '..' and no leading '/'",
            ));
        }
        if !part.chars().all(|c| c.is_ascii_alphanumeric() || matches!(c, '.' | '_' | '-')) {
            return Err(refuse("use letters, digits, '.', '_', and '-', with '/' between folders"));
        }
        if reserved {
            return Err(refuse("Windows keeps that name for itself"));
        }
    }
    let extension = path.rsplit_once('.').map(|(_, extension)| extension.to_ascii_lowercase()).unwrap_or_default();
    if !KINDS.contains(&extension.as_str()) {
        return Err(refuse(&format!("the kinds allowed are {}", KINDS.join(", "))));
    }
    Ok(path)
}

/// The content matches what the name says: text is UTF-8, an image or font starts as one does.
fn check_content(path: &str, bytes: &[u8]) -> Result<(), CoreError> {
    let extension = path.rsplit_once('.').map(|(_, extension)| extension.to_ascii_lowercase()).unwrap_or_default();
    if bytes.len() as u64 > MAX_FILE {
        return Err(CoreError::invalid(format!(
            "'{path}' is {:.1} MB. A prototype's file can be 1 MB at most: keep pictures small and sample data short.",
            bytes.len() as f64 / (1024.0 * 1024.0)
        )));
    }
    let matches = match extension.as_str() {
        "html" | "css" | "js" | "json" | "svg" => std::str::from_utf8(bytes).is_ok(),
        "woff2" => bytes.starts_with(b"wOF2"),
        image => {
            let found = attachments::kind(bytes).map(|(extension, _)| extension);
            found == Some(if image == "jpeg" { "jpg" } else { image })
        }
    };
    if !matches {
        return Err(CoreError::invalid(format!(
            "'{path}' is not what its name says: a .{extension} file must be {}.",
            if matches!(extension.as_str(), "html" | "css" | "js" | "json" | "svg") {
                "UTF-8 text"
            } else {
                "that kind of image or font"
            }
        )));
    }
    if path.eq_ignore_ascii_case("tweaks.json") {
        check_tweaks(bytes)?;
    }
    Ok(())
}

/// `tweaks.json`: a list of knobs, each `{name, kind, var}` with `kind` one of number (`min`, `max`,
/// optional `step` and `unit`), color, switch (optional `on` and `off`), or choice (`options`), and
/// `var` the CSS variable it sets. `value` is where it starts.
fn check_tweaks(bytes: &[u8]) -> Result<(), CoreError> {
    let refuse = |why: String| CoreError::invalid(format!("tweaks.json: {why}"));
    let knobs: Vec<Map<String, Value>> = serde_json::from_slice(bytes).map_err(|error| {
        refuse(format!("it must be a list of knobs like {{\"name\": \"Spacing\", \"kind\": \"number\", \"var\": \"--space\", \"min\": 4, \"max\": 32}} ({error})."))
    })?;
    if knobs.len() > 24 {
        return Err(refuse("24 knobs at most.".into()));
    }
    let mut names = HashSet::new();
    for knob in &knobs {
        let text = |key: &str| knob.get(key).and_then(Value::as_str).unwrap_or("").trim();
        let name = text("name");
        if name.is_empty() || name.len() > 40 || !names.insert(name.to_lowercase()) {
            return Err(refuse(format!("every knob needs its own name of 1 to 40 characters ('{name}').")));
        }
        let variable = text("var");
        let named = variable.strip_prefix("--").is_some_and(|rest| {
            !rest.is_empty() && rest.chars().all(|c| c.is_ascii_alphanumeric() || c == '-' || c == '_')
        });
        if !named {
            return Err(refuse(format!("'{name}' needs \"var\", the CSS variable it sets, like --space.")));
        }
        let number = |key: &str| knob.get(key).and_then(Value::as_f64);
        match text("kind") {
            "number" => match (number("min"), number("max")) {
                (Some(min), Some(max)) if min < max && number("step").is_none_or(|step| step > 0.0) => {}
                _ => return Err(refuse(format!("'{name}' is a number: it needs min below max, and a step above 0."))),
            },
            "color" | "switch" => {}
            "choice" => {
                let options = knob.get("options").and_then(Value::as_array).map_or(&[][..], Vec::as_slice);
                if options.is_empty() || options.len() > 12 || !options.iter().all(Value::is_string) {
                    return Err(refuse(format!("'{name}' is a choice: it needs \"options\", 1 to 12 words.")));
                }
            }
            other => {
                return Err(refuse(format!("'{name}' has kind '{other}'. Kinds: number, color, switch, choice.")));
            }
        }
    }
    Ok(())
}

/// A file read and checked, ready to store.
struct Incoming {
    path: String,
    bytes: Vec<u8>,
}

/// Reads one file from disk for a prototype: an absolute path to a real file, not a link and not
/// through a linked folder, of at most `MAX_FILE` bytes.
fn read_source(path: &str, source: &Path) -> Result<Vec<u8>, CoreError> {
    let shown = source.display();
    if !source.is_absolute() {
        return Err(CoreError::invalid(format!("'{shown}' is not an absolute path.")));
    }
    let found =
        std::fs::symlink_metadata(source).map_err(|_| CoreError::invalid(format!("There is no file at '{shown}'.")))?;
    if found.file_type().is_symlink() {
        return Err(CoreError::invalid(format!("'{shown}' is a link. Give the path of the file itself.")));
    }
    if let Some(folder) = attachments::linked_folder(source) {
        return Err(CoreError::invalid(format!(
            "'{shown}' goes through '{}', which is a link to another folder. Give the path the file is really at.",
            folder.display()
        )));
    }
    if !found.is_file() {
        return Err(CoreError::invalid(format!("'{shown}' is not a file.")));
    }
    if found.len() > MAX_FILE {
        return Err(CoreError::invalid(format!(
            "'{path}' is {:.1} MB. A prototype's file can be 1 MB at most: keep pictures small and sample data short.",
            found.len() as f64 / (1024.0 * 1024.0)
        )));
    }
    std::fs::read(source).map_err(|error| CoreError::invalid(format!("Couldn't read '{shown}': {error}")))
}

/// Every file under `folder`, with its path from there. A link anywhere inside is refused, and so
/// is a file of a kind a prototype can't have: the caller should know it was left out.
fn read_folder(folder: &str) -> Result<Vec<Incoming>, CoreError> {
    let root = Path::new(folder);
    if !root.is_absolute() {
        return Err(CoreError::invalid(format!("'{folder}' is not an absolute path.")));
    }
    let found = std::fs::symlink_metadata(root)
        .map_err(|_| CoreError::invalid(format!("There is no folder at '{folder}'.")))?;
    if found.file_type().is_symlink() || !found.is_dir() {
        return Err(CoreError::invalid(format!("'{folder}' is not a folder (a link to one doesn't count).")));
    }
    let mut files = Vec::new();
    let mut pending = vec![(root.to_path_buf(), String::new(), 0)];
    while let Some((directory, prefix, depth)) = pending.pop() {
        let mut entries: Vec<_> = std::fs::read_dir(&directory)?.collect::<Result<_, _>>()?;
        entries.sort_by_key(std::fs::DirEntry::file_name);
        for entry in entries {
            let name = entry.file_name().to_string_lossy().into_owned();
            let path = format!("{prefix}{name}");
            let kind = entry.file_type()?;
            if kind.is_symlink() {
                return Err(CoreError::invalid(format!(
                    "'{path}' in the folder is a link. A prototype has only real files."
                )));
            }
            if kind.is_dir() {
                if depth >= 8 {
                    return Err(CoreError::invalid(format!("'{path}' is more than 8 folders deep.")));
                }
                pending.push((entry.path(), format!("{path}/"), depth + 1));
                continue;
            }
            if files.len() >= MAX_FILES {
                return Err(CoreError::invalid(format!("The folder has more than {MAX_FILES} files.")));
            }
            let path = clean_path(&path)?;
            let bytes = read_source(&path, &entry.path())?;
            files.push(Incoming { path, bytes });
        }
    }
    Ok(files)
}

/// The files a call gives, read and checked one by one.
fn gather(files: &[NewFile], folder: Option<&str>) -> Result<Vec<Incoming>, CoreError> {
    let mut incoming = match folder.map(str::trim).filter(|folder| !folder.is_empty()) {
        Some(folder) => read_folder(folder)?,
        None => Vec::new(),
    };
    for file in files {
        let path = clean_path(&file.path)?;
        let bytes = match (&file.text, &file.source) {
            (Some(text), None) => text.clone().into_bytes(),
            (None, Some(source)) => read_source(&path, Path::new(source))?,
            _ => {
                return Err(CoreError::invalid(format!(
                    "'{path}' needs \"text\", or \"source\" (the absolute path of a file to read), and not both."
                )));
            }
        };
        incoming.push(Incoming { path, bytes });
    }
    let mut seen = HashSet::new();
    for file in &incoming {
        check_content(&file.path, &file.bytes)?;
        if !seen.insert(file.path.to_lowercase()) {
            return Err(CoreError::invalid(format!("'{}' is given twice.", file.path)));
        }
    }
    Ok(incoming)
}

/// A version's file list, and the files of it that have to be stored as (hash, content).
type Assembled = (Vec<PrototypeFile>, Vec<(String, Vec<u8>)>);

/// The file list of a new version: the files `before` (unless `replace`), without `remove`, with
/// `incoming` over them. Returns the list in path order and the files that have to be stored.
fn assemble(
    before: &[PrototypeFile],
    incoming: Vec<Incoming>,
    replace: bool,
    remove: &[String],
) -> Result<Assembled, CoreError> {
    // Paths differ by more than case: Windows keeps `App.js` and `app.js` as one file.
    let mut listed: BTreeMap<String, PrototypeFile> = BTreeMap::new();
    if !replace {
        listed.extend(before.iter().map(|file| (file.path.to_lowercase(), file.clone())));
    }
    for path in remove {
        let path = clean_path(path)?;
        if listed.remove(&path.to_lowercase()).is_none() {
            return Err(CoreError::invalid(format!("There is no file '{path}' to remove.")));
        }
    }
    let mut contents = Vec::new();
    for file in incoming {
        let hash = hex(&attachments::sha256(&file.bytes));
        let entry = PrototypeFile { path: file.path.clone(), hash: hash.clone(), size: file.bytes.len() as u64 };
        listed.insert(file.path.to_lowercase(), entry);
        contents.push((hash, file.bytes));
    }
    let files: Vec<PrototypeFile> = listed.into_values().collect();
    if !files.iter().any(|file| file.path == "index.html") {
        return Err(CoreError::invalid("A prototype needs an 'index.html': the page that opens first."));
    }
    if files.len() > MAX_FILES {
        return Err(CoreError::invalid(format!(
            "A prototype can have {MAX_FILES} files at most; this has {}.",
            files.len()
        )));
    }
    let total: u64 = files.iter().map(|file| file.size).sum();
    if total > MAX_VERSION {
        let largest = files.iter().max_by_key(|file| file.size).map_or("", |file| file.path.as_str());
        return Err(CoreError::invalid(format!(
            "The files are {:.1} MB together. A version can be 5 MB at most; the largest is '{largest}'.",
            total as f64 / (1024.0 * 1024.0)
        )));
    }
    Ok((files, contents))
}

fn hex(bytes: &[u8]) -> String {
    bytes.iter().map(|byte| format!("{byte:02x}")).collect()
}

fn is_hash(text: &str) -> bool {
    text.len() == 64 && text.bytes().all(|byte| byte.is_ascii_digit() || (b'a'..=b'f').contains(&byte))
}

// MARK: Folders

/// Where a store keeps its prototypes: `Prototypes` beside `OpenBoard.sqlite`, `<file>.prototypes`
/// beside a store with another name (test stores share a folder).
fn root(store_path: &str) -> Result<PathBuf, CoreError> {
    let path = Path::new(store_path);
    let (Some(folder), Some(file)) = (path.parent(), path.file_name().and_then(|name| name.to_str())) else {
        return Err(CoreError::invalid("This store has no folder for prototypes."));
    };
    if store_path == crate::store::IN_MEMORY {
        return Err(CoreError::invalid("This store has no folder for prototypes."));
    }
    Ok(folder.join(if file.eq_ignore_ascii_case("OpenBoard.sqlite") {
        "Prototypes".to_string()
    } else {
        format!("{file}.prototypes")
    }))
}

/// A prototype's folder. None of the folders on the way may be a link (a junction, a symbolic
/// link): nothing is written or read through one.
fn home(store_path: &str, project_id: &str, prototype_id: &str, create: bool) -> Result<PathBuf, CoreError> {
    let root = root(store_path)?;
    let project = root.join(attachments::key(project_id));
    let home = project.join(attachments::key(prototype_id));
    for directory in [&root, &project, &home, &home.join("files"), &home.join("run")] {
        if create {
            std::fs::create_dir_all(directory)?;
        }
        if attachments::is_link(directory) {
            return Err(CoreError::invalid("The prototypes folder cannot be a link."));
        }
    }
    Ok(home)
}

/// A saved version, how many files were stored for it, and the files it replaced as (old hash,
/// new hash).
pub(crate) type Saved = (PrototypeVersion, usize, Vec<(String, String)>);

/// Deletes a file that may be read-only (the stored files are).
fn remove_file(path: &Path) -> std::io::Result<()> {
    #[cfg(windows)]
    if let Ok(found) = std::fs::metadata(path) {
        let mut permissions = found.permissions();
        if permissions.readonly() {
            // Windows only: there this clears the one read-only attribute and nothing else.
            #[allow(clippy::permissions_set_readonly_false)]
            permissions.set_readonly(false);
            let _ = std::fs::set_permissions(path, permissions);
        }
    }
    std::fs::remove_file(path)
}

/// Deletes a folder with everything in it, read-only files too. Never follows a link out of it.
fn remove_tree(folder: &Path) {
    if attachments::is_link(folder) || std::fs::remove_dir_all(folder).is_ok() {
        return;
    }
    let mut pending = vec![folder.to_path_buf()];
    while let Some(directory) = pending.pop() {
        for entry in std::fs::read_dir(&directory).into_iter().flatten().flatten() {
            match entry.file_type() {
                Ok(kind) if kind.is_dir() => pending.push(entry.path()),
                Ok(kind) if kind.is_file() => drop(remove_file(&entry.path())),
                _ => {}
            }
        }
    }
    let _ = std::fs::remove_dir_all(folder);
}

/// Deletes a deleted project's prototypes. Errors are ignored: the rows are already gone.
pub(crate) fn remove_project_folder(store_path: &str, project_id: &str) {
    let Ok(root) = root(store_path) else { return };
    if !attachments::is_link(&root) {
        remove_tree(&root.join(attachments::key(project_id)));
    }
}

/// Deletes the folders of prototypes that have no record: what an undone batch made, and what a
/// replacing import left behind. It holds the store's write lock while it looks, so a prototype
/// another process is just creating (its folder is made inside its write) is never taken for one.
pub(crate) fn sweep(store: &ProjectStore) {
    let Ok(root) = root(store.path()) else { return };
    if attachments::is_link(&root) || !root.is_dir() {
        return;
    }
    let connection = store.connection();
    let _ = db::in_write(&connection, || {
        let known: HashSet<(String, String)> = connection
            .prepare("SELECT project_id, id FROM prototype")?
            .query_map([], |row| Ok((row.get::<_, String>(0)?, row.get::<_, String>(1)?)))?
            .filter_map(Result::ok)
            .map(|(project, id)| (attachments::key(&project), attachments::key(&id)))
            .collect();
        let folders = |parent: &Path| {
            let entries = std::fs::read_dir(parent).into_iter().flatten().flatten();
            entries.filter(|entry| entry.file_type().is_ok_and(|kind| kind.is_dir())).collect::<Vec<_>>()
        };
        for project in folders(&root) {
            let project_key = project.file_name().to_string_lossy().into_owned();
            let mut kept = 0;
            for prototype in folders(&project.path()) {
                let key = prototype.file_name().to_string_lossy().into_owned();
                if known.contains(&(project_key.clone(), key)) {
                    kept += 1;
                } else {
                    remove_tree(&prototype.path());
                }
            }
            if kept == 0 {
                remove_tree(&project.path());
            }
        }
        Ok(())
    });
}

// MARK: Files stored by their content

/// `old` as its difference from `new`: the stretch between what the two start with and end with
/// alike. Known ceiling: one stretch, so edits at both ends of a file save little; a real diff
/// (several stretches) is the step up if versions grow.
fn pack(old: &[u8], new: &[u8], new_hash: &str) -> Vec<u8> {
    let prefix = old.iter().zip(new).take_while(|(a, b)| a == b).count();
    let room = old.len().min(new.len()) - prefix;
    let suffix = old.iter().rev().zip(new.iter().rev()).take(room).take_while(|(a, b)| a == b).count();
    let mut packed = format!("OBD1 {new_hash} {prefix} {suffix}\n").into_bytes();
    packed.extend_from_slice(&old[prefix..old.len() - suffix]);
    packed
}

/// The hash of the file a packed file is the difference from.
fn packed_base(packed: &[u8]) -> Option<&str> {
    let line = packed.split(|byte| *byte == b'\n').next()?;
    let mut words = std::str::from_utf8(line).ok()?.split(' ');
    (words.next() == Some("OBD1")).then_some(())?;
    words.next().filter(|hash| is_hash(hash))
}

fn damaged(hash: &str) -> CoreError {
    CoreError::Storage {
        message: format!("A stored file of this prototype is damaged ({}).", &hash[..12.min(hash.len())]),
    }
}

/// The content with this hash: the file itself, or built from the newer file it is kept as a
/// difference from (and then checked against its hash).
fn content(files: &Path, hash: &str, depth: u32) -> Result<Vec<u8>, CoreError> {
    if !is_hash(hash) {
        return Err(damaged(hash));
    }
    match std::fs::read(files.join(hash)) {
        Ok(bytes) => return Ok(bytes),
        Err(error) if error.kind() != std::io::ErrorKind::NotFound => return Err(error.into()),
        Err(_) => {}
    }
    let packed = std::fs::read(files.join(format!("{hash}.delta"))).map_err(|_| {
        CoreError::invalid("This prototype's files are not on this device: an export file and sync carry its record, not its files. Save a new version to bring them.")
    })?;
    let split = packed.iter().position(|byte| *byte == b'\n').ok_or_else(|| damaged(hash))?;
    let header: Vec<&str> = std::str::from_utf8(&packed[..split]).map_err(|_| damaged(hash))?.split(' ').collect();
    let (base, prefix, suffix) = match header.as_slice() {
        ["OBD1", base, prefix, suffix] if depth > 0 => {
            (*base, prefix.parse::<usize>().ok(), suffix.parse::<usize>().ok())
        }
        _ => return Err(damaged(hash)),
    };
    let base = content(files, base, depth - 1)?;
    let (Some(prefix), Some(suffix)) = (prefix, suffix) else { return Err(damaged(hash)) };
    if prefix.checked_add(suffix).is_none_or(|kept| kept > base.len()) {
        return Err(damaged(hash));
    }
    let mut bytes = base[..prefix].to_vec();
    bytes.extend_from_slice(&packed[split + 1..]);
    bytes.extend_from_slice(&base[base.len() - suffix..]);
    if hex(&attachments::sha256(&bytes)) != hash {
        return Err(damaged(hash));
    }
    Ok(bytes)
}

/// How long a chain of differences may be before it is taken for damage.
const DEPTH: u32 = 64;

/// Writes `bytes` to `path` through a temporary file, so a reader never sees half of it.
fn write_whole(path: &Path, bytes: &[u8]) -> Result<(), CoreError> {
    let pending = path.with_extension(format!("{}.tmp", uuid::Uuid::new_v4().simple()));
    let written = std::fs::write(&pending, bytes).and_then(|()| std::fs::rename(&pending, path));
    if let Err(error) = written {
        let _ = std::fs::remove_file(&pending);
        // Another writer put the same content there first: it is the same file.
        if !path.exists() {
            return Err(error.into());
        }
    }
    Ok(())
}

/// Stores `bytes` under their hash unless they are there already. Returns whether a file was made.
fn store_content(files: &Path, hash: &str, bytes: &[u8]) -> Result<bool, CoreError> {
    let path = files.join(hash);
    if path.exists() || files.join(format!("{hash}.delta")).exists() {
        return Ok(false);
    }
    write_whole(&path, bytes)?;
    read_only(&path);
    Ok(true)
}

/// Read-only: a run folder's hard link to a stored file can't be used to change it.
fn read_only(path: &Path) {
    if let Ok(found) = std::fs::metadata(path) {
        let mut permissions = found.permissions();
        if !permissions.readonly() {
            permissions.set_readonly(true);
            let _ = std::fs::set_permissions(path, permissions);
        }
    }
}

/// After a save: each replaced file (`old`, still whole) is rewritten as its difference from the
/// file that replaced it (`new`), when that is at most half its size.
fn compact(files: &Path, replaced: &[(String, String)]) {
    for (old, new) in replaced {
        let (old_path, new_path) = (files.join(old), files.join(new));
        let (Ok(old_bytes), Ok(new_bytes)) = (std::fs::read(&old_path), std::fs::read(&new_path)) else { continue };
        let packed = pack(&old_bytes, &new_bytes, new);
        if packed.len() <= old_bytes.len() / 2 && write_whole(&files.join(format!("{old}.delta")), &packed).is_ok() {
            let _ = remove_file(&old_path);
        }
    }
}

/// Deletes the stored files no version uses any more (and no kept difference is built from), the
/// run folders of versions that are gone, and what an interrupted write left.
fn collect(conn: &Connection, home: &Path, prototype_id: &str) -> Result<(), CoreError> {
    let kept = versions(conn, prototype_id)?;
    let files = home.join("files");
    let mut live: HashSet<String> =
        kept.iter().flat_map(|version| &version.files).map(|file| file.hash.clone()).collect();
    let mut pending: Vec<String> = live.iter().cloned().collect();
    while let Some(hash) = pending.pop() {
        if let Ok(packed) = std::fs::read(files.join(format!("{hash}.delta")))
            && let Some(base) = packed_base(&packed)
            && live.insert(base.to_string())
        {
            pending.push(base.to_string());
        }
    }
    for entry in std::fs::read_dir(&files).into_iter().flatten().flatten() {
        let name = entry.file_name().to_string_lossy().into_owned();
        if !live.contains(name.strip_suffix(".delta").unwrap_or(&name)) {
            let _ = remove_file(&entry.path());
        }
    }
    let runs: HashSet<String> = kept.iter().map(|version| format!("{}{}", version.number, version.variant)).collect();
    for entry in std::fs::read_dir(home.join("run")).into_iter().flatten().flatten() {
        if !runs.contains(entry.file_name().to_string_lossy().as_ref()) {
            remove_tree(&entry.path());
        }
    }
    Ok(())
}

/// One version under its real file names, in `run/<version><variant>`: the folder a browser or the
/// app's web view is pointed at. Made once (the version never changes) and reused; the prototype's
/// other run folders go, so there is one at a time. A whole stored file is hard-linked (no bytes
/// copied; copied where the disk has no hard links), a file kept as a difference is written out.
fn materialize(home: &Path, version: &PrototypeVersion) -> Result<PathBuf, CoreError> {
    let run = home.join("run");
    let name = format!("{}{}", version.number, version.variant);
    let folder = run.join(&name);
    if !folder.is_dir() {
        let pending = run.join(format!("{name}.{}.tmp", uuid::Uuid::new_v4().simple()));
        let made = (|| -> Result<(), CoreError> {
            for file in &version.files {
                // The list may have come from an export file: checked again before it names a path.
                if clean_path(&file.path)? != file.path || !is_hash(&file.hash) {
                    return Err(damaged(&file.hash));
                }
                let target = pending.join(&file.path);
                std::fs::create_dir_all(target.parent().unwrap_or(&pending))?;
                let stored = home.join("files").join(&file.hash);
                // Deleting an older run folder may have taken the mark off the file they share.
                read_only(&stored);
                if std::fs::hard_link(&stored, &target).is_err() {
                    std::fs::write(&target, content(&home.join("files"), &file.hash, DEPTH)?)?;
                }
            }
            Ok(std::fs::rename(&pending, &folder)?)
        })();
        if let Err(error) = made {
            remove_tree(&pending);
            if !folder.is_dir() {
                return Err(error);
            }
        }
    }
    for entry in std::fs::read_dir(&run).into_iter().flatten().flatten() {
        if entry.file_name().to_string_lossy() != name.as_str() {
            remove_tree(&entry.path());
        }
    }
    Ok(folder)
}

// MARK: The store's methods

impl ProjectStore {
    /// A project's prototypes, the newest first; `archived` lists the archived ones instead.
    pub fn prototypes(&self, project_id: String, archived: bool) -> Result<Vec<Prototype>, CoreError> {
        let connection = self.connection();
        db::project(&connection, &project_id)?;
        list(&connection, Some(&project_id), archived)
    }

    pub fn prototype(&self, id: String) -> Result<Prototype, CoreError> {
        read(&self.connection(), &id)
    }

    /// Its versions, newest first, each with its variants in order.
    pub fn prototype_versions(&self, id: String) -> Result<Vec<PrototypeVersion>, CoreError> {
        let connection = self.connection();
        read(&connection, &id)?;
        versions(&connection, &id)
    }

    /// Its comments, oldest first.
    pub fn prototype_comments(&self, id: String) -> Result<Vec<PrototypeComment>, CoreError> {
        let connection = self.connection();
        read(&connection, &id)?;
        comments(&connection, &id)
    }

    /// A new prototype in a project, from files given as text or read from disk, or from a folder.
    pub fn create_prototype(
        &self,
        project_id: String,
        name: String,
        description: String,
        files: Vec<NewFile>,
        folder: Option<String>,
        note: String,
    ) -> Result<Prototype, CoreError> {
        let name = required_text(&name, "Prototype name")?;
        let (listed, contents) = assemble(&[], gather(&files, folder.as_deref())?, true, &[])?;
        let actor = self.current_actor();
        let mut connection = self.connection();
        let transaction = db::write(&mut connection)?;
        db::project(&transaction, &project_id)?;
        let now = db::now_millis();
        let prototype = Prototype {
            id: db::new_id(),
            project_id: project_id.clone(),
            number: transaction.query_row(
                "SELECT COALESCE(max(number), 0) + 1 FROM prototype WHERE project_id = ?1",
                [&project_id],
                |row| row.get(0),
            )?,
            name,
            description: description.trim().to_string(),
            state: "draft".into(),
            approved_version: None,
            tweaks: json!({}),
            variant: String::new(),
            task_id: None,
            errors: Value::Null,
            created_at: now,
            updated_at: now,
            created_by: actor.clone(),
            archived_at: None,
            version: 1,
            variants: vec!["A".into()],
            open_comments: 0,
        };
        let home = home(self.path(), &project_id, &prototype.id, true)?;
        let saved = (|| {
            for (hash, bytes) in &contents {
                store_content(&home.join("files"), hash, bytes)?;
            }
            write(&transaction, &prototype)?;
            let first = PrototypeVersion {
                prototype_id: prototype.id.clone(),
                number: 1,
                variant: "A".into(),
                at: now,
                actor: actor.clone(),
                note: note.trim().to_string(),
                files: listed,
            };
            write_version(&transaction, &first)?;
            record(&transaction, &prototype, "created", "", &prototype.name, &actor)?;
            transaction.commit()
        })();
        if let Err(error) = saved {
            remove_tree(&home);
            return Err(error);
        }
        Ok(prototype)
    }

    /// A new version of a prototype, or with `variant` another variant of its newest version. The
    /// files not given carry over from the version before (from the variant the user picked of it)
    /// unless `replace` or `folder` says the files given are all of them. Returns the version and
    /// how many files had to be stored for it.
    pub fn save_prototype_version(
        &self,
        id: String,
        change: VersionChange,
    ) -> Result<(PrototypeVersion, usize), CoreError> {
        let (version, stored, replaced) = self.save_version(&id, change)?;
        self.tidy_prototype(&id, &replaced);
        Ok((version, stored))
    }

    /// After a save that is final: packs the files it replaced and deletes what no version uses.
    /// Inside a transaction that could still be undone (a batch, a tool's own) it does nothing; the
    /// caller asks again once that has ended, or the next save does the deleting. It holds the
    /// store's write lock, so no other process is between storing a file and saving its version.
    pub(crate) fn tidy_prototype(&self, id: &str, replaced: &[(String, String)]) {
        let connection = self.connection();
        if !connection.is_autocommit() {
            return;
        }
        let _ = db::in_write(&connection, || {
            let prototype = read(&connection, id)?;
            let home = home(self.path(), &prototype.project_id, &prototype.id, false)?;
            compact(&home.join("files"), replaced);
            collect(&connection, &home, id)
        });
    }

    /// `save_prototype_version` without the tidying: the version, how many files were stored, and
    /// the files it replaced as (old hash, new hash), for `tidy_prototype`.
    pub(crate) fn save_version(&self, id: &str, change: VersionChange) -> Result<Saved, CoreError> {
        let incoming = gather(&change.files, change.folder.as_deref())?;
        let whole = change.replace || change.folder.as_deref().is_some_and(|folder| !folder.trim().is_empty());
        let variant = change.variant.as_deref().map(parse_variant).transpose()?.filter(|variant| variant != "A");
        let actor = self.current_actor();
        let mut connection = self.connection();
        let transaction = db::write(&mut connection)?;
        let mut prototype = read(&transaction, id)?;
        let existing = versions(&transaction, id)?;
        let latest = prototype.version;
        let of_latest = |variant: &str| existing.iter().find(|v| v.number == latest && v.variant == variant);
        // A variant is built beside A; a new version goes on from the variant the user picked.
        let base = match &variant {
            Some(_) => of_latest("A"),
            None => of_latest(&prototype.variant).or_else(|| of_latest("A")),
        };
        let before = base.map(|version| version.files.clone()).unwrap_or_default();
        if let Some(variant) = &variant
            && of_latest(variant).is_some()
        {
            return Err(CoreError::invalid(format!(
                "Version {latest} already has variant {variant}. A saved version doesn't change: save a new version."
            )));
        }
        let (listed, contents) = assemble(&before, incoming, whole, &change.remove)?;
        if variant.is_none() && base.is_some() && listed == before {
            return Err(CoreError::invalid(format!("Nothing changed: version {latest} already has these files.")));
        }
        let home = home(self.path(), &prototype.project_id, &prototype.id, true)?;
        let files = home.join("files");
        let mut made = HashSet::new();
        for (hash, bytes) in &contents {
            if store_content(&files, hash, bytes)? {
                made.insert(hash.clone());
            }
        }
        let now = db::now_millis();
        let version = PrototypeVersion {
            prototype_id: id.to_string(),
            number: if variant.is_some() { latest } else { latest + 1 },
            variant: variant.clone().unwrap_or_else(variant_a),
            at: now,
            actor: actor.clone(),
            note: change.note.trim().to_string(),
            files: listed,
        };
        write_version(&transaction, &version)?;
        let shown =
            |number: i64, variant: &str| format!("Version {number}{}", if variant == "A" { "" } else { variant });
        record(
            &transaction,
            &prototype,
            "version",
            &shown(latest, "A"),
            &shown(version.number, &version.variant),
            &actor,
        )?;
        prototype.updated_at = now;
        if variant.is_none() {
            prototype.variant = String::new();
            // Approval was of the version before; this one is to be looked at again.
            if prototype.state == "approved" {
                record(&transaction, &prototype, "state", state_name("approved"), state_name("review"), &actor)?;
                prototype.state = "review".into();
                prototype.approved_version = None;
            }
            transaction.execute(
                "DELETE FROM prototype_version WHERE prototype_id = ?1 AND number <= ?2 AND number IS NOT ?3",
                params![id, version.number - KEPT_VERSIONS, prototype.approved_version],
            )?;
        }
        write(&transaction, &prototype)?;
        transaction.commit()?;
        let replaced: Vec<(String, String)> = before
            .iter()
            .filter_map(|old| {
                let new = version.files.iter().find(|new| new.path == old.path)?;
                (new.hash != old.hash && made.contains(&new.hash)).then(|| (old.hash.clone(), new.hash.clone()))
            })
            .collect();
        Ok((version, made.len(), replaced))
    }

    /// Changes the name or the description; `None` leaves one as it is.
    pub fn update_prototype(
        &self,
        id: String,
        name: Option<String>,
        description: Option<String>,
    ) -> Result<Prototype, CoreError> {
        self.edit_prototype(&id, |transaction, prototype, actor| {
            if let Some(name) = name {
                let name = required_text(&name, "Prototype name")?;
                if name != prototype.name {
                    record(transaction, prototype, "name", &prototype.name, &name, actor)?;
                    prototype.name = name;
                }
            }
            if let Some(description) = description.map(|text| text.trim().to_string())
                && description != prototype.description
            {
                record(transaction, prototype, "description", &prototype.description, &description, actor)?;
                prototype.description = description;
            }
            Ok(())
        })
    }

    /// Sets the state (`draft`, `review`, `approved`). Approving remembers the newest version as the
    /// approved one. Agents can't approve: their tools refuse it before this is reached.
    pub fn set_prototype_state(&self, id: String, state: String) -> Result<Prototype, CoreError> {
        let state = parse_state(&state)?;
        self.edit_prototype(&id, |transaction, prototype, actor| {
            if prototype.state != state {
                record(transaction, prototype, "state", state_name(&prototype.state), state_name(state), actor)?;
                prototype.state = state.into();
                prototype.approved_version = (state == "approved").then_some(prototype.version);
            }
            Ok(())
        })
    }

    /// Links the prototype to a work item of its project, or with `None` to none.
    pub fn set_prototype_task(&self, id: String, task_id: Option<String>) -> Result<Prototype, CoreError> {
        self.edit_prototype(&id, |transaction, prototype, actor| {
            let key = |task_id: &Option<String>| -> Result<String, CoreError> {
                let Some(task) = task_id.as_deref().map(|id| db::task(transaction, id)).transpose()? else {
                    return Ok(String::new());
                };
                if task.project_id != prototype.project_id {
                    return Err(CoreError::invalid("A prototype links to a work item of its own project."));
                }
                Ok(format!("{}-{}", db::project(transaction, &task.project_id)?.key, task.number))
            };
            if task_id != prototype.task_id {
                record(transaction, prototype, "work item", &key(&prototype.task_id)?, &key(&task_id)?, actor)?;
                prototype.task_id = task_id;
            }
            Ok(())
        })
    }

    pub fn set_prototype_archived(&self, id: String, archived: bool) -> Result<Prototype, CoreError> {
        self.edit_prototype(&id, |transaction, prototype, actor| {
            if prototype.archived_at.is_some() != archived {
                record(
                    transaction,
                    prototype,
                    if archived { "archived" } else { "restored" },
                    "",
                    &prototype.name,
                    actor,
                )?;
                prototype.archived_at = archived.then(db::now_millis);
            }
            Ok(())
        })
    }

    /// The values the user left the tweaks at: an object of knob name and value.
    pub fn set_prototype_tweaks(&self, id: String, values: Value) -> Result<Prototype, CoreError> {
        let plain = values.as_object().is_some_and(|values| {
            values.len() <= 24
                && values.iter().all(|(name, value)| {
                    name.len() <= 40
                        && match value {
                            Value::String(text) => text.len() <= 100,
                            Value::Number(_) | Value::Bool(_) => true,
                            _ => false,
                        }
                })
        });
        if !plain {
            return Err(CoreError::invalid(
                "Tweak values are an object of knob name and a number, a word, or true or false.",
            ));
        }
        self.edit_prototype(&id, |transaction, prototype, actor| {
            if prototype.tweaks != values {
                record(
                    transaction,
                    prototype,
                    "tweaks",
                    &tweaks_in_words(&prototype.tweaks),
                    &tweaks_in_words(&values),
                    actor,
                )?;
                prototype.tweaks = values;
            }
            Ok(())
        })
    }

    /// The variant of the newest version the user goes on with; empty for none picked.
    pub fn pick_prototype_variant(&self, id: String, variant: String) -> Result<Prototype, CoreError> {
        let variant = if variant.trim().is_empty() { String::new() } else { parse_variant(&variant)? };
        self.edit_prototype(&id, |transaction, prototype, actor| {
            if !variant.is_empty() && !prototype.variants.contains(&variant) {
                return Err(CoreError::invalid(format!(
                    "Version {} has no variant {variant}. It has: {}.",
                    prototype.version,
                    prototype.variants.join(", ")
                )));
            }
            if prototype.variant != variant {
                record(transaction, prototype, "variant", &prototype.variant, &variant, actor)?;
                prototype.variant = variant;
            }
            Ok(())
        })
    }

    /// The JavaScript errors of the run that just happened in the app, for agents to read. Not an
    /// edit: nothing goes to History and the prototype's time doesn't change.
    pub fn set_prototype_errors(
        &self,
        id: String,
        version: i64,
        variant: String,
        messages: Vec<String>,
    ) -> Result<(), CoreError> {
        let messages: Vec<String> = messages.iter().take(20).map(|message| cut(message, 500)).collect();
        let errors = if messages.is_empty() {
            String::new()
        } else {
            json!({ "version": version, "variant": variant, "at": db::now_millis(), "messages": messages }).to_string()
        };
        let changed =
            self.connection().execute("UPDATE prototype SET errors = ?2 WHERE id = ?1", params![id, errors])?;
        if changed == 0 { Err(CoreError::not_found(&id)) } else { Ok(()) }
    }

    /// A comment on the running page: on an element (`selector`, its `element_text`, and `place`,
    /// JSON of where it is) or, with those empty, on the prototype as a whole.
    #[allow(clippy::too_many_arguments)]
    pub fn add_prototype_comment(
        &self,
        id: String,
        text: String,
        selector: String,
        element_text: String,
        place: String,
        version: i64,
        variant: String,
    ) -> Result<PrototypeComment, CoreError> {
        let text = cut(&required_text(&text, "A comment")?, 2000);
        // The place comes from the page: kept only as a JSON object.
        let place = match serde_json::from_str::<Value>(&place) {
            Ok(Value::Object(place)) if place.len() <= 8 => Value::Object(place).to_string(),
            _ => String::new(),
        };
        let actor = self.current_actor();
        let mut connection = self.connection();
        let transaction = db::write(&mut connection)?;
        let prototype = read(&transaction, &id)?;
        let comment = PrototypeComment {
            id: db::new_id(),
            prototype_id: id.clone(),
            number: transaction.query_row(
                "SELECT COALESCE(max(number), 0) + 1 FROM prototype_comment WHERE prototype_id = ?1",
                [&id],
                |row| row.get(0),
            )?,
            version: if version > 0 { version } else { prototype.version },
            variant: parse_variant(&variant).unwrap_or_else(|_| variant_a()),
            text,
            selector: cut(selector.trim(), 500),
            element_text: cut(element_text.trim(), 200),
            place: cut(&place, 500),
            state: "open".into(),
            reply: String::new(),
            created_at: db::now_millis(),
            actor: actor.clone(),
            resolved_at: None,
            resolved_by: String::new(),
        };
        write_comment(&transaction, &comment)?;
        record(&transaction, &prototype, "comment", "", &cut(&comment.text, 200), &actor)?;
        transaction.commit()?;
        Ok(comment)
    }

    /// Resolves a comment (by its number) with a reply, or opens it again.
    pub fn resolve_prototype_comment(
        &self,
        id: String,
        number: i64,
        resolved: bool,
        reply: String,
    ) -> Result<PrototypeComment, CoreError> {
        let actor = self.current_actor();
        let mut connection = self.connection();
        let transaction = db::write(&mut connection)?;
        let prototype = read(&transaction, &id)?;
        let mut comment = comments(&transaction, &id)?
            .into_iter()
            .find(|comment| comment.number == number)
            .ok_or_else(|| CoreError::invalid(format!("This prototype has no comment {number}.")))?;
        if (comment.state == "resolved") != resolved {
            comment.state = if resolved { "resolved" } else { "open" }.into();
            comment.resolved_at = resolved.then(db::now_millis);
            comment.resolved_by = if resolved { actor.clone() } else { String::new() };
            let (field, text) = if resolved { ("comment resolved", reply.trim()) } else { ("comment reopened", "") };
            record(&transaction, &prototype, field, &cut(&comment.text, 200), &cut(text, 200), &actor)?;
        }
        if resolved {
            comment.reply = cut(reply.trim(), 2000);
        }
        write_comment(&transaction, &comment)?;
        transaction.commit()?;
        Ok(comment)
    }

    /// The folder with one version's files under their real names, made if it isn't there: what the
    /// app's web view (or a browser) is pointed at. The newest version and the picked variant
    /// unless others are named.
    pub fn prototype_folder(
        &self,
        id: String,
        version: Option<i64>,
        variant: Option<String>,
    ) -> Result<String, CoreError> {
        let (prototype, version) = self.prototype_version(&id, version, variant)?;
        let home = home(self.path(), &prototype.project_id, &prototype.id, true)?;
        Ok(materialize(&home, &version)?.to_string_lossy().into_owned())
    }

    /// One file of a version, as stored.
    pub fn prototype_file(
        &self,
        id: String,
        version: Option<i64>,
        variant: Option<String>,
        path: String,
    ) -> Result<Vec<u8>, CoreError> {
        let (prototype, version) = self.prototype_version(&id, version, variant)?;
        let file = version.files.iter().find(|file| file.path.eq_ignore_ascii_case(path.trim())).ok_or_else(|| {
            let known: Vec<&str> = version.files.iter().map(|file| file.path.as_str()).collect();
            CoreError::invalid(format!("Version {} has no file '{path}'. Files: {}.", version.number, known.join(", ")))
        })?;
        let home = home(self.path(), &prototype.project_id, &prototype.id, false)?;
        content(&home.join("files"), &file.hash, DEPTH)
    }

    /// The bytes a project's prototypes take on disk (stored files and run folders).
    pub fn prototypes_size(&self, project_id: String) -> u64 {
        let Ok(root) = root(self.path()) else { return 0 };
        let mut pending = vec![root.join(attachments::key(&project_id))];
        let mut total = 0;
        while let Some(directory) = pending.pop() {
            if attachments::is_link(&directory) {
                continue;
            }
            for entry in std::fs::read_dir(&directory).into_iter().flatten().flatten() {
                match std::fs::symlink_metadata(entry.path()) {
                    Ok(found) if found.is_dir() => pending.push(entry.path()),
                    Ok(found) if found.is_file() => total += found.len(),
                    _ => {}
                }
            }
        }
        total
    }

    /// A version (the newest, and the picked variant, unless others are named) with its prototype.
    fn prototype_version(
        &self,
        id: &str,
        version: Option<i64>,
        variant: Option<String>,
    ) -> Result<(Prototype, PrototypeVersion), CoreError> {
        let connection = self.connection();
        let prototype = read(&connection, id)?;
        let number = version.unwrap_or(prototype.version);
        let variant = match variant.filter(|variant| !variant.trim().is_empty()) {
            Some(variant) => parse_variant(&variant)?,
            None if number == prototype.version && !prototype.variant.is_empty() => prototype.variant.clone(),
            None => variant_a(),
        };
        let found = versions(&connection, id)?.into_iter().find(|v| v.number == number && v.variant == variant);
        let version = found.ok_or_else(|| {
            CoreError::invalid(format!(
                "This prototype has no version {number}{}. Its newest is {}; the last {KEPT_VERSIONS} are kept.",
                if variant == "A" { String::new() } else { format!(" variant {variant}") },
                prototype.version
            ))
        })?;
        Ok((prototype, version))
    }

    /// One edit of a prototype's record: read, changed by `edit` (which records what it changes),
    /// and written in one transaction.
    fn edit_prototype(
        &self,
        id: &str,
        edit: impl FnOnce(&Connection, &mut Prototype, &str) -> Result<(), CoreError>,
    ) -> Result<Prototype, CoreError> {
        let actor = self.current_actor();
        let mut connection = self.connection();
        let transaction = db::write(&mut connection)?;
        let mut prototype = read(&transaction, id)?;
        let before = prototype.clone();
        edit(&transaction, &mut prototype, &actor)?;
        if prototype != before {
            prototype.updated_at = db::now_millis();
            write(&transaction, &prototype)?;
        }
        transaction.commit()?;
        Ok(prototype)
    }
}

fn cut(text: &str, characters: usize) -> String {
    text.chars().take(characters).collect()
}

/// Tweak values as History shows them: "Spacing 12, Dense on".
fn tweaks_in_words(values: &Value) -> String {
    let words = values.as_object().into_iter().flatten().map(|(name, value)| match value {
        Value::Bool(on) => format!("{name} {}", if *on { "on" } else { "off" }),
        Value::String(text) => format!("{name} {text}"),
        other => format!("{name} {other}"),
    });
    words.collect::<Vec<_>>().join(", ")
}

// MARK: Export and import

/// Every prototype (of one project, with `only`) for the export file: records, versions as file
/// lists, and comments. The files themselves stay on this device, and so do the errors of a run.
pub(crate) fn export(conn: &Connection, only: Option<&str>) -> Result<Vec<Exported>, CoreError> {
    let mut all = list(conn, only, false)?;
    all.extend(list(conn, only, true)?);
    all.sort_by(|a, b| (&a.project_id, a.number).cmp(&(&b.project_id, b.number)));
    all.into_iter()
        .map(|prototype| {
            Ok(Exported {
                versions: versions(conn, &prototype.id)?,
                comments: comments(conn, &prototype.id)?,
                prototype: Prototype { errors: Value::Null, ..prototype },
            })
        })
        .collect()
}

/// Brings an export file's prototypes in. One with the id of a prototype here replaces its record,
/// versions, and comments; one whose project isn't here is dropped. What a file can't be trusted
/// with is set right: the state, the variants, the paths and hashes of its file lists.
pub(crate) fn import(conn: &Connection, exported: &[Exported]) -> Result<(), CoreError> {
    for item in exported {
        let mut prototype = item.prototype.clone();
        if !db::project_exists(conn, &prototype.project_id)? || prototype.name.trim().is_empty() {
            continue;
        }
        let taken: Option<String> = conn
            .query_row(
                "SELECT id FROM prototype WHERE project_id = ?1 AND number = ?2",
                params![prototype.project_id, prototype.number],
                |row| row.get(0),
            )
            .optional()?;
        let here = read(conn, &prototype.id).ok();
        if let Some(here) = &here {
            // Its number and project are this store's.
            if here.project_id != prototype.project_id {
                continue;
            }
            prototype.number = here.number;
        } else if prototype.number < 1 || taken.is_some() {
            prototype.number = conn.query_row(
                "SELECT COALESCE(max(number), 0) + 1 FROM prototype WHERE project_id = ?1",
                [&prototype.project_id],
                |row| row.get(0),
            )?;
        }
        prototype.state = parse_state(&prototype.state).unwrap_or("draft").into();
        prototype.variant = parse_variant(&prototype.variant).unwrap_or_default();
        prototype.task_id = prototype
            .task_id
            .filter(|task| db::task(conn, task).is_ok_and(|task| task.project_id == prototype.project_id));
        prototype.errors = here.map_or(Value::Null, |here| here.errors);
        write(conn, &prototype)?;
        conn.execute("DELETE FROM prototype_version WHERE prototype_id = ?1", [&prototype.id])?;
        conn.execute("DELETE FROM prototype_comment WHERE prototype_id = ?1", [&prototype.id])?;
        for version in &item.versions {
            let sound = version
                .files
                .iter()
                .all(|file| clean_path(&file.path).is_ok_and(|path| path == file.path) && is_hash(&file.hash));
            if let Ok(variant) = parse_variant(&version.variant)
                && sound
                && version.number > 0
            {
                write_version(
                    conn,
                    &PrototypeVersion { prototype_id: prototype.id.clone(), variant, ..version.clone() },
                )?;
            }
        }
        for comment in &item.comments {
            if comment.text.trim().is_empty() || uuid::Uuid::try_parse(&comment.id).is_err() {
                continue;
            }
            let state = if comment.state == "resolved" { "resolved" } else { "open" };
            write_comment(
                conn,
                &PrototypeComment { prototype_id: prototype.id.clone(), state: state.into(), ..comment.clone() },
            )?;
        }
    }
    Ok(())
}

// MARK: Tools for agents

/// The prototype tools MCP clients see, after the work item tools.
pub(crate) const TOOLS: &[Tool] = &[
    Tool {
        name: "list_prototypes",
        description: "List a project's prototypes (small clickable web pages the user tries in the app): id (WEB-P3), name, state, newest version, open comments, and JavaScript errors of the last run.",
        schema: || {
            json!({
                "type": "object",
                "properties": {
                    "project": { "type": "string", "description": "Project key, like WEB" },
                    "archived": { "type": "boolean", "description": "List the archived prototypes instead" }
                },
                "required": ["project"]
            })
        },
    },
    Tool {
        name: "get_prototype",
        description: "Read one prototype (WEB-P3): its record, state, tweak values, the picked variant, the file list, the open comments with the element each points at, and the JavaScript errors of its last run in the app. File texts come only for the paths named in files.",
        schema: || {
            json!({
                "type": "object",
                "properties": {
                    "id": { "type": "string", "description": "Prototype id, like WEB-P3" },
                    "files": { "type": "array", "items": { "type": "string" }, "description": "Paths whose text to return, like index.html" },
                    "version": { "type": "integer", "description": "A version other than the newest" },
                    "variant": { "type": "string", "enum": ["A", "B", "C"] },
                    "comments": { "type": "string", "enum": ["open", "all"], "description": "all adds the resolved comments" },
                    "versions": { "type": "boolean", "description": "Add the list of kept versions" },
                    "run_folder": { "type": "boolean", "description": "Add the path of a folder with this version's files under their real names, to open in a browser" }
                },
                "required": ["id"]
            })
        },
    },
    Tool {
        name: "create_prototype",
        description: "Create a prototype in a project: plain HTML, CSS, and JavaScript with an index.html, no build step, nothing loaded from the network (it runs without one). Give files as {path, text}, or as {path, source} with the absolute path of a file to read (images), or folder, a folder on disk. Kinds: html, css, js, json, svg, png, jpg, webp, gif, woff2; 1 MB a file, 5 MB together.",
        schema: || {
            json!({
                "type": "object",
                "properties": {
                    "project": { "type": "string", "description": "Project key, like WEB" },
                    "name": { "type": "string" },
                    "description": { "type": "string", "description": "One line on what it shows" },
                    "files": { "type": "array", "items": { "type": "object", "properties": { "path": { "type": "string" }, "text": { "type": "string" }, "source": { "type": "string" } }, "required": ["path"] } },
                    "folder": { "type": "string", "description": "In place of files: the absolute path of a folder" },
                    "note": { "type": "string", "description": "One line on this version" },
                    "task": { "type": "string", "description": "A work item to link, like WEB-12" }
                },
                "required": ["project", "name"]
            })
        },
    },
    Tool {
        name: "update_prototype",
        description: "Change a prototype. With files or folder it saves a new version: the files given replace those with the same path and the rest carry over (replace: true, or folder, makes the files given the whole version; remove drops paths); variant B or C adds another variant to the newest version instead. Also sets name, description, state (draft or review; only the user approves, in the app), and the linked work item. The last 20 versions are kept.",
        schema: || {
            json!({
                "type": "object",
                "properties": {
                    "id": { "type": "string", "description": "Prototype id, like WEB-P3" },
                    "files": { "type": "array", "items": { "type": "object", "properties": { "path": { "type": "string" }, "text": { "type": "string" }, "source": { "type": "string" } }, "required": ["path"] } },
                    "folder": { "type": "string" },
                    "replace": { "type": "boolean" },
                    "remove": { "type": "array", "items": { "type": "string" } },
                    "variant": { "type": "string", "enum": ["B", "C"] },
                    "note": { "type": "string", "description": "One line on what this version changes" },
                    "name": { "type": "string" },
                    "description": { "type": "string" },
                    "state": { "type": "string", "enum": ["draft", "review"] },
                    "task": { "type": "string", "description": "A work item to link, like WEB-12; empty unlinks" }
                },
                "required": ["id"]
            })
        },
    },
    Tool {
        name: "resolve_prototype_comment",
        description: "Resolve a comment on a prototype, by its number from get_prototype, with a reply that says what the new version does about it.",
        schema: || {
            json!({
                "type": "object",
                "properties": {
                    "id": { "type": "string", "description": "Prototype id, like WEB-P3" },
                    "comment": { "type": "integer" },
                    "reply": { "type": "string" }
                },
                "required": ["id", "comment", "reply"]
            })
        },
    },
    Tool {
        name: "archive_prototype",
        description: "Archive a prototype: it leaves the list but is kept with its versions and comments until restored.",
        schema: || json!({ "type": "object", "properties": { "id": { "type": "string" } }, "required": ["id"] }),
    },
    Tool {
        name: "restore_prototype",
        description: "Bring an archived prototype back to the list.",
        schema: || json!({ "type": "object", "properties": { "id": { "type": "string" } }, "required": ["id"] }),
    },
    Tool {
        name: "hand_off_prototype",
        description: "The brief for building the real thing from a prototype the user approved: the approved version's files with their text, the picked variant, the tweak values, every comment, and the linked work item. Refused until the user approves it in the app.",
        schema: || json!({ "type": "object", "properties": { "id": { "type": "string" } }, "required": ["id"] }),
    },
];

/// `WEB-P3` → the project and the prototype.
fn find(store: &ProjectStore, id: &str) -> Result<(Project, Prototype), CoreError> {
    let id = id.trim();
    let parsed = id.rsplit_once('-').and_then(|(key, number)| {
        let number = number.strip_prefix(['P', 'p'])?.parse::<i64>().ok()?;
        Some((key, number))
    });
    let (key, number) =
        parsed.ok_or_else(|| CoreError::invalid(format!("'{id}' is not a prototype id. Ids look like WEB-P3.")))?;
    let project = crate::agent::project_by_key(store, key)?;
    let connection = store.connection();
    let found: Option<String> = connection
        .query_row(
            "SELECT id FROM prototype WHERE project_id = ?1 AND number = ?2",
            params![project.id, number],
            |row| row.get(0),
        )
        .optional()?;
    let prototype = read(&connection, &found.ok_or_else(|| CoreError::invalid(format!("No prototype {id}.")))?)?;
    Ok((project, prototype))
}

fn key_of(project: &Project, prototype: &Prototype) -> String {
    format!("{}-P{}", project.key, prototype.number)
}

fn text(args: &Map<String, Value>, key: &str) -> Option<String> {
    match args.get(key)? {
        Value::String(text) => Some(text.clone()),
        Value::Null => None,
        other => Some(other.to_string()),
    }
}

fn required(args: &Map<String, Value>, key: &str) -> Result<String, CoreError> {
    text(args, key)
        .filter(|text| !text.trim().is_empty())
        .ok_or_else(|| CoreError::invalid(format!("'{key}' is required.")))
}

/// A whole number given as a JSON number or as the command's text.
fn number(args: &Map<String, Value>, key: &str) -> Result<Option<i64>, CoreError> {
    let found = match args.get(key) {
        None | Some(Value::Null) => return Ok(None),
        Some(Value::String(text)) => text.trim().parse::<i64>().ok(),
        Some(other) => other.as_i64(),
    };
    found
        .filter(|number| *number > 0)
        .map(Some)
        .ok_or_else(|| CoreError::invalid(format!("'{key}' takes a whole number above 0.")))
}

fn flag(args: &Map<String, Value>, key: &str) -> bool {
    args.get(key).and_then(Value::as_bool).unwrap_or(false)
}

fn strings(args: &Map<String, Value>, key: &str) -> Vec<String> {
    let items = args.get(key).and_then(Value::as_array).map_or(&[][..], Vec::as_slice);
    items.iter().filter_map(|item| item.as_str().map(str::to_string)).collect()
}

fn new_files(args: &Map<String, Value>) -> Result<Vec<NewFile>, CoreError> {
    let Some(files) = args.get("files").filter(|files| !files.is_null()) else { return Ok(Vec::new()) };
    serde_json::from_value(files.clone()).map_err(|error| {
        CoreError::invalid(format!("'files' is a list of {{\"path\": \"index.html\", \"text\": \"…\"}} ({error})."))
    })
}

/// A linked work item (`WEB-12`) as its id; empty unlinks.
fn task_id(store: &ProjectStore, key: &str) -> Result<Option<String>, CoreError> {
    if key.trim().is_empty() { Ok(None) } else { crate::agent::task_by_key(store, key).map(|task| Some(task.id)) }
}

/// A prototype as a list shows it: what an agent needs to pick one, and nothing empty.
fn short_json(project: &Project, prototype: &Prototype) -> Value {
    let mut value = json!({
        "id": key_of(project, prototype),
        "name": prototype.name,
        "state": prototype.state,
        "version": prototype.version,
    });
    if prototype.open_comments > 0 {
        value["comments"] = json!(prototype.open_comments);
    }
    let errors = prototype.errors["messages"].as_array().map_or(0, Vec::len);
    if errors > 0 {
        value["errors"] = json!(errors);
    }
    if prototype.archived_at.is_some() {
        value["archived"] = json!(true);
    }
    value
}

fn comment_json(comment: &PrototypeComment) -> Value {
    let mut value = json!({ "comment": comment.number, "text": comment.text, "version": comment.version });
    let fields = [
        ("variant", if comment.variant == "A" { "" } else { comment.variant.as_str() }),
        ("selector", comment.selector.as_str()),
        ("element_text", comment.element_text.as_str()),
        ("state", if comment.state == "open" { "" } else { comment.state.as_str() }),
        ("reply", comment.reply.as_str()),
        ("by", comment.actor.as_str()),
    ];
    for (key, field) in fields {
        if !field.is_empty() {
            value[key] = json!(field);
        }
    }
    if let Ok(place) = serde_json::from_str::<Value>(&comment.place) {
        value["place"] = place;
    }
    value
}

/// What the read and the hand-off share: the record with its tweak values, pick, and linked item.
fn record_json(store: &ProjectStore, project: &Project, prototype: &Prototype) -> Result<Value, CoreError> {
    let mut value = short_json(project, prototype);
    value["created_by"] = json!(prototype.created_by);
    if !prototype.description.is_empty() {
        value["description"] = json!(prototype.description);
    }
    if prototype.variants.len() > 1 {
        value["variants"] = json!(prototype.variants);
    }
    if !prototype.variant.is_empty() {
        value["picked_variant"] = json!(prototype.variant);
    }
    if let Some(approved) = prototype.approved_version {
        value["approved_version"] = json!(approved);
    }
    if prototype.tweaks.as_object().is_some_and(|values| !values.is_empty()) {
        value["tweaks"] = prototype.tweaks.clone();
    }
    if let Some(task) = &prototype.task_id {
        let task = db::task(&store.connection(), task)?;
        value["task"] = json!({ "id": format!("{}-{}", project.key, task.number), "title": task.title });
    }
    Ok(value)
}

fn get(store: &ProjectStore, args: &Map<String, Value>) -> Result<Value, CoreError> {
    let (project, prototype) = find(store, &required(args, "id")?)?;
    let (_, version) = store.prototype_version(&prototype.id, number(args, "version")?, text(args, "variant"))?;
    let mut value = record_json(store, &project, &prototype)?;
    if version.number != prototype.version || version.variant != "A" {
        value["shown"] = json!(format!("{}{}", version.number, version.variant));
    }
    if !version.note.is_empty() {
        value["note"] = json!(version.note);
    }
    value["files"] = version.files.iter().map(|file| json!({ "path": file.path, "size": file.size })).collect();
    let all = text(args, "comments").is_some_and(|which| which.trim().eq_ignore_ascii_case("all"));
    let comments: Vec<Value> = store
        .prototype_comments(prototype.id.clone())?
        .iter()
        .filter(|comment| all || comment.state == "open")
        .map(comment_json)
        .collect();
    if !comments.is_empty() {
        value["comments"] = json!(comments);
    } else if let Some(fields) = value.as_object_mut() {
        fields.remove("comments");
    }
    if prototype.errors["messages"].as_array().is_some_and(|messages| !messages.is_empty()) {
        value["errors"] = prototype.errors.clone();
    }
    let asked = strings(args, "files");
    if !asked.is_empty() {
        let mut texts = Map::new();
        for path in asked {
            let bytes = store.prototype_file(
                prototype.id.clone(),
                Some(version.number),
                Some(version.variant.clone()),
                path.clone(),
            )?;
            let text = String::from_utf8(bytes).map_err(|_| {
                CoreError::invalid(format!("'{path}' is not text. run_folder gives the folder it is in."))
            })?;
            texts.insert(path, json!(text));
        }
        value["texts"] = Value::Object(texts);
    }
    if flag(args, "versions") {
        let mut kept: Vec<Value> = Vec::new();
        for version in store.prototype_versions(prototype.id.clone())? {
            match kept.last_mut().filter(|last| last["version"] == version.number) {
                Some(last) => {
                    last["variants"] = json!(format!("{}{}", last["variants"].as_str().unwrap_or("A"), version.variant))
                }
                None => kept.push(json!({
                    "version": version.number, "variants": version.variant, "at": version.at, "by": version.actor,
                    "note": version.note, "files": version.files.len(),
                })),
            }
        }
        value["versions"] = json!(kept);
    }
    if flag(args, "run_folder") {
        value["run_folder"] =
            json!(store.prototype_folder(prototype.id.clone(), Some(version.number), Some(version.variant.clone()))?);
    }
    Ok(value)
}

/// The answer to a write: the short record, and for a saved version what it cost.
fn saved_json(project: &Project, prototype: &Prototype, version: Option<(&PrototypeVersion, usize)>) -> Value {
    let mut value = short_json(project, prototype);
    if let Some((version, stored)) = version {
        if version.variant != "A" {
            value["variant"] = json!(version.variant);
        }
        value["files"] = json!(version.files.len());
        value["bytes"] = json!(version.files.iter().map(|file| file.size).sum::<u64>());
        value["stored"] = json!(stored);
    }
    value
}

fn create(store: &ProjectStore, args: &Map<String, Value>) -> Result<Value, CoreError> {
    let project = crate::agent::project_by_key(store, &required(args, "project")?)?;
    let task = text(args, "task").map(|key| task_id(store, &key)).transpose()?.flatten();
    crate::agent::together(store, || {
        let made = store.create_prototype(
            project.id.clone(),
            required(args, "name")?,
            text(args, "description").unwrap_or_default(),
            new_files(args)?,
            text(args, "folder"),
            text(args, "note").unwrap_or_default(),
        )?;
        let made = if task.is_some() { store.set_prototype_task(made.id.clone(), task.clone())? } else { made };
        let first = store.prototype_versions(made.id.clone())?.remove(0);
        Ok(saved_json(&project, &made, Some((&first, first.files.len()))))
    })
}

fn update(store: &ProjectStore, args: &Map<String, Value>) -> Result<Value, CoreError> {
    let (project, prototype) = find(store, &required(args, "id")?)?;
    let id = prototype.id.clone();
    let state = text(args, "state").map(|state| parse_state(&state)).transpose()?;
    if state == Some("approved") {
        return Err(CoreError::invalid(
            "Only the user approves a prototype, in the app. Set it to review when it is ready to be looked at.",
        ));
    }
    let task = text(args, "task").map(|key| task_id(store, &key)).transpose()?;
    let change = VersionChange {
        files: new_files(args)?,
        folder: text(args, "folder").filter(|folder| !folder.trim().is_empty()),
        replace: flag(args, "replace"),
        remove: strings(args, "remove"),
        variant: text(args, "variant"),
        note: text(args, "note").unwrap_or_default(),
    };
    let saves = !change.files.is_empty() || change.folder.is_some() || !change.remove.is_empty();
    if !saves && (change.replace || change.variant.is_some() || !change.note.is_empty()) {
        return Err(CoreError::invalid("replace, variant, and note go with files or folder: they describe a version."));
    }
    let mut replaced = Vec::new();
    let answer = crate::agent::together(store, || {
        let saved = match saves {
            true => {
                let (version, stored, old) = store.save_version(&id, change)?;
                replaced = old;
                Some((version, stored))
            }
            false => None,
        };
        if args.contains_key("name") || args.contains_key("description") {
            store.update_prototype(id.clone(), text(args, "name"), text(args, "description"))?;
        }
        if let Some(state) = state {
            store.set_prototype_state(id.clone(), state.into())?;
        }
        if let Some(task) = task {
            store.set_prototype_task(id.clone(), task)?;
        }
        let after = store.prototype(id.clone())?;
        Ok(saved_json(&project, &after, saved.as_ref().map(|(version, stored)| (version, *stored))))
    })?;
    if saves {
        store.tidy_prototype(&id, &replaced);
    }
    Ok(answer)
}

fn hand_off(store: &ProjectStore, args: &Map<String, Value>) -> Result<Value, CoreError> {
    let (project, prototype) = find(store, &required(args, "id")?)?;
    let Some(approved) = prototype.approved_version.filter(|_| prototype.state == "approved") else {
        return Err(CoreError::invalid(format!(
            "{} is not approved yet (it is {}). The user approves a prototype in the app; then this returns it.",
            key_of(&project, &prototype),
            state_name(&prototype.state).to_lowercase()
        )));
    };
    let variant = if prototype.variant.is_empty() { variant_a() } else { prototype.variant.clone() };
    let (_, version) = store
        .prototype_version(&prototype.id, Some(approved), Some(variant.clone()))
        .or_else(|_| store.prototype_version(&prototype.id, Some(approved), None))?;
    let mut value = record_json(store, &project, &prototype)?;
    value["version"] = json!(approved);
    value["variant"] = json!(version.variant);
    let mut files = Vec::new();
    for file in &version.files {
        let bytes = store.prototype_file(
            prototype.id.clone(),
            Some(version.number),
            Some(version.variant.clone()),
            file.path.clone(),
        )?;
        files.push(match String::from_utf8(bytes) {
            Ok(text) => json!({ "path": file.path, "text": text }),
            Err(_) => json!({ "path": file.path, "size": file.size, "binary": true }),
        });
    }
    value["files"] = json!(files);
    value["comments"] = store.prototype_comments(prototype.id.clone())?.iter().map(comment_json).collect();
    value["run_folder"] =
        json!(store.prototype_folder(prototype.id.clone(), Some(version.number), Some(version.variant.clone()))?);
    Ok(value)
}

/// Runs one of the prototype tools.
pub(crate) fn call(store: &ProjectStore, tool: &str, args: &Map<String, Value>) -> Result<Value, CoreError> {
    let archive = |archived: bool| -> Result<Value, CoreError> {
        let (project, prototype) = find(store, &required(args, "id")?)?;
        let after = store.set_prototype_archived(prototype.id, archived)?;
        Ok(short_json(&project, &after))
    };
    match tool {
        "list_prototypes" => {
            let project = crate::agent::project_by_key(store, &required(args, "project")?)?;
            let found = store.prototypes(project.id.clone(), flag(args, "archived"))?;
            Ok(found.iter().map(|prototype| short_json(&project, prototype)).collect())
        }
        "get_prototype" => get(store, args),
        "create_prototype" => create(store, args),
        "update_prototype" => update(store, args),
        "resolve_prototype_comment" => {
            let (_, prototype) = find(store, &required(args, "id")?)?;
            let number = number(args, "comment")?.ok_or_else(|| CoreError::invalid("'comment' is required."))?;
            let resolved = store.resolve_prototype_comment(prototype.id, number, true, required(args, "reply")?)?;
            Ok(comment_json(&resolved))
        }
        "archive_prototype" => archive(true),
        "restore_prototype" => archive(false),
        "hand_off_prototype" => hand_off(store, args),
        other => Err(CoreError::invalid(format!("Unknown tool '{other}'."))),
    }
}

/// The command's prototype words (`openboard prototypes WEB`, `openboard prototype-save WEB-P3
/// --file app.js`) as a tool and its arguments. `None` for a word that isn't one of them.
pub(crate) fn parse_command(
    command: &str,
    positional: &[String],
    options: &mut Map<String, Value>,
) -> Option<Result<&'static str, CoreError>> {
    let (tool, usage, words): (&'static str, &str, usize) = match command {
        "prototypes" => ("list_prototypes", "prototypes <PROJECT> [--archived]", 1),
        "prototype" => (
            "get_prototype",
            "prototype <ID> [--file PATH]… [--version N] [--variant B] [--comments all] [--versions] [--run-folder]",
            1,
        ),
        "prototype-add" => (
            "create_prototype",
            "prototype-add <PROJECT> <NAME> (--folder DIR | --file FILE…) [--description …] [--note …] [--task ID]",
            2,
        ),
        "prototype-save" => (
            "update_prototype",
            "prototype-save <ID> (--folder DIR | --file FILE…) [--replace] [--remove PATH]… [--variant B] [--note …]",
            1,
        ),
        "prototype-edit" => (
            "update_prototype",
            "prototype-edit <ID> [--name …] [--description …] [--state draft|review] [--task ID | --no-task]",
            1,
        ),
        "prototype-resolve" => ("resolve_prototype_comment", "prototype-resolve <ID> <COMMENT NUMBER> --reply …", 2),
        "prototype-archive" => ("archive_prototype", "prototype-archive <ID>", 1),
        "prototype-restore" => ("restore_prototype", "prototype-restore <ID>", 1),
        "prototype-handoff" => ("hand_off_prototype", "prototype-handoff <ID>", 1),
        _ => return None,
    };
    let usage = || CoreError::invalid(format!("Usage: openboard {usage}"));
    // A name may be several words; everything else takes exactly its words.
    if positional.len() < words || (positional.len() > words && command != "prototype-add") {
        return Some(Err(usage()));
    }
    let disk =
        |path: &str| std::path::absolute(path).map_or(path.to_string(), |full| full.to_string_lossy().into_owned());
    let given: Vec<String> = options.remove("file").map_or(Vec::new(), |files| {
        files.as_array().into_iter().flatten().filter_map(|file| file.as_str().map(str::to_string)).collect()
    });
    match command {
        "prototypes" | "prototype-add" => {
            options.insert("project".into(), json!(positional[0]));
        }
        _ => {
            options.insert("id".into(), json!(positional[0]));
        }
    }
    match command {
        // Here --file names a file of the prototype to print.
        "prototype" if !given.is_empty() => {
            options.insert("files".into(), json!(given));
        }
        "prototype-add" | "prototype-save" => {
            if command == "prototype-add" {
                options.insert("name".into(), json!(positional[1..].join(" ")));
            }
            // Here it names a file on disk. Given from the folder the command runs in
            // (`css/site.css`), that is also its path in the prototype, so one outside that folder
            // (`../x.html`) is refused like any path that leaves; an absolute path is stored under
            // its file name. A folder keeps the paths below it.
            let files: Vec<Value> = given
                .iter()
                .map(|file| {
                    let path = Path::new(file);
                    let name = match path.is_absolute() {
                        true => path.file_name().map_or(file.clone(), |name| name.to_string_lossy().into_owned()),
                        false => file.strip_prefix("./").or(file.strip_prefix(".\\")).unwrap_or(file).to_string(),
                    };
                    json!({ "path": name, "source": disk(file) })
                })
                .collect();
            if !files.is_empty() {
                options.insert("files".into(), json!(files));
            }
            if let Some(Value::String(folder)) = options.get("folder").cloned() {
                options.insert("folder".into(), json!(disk(&folder)));
            }
            if !options.contains_key("files") && !options.contains_key("folder") && !options.contains_key("remove") {
                return Some(Err(usage()));
            }
        }
        "prototype-resolve" => {
            options.insert("comment".into(), json!(positional[1]));
        }
        _ if !given.is_empty() => return Some(Err(usage())),
        _ => {}
    }
    Some(Ok(tool))
}

#[cfg(test)]
mod tests {
    use std::sync::Arc;

    use super::*;
    use crate::attachments::tests::{PNG, scratch};

    /// A store on disk (prototypes need a folder) with the project WEB, written to as `claude`.
    fn store(name: &str) -> (PathBuf, Arc<ProjectStore>, Project) {
        let (folder, path) = scratch(name);
        let store = ProjectStore::open(path).unwrap();
        store.set_actor("claude");
        let project = store.create_project("Website".into()).unwrap();
        let project = store.update_project(Project { key: "WEB".into(), ..project }).unwrap();
        (folder, store, project)
    }

    fn run(store: &Arc<ProjectStore>, tool: &str, args: Value) -> Result<Value, CoreError> {
        crate::agent::call(store, tool, &args)
    }

    const INDEX: &str = "<link rel=stylesheet href=style.css><button id=go>Next</button><script src=app.js></script>";
    const APP: &str = "go.onclick = () => document.body.dataset.screen = 2;";
    const STYLE: &str = "body { margin: 0 }";
    /// The bytes of the three files together.
    const THREE: usize = INDEX.len() + APP.len() + STYLE.len();

    fn three() -> Value {
        json!([{ "path": "index.html", "text": INDEX }, { "path": "app.js", "text": APP }, { "path": "style.css", "text": STYLE }])
    }

    fn checkout(store: &Arc<ProjectStore>) -> Value {
        run(store, "create_prototype", json!({ "project": "WEB", "name": "Checkout, three steps", "files": three() }))
            .unwrap()
    }

    /// The one prototype's folder of stored files, and the names in it.
    fn stored(folder: &Path, store: &ProjectStore, project: &Project) -> (PathBuf, Vec<String>) {
        let id = store.prototypes(project.id.clone(), false).unwrap().remove(0).id;
        let files = folder.join("Prototypes").join(&project.id).join(id).join("files");
        let mut names: Vec<String> = std::fs::read_dir(&files)
            .unwrap()
            .map(|entry| entry.unwrap().file_name().to_string_lossy().into_owned())
            .collect();
        names.sort();
        (files, names)
    }

    fn bytes_in(folder: &Path) -> u64 {
        std::fs::read_dir(folder).unwrap().map(|entry| entry.unwrap().metadata().unwrap().len()).sum()
    }

    fn texts(store: &Arc<ProjectStore>, version: i64, paths: &[&str]) -> Value {
        run(store, "get_prototype", json!({ "id": "WEB-P1", "version": version, "files": paths })).unwrap()["texts"]
            .clone()
    }

    #[test]
    fn a_prototype_is_made_listed_for_its_project_and_read() {
        let (folder, store, project) = store("prototype-made");
        store.create_project("Reading".into()).unwrap();
        let made = checkout(&store);
        assert_eq!(
            made,
            json!({ "id": "WEB-P1", "name": "Checkout, three steps", "state": "draft", "version": 1, "files": 3, "bytes": THREE, "stored": 3 })
        );
        let listed = run(&store, "list_prototypes", json!({ "project": "WEB" })).unwrap();
        assert_eq!(
            listed,
            json!([{ "id": "WEB-P1", "name": "Checkout, three steps", "state": "draft", "version": 1 }])
        );
        assert_eq!(run(&store, "list_prototypes", json!({ "project": "Reading" })).unwrap(), json!([]));

        // A read gives the file list, and text only for the files asked for.
        let read = run(&store, "get_prototype", json!({ "id": "web-p1" })).unwrap();
        assert_eq!(
            read["files"],
            json!([{ "path": "app.js", "size": APP.len() }, { "path": "index.html", "size": INDEX.len() }, { "path": "style.css", "size": STYLE.len() }])
        );
        assert_eq!(read["created_by"], "claude");
        assert!(
            read.get("texts").is_none() && read.get("comments").is_none() && read.get("errors").is_none(),
            "{read}"
        );
        let read = run(&store, "get_prototype", json!({ "id": "WEB-P1", "files": ["style.css"] })).unwrap();
        assert_eq!(read["texts"], json!({ "style.css": "body { margin: 0 }" }));
        let error =
            run(&store, "get_prototype", json!({ "id": "WEB-P1", "files": ["nope.css"] })).unwrap_err().to_string();
        assert!(error.contains("no file 'nope.css'") && error.contains("app.js, index.html, style.css"), "{error}");
        for id in ["WEB-P2", "WEB-1", "NOPE-P1"] {
            assert!(run(&store, "get_prototype", json!({ "id": id })).is_err(), "{id}");
        }

        // Each file once, named by its hash; the change is in the project's History with its actor.
        let (_, names) = stored(&folder, &store, &project);
        assert_eq!(names.len(), 3);
        assert!(names.iter().all(|name| is_hash(name)), "{names:?}");
        let history = run(&store, "get_history", json!({ "id": "WEB" })).unwrap();
        let entry = &history["history"][0];
        assert_eq!(
            (entry["item"].as_str(), entry["field"].as_str(), entry["actor"].as_str()),
            (Some("prototype"), Some("created"), Some("claude")),
            "{history}"
        );
        drop(store);
        std::fs::remove_dir_all(folder).unwrap();
    }

    #[test]
    fn a_file_that_is_not_allowed_is_refused_and_nothing_of_the_call_is_saved() {
        let (folder, store, project) = store("prototype-refused");
        let big = "x".repeat(MAX_FILE as usize + 1);
        let most = "x".repeat(MAX_FILE as usize - 10);
        let index = json!({ "path": "index.html", "text": "<p>ok</p>" });
        let with = |file: Value| json!([index, file]);
        let cases = [
            (with(json!({ "path": "..\\outside.html", "text": "x" })), "no '..'"),
            (with(json!({ "path": "../outside.html", "text": "x" })), "no '..'"),
            (with(json!({ "path": "a/../../b.html", "text": "x" })), "no '..'"),
            (with(json!({ "path": "/etc/passwd.html", "text": "x" })), "no leading '/'"),
            (with(json!({ "path": "C:/windows/x.html", "text": "x" })), "letters, digits"),
            (with(json!({ "path": "tool.exe", "text": "MZ" })), "kinds allowed are html, css, js"),
            (with(json!({ "path": "noextension", "text": "x" })), "kinds allowed"),
            (with(json!({ "path": "con.html", "text": "x" })), "Windows keeps that name"),
            (with(json!({ "path": ".hidden.html", "text": "x" })), "doesn't start or end with a dot"),
            (with(json!({ "path": "data.json", "text": big })), "'data.json' is 1.0 MB"),
            (with(json!({ "path": "logo.png", "text": "not a picture" })), "'logo.png' is not what its name says"),
            (with(json!({ "path": "INDEX.html", "text": "x" })), "given twice"),
            (with(json!({ "path": "app.js", "text": "x", "source": "C:/x.js" })), "and not both"),
            (with(json!({ "path": "app.js", "source": "relative.js" })), "not an absolute path"),
            (with(json!({ "path": "app.js", "nope": 1 })), "'files' is a list of"),
            (json!([{ "path": "app.js", "text": "x" }]), "needs an 'index.html'"),
            (
                json!([index, { "path": "a.js", "text": most }, { "path": "b.js", "text": most }, { "path": "c.js", "text": most },
                       { "path": "d.js", "text": most }, { "path": "e.js", "text": most }, { "path": "f.js", "text": most }]),
                "5 MB at most; the largest is",
            ),
        ];
        for (files, why) in &cases {
            let error = run(&store, "create_prototype", json!({ "project": "WEB", "name": "Bad", "files": files }))
                .unwrap_err()
                .to_string();
            assert!(error.contains(why), "{why}: {error}");
        }
        assert!(run(&store, "create_prototype", json!({ "project": "WEB", "name": " ", "files": three() })).is_err());
        assert_eq!(run(&store, "list_prototypes", json!({ "project": "WEB" })).unwrap(), json!([]));
        assert!(!folder.join("Prototypes").exists(), "nothing is made for a refused prototype");

        // The same for a version: the prototype stays at version 1 with its three files.
        checkout(&store);
        for (files, why) in &cases[..cases.len() - 2] {
            let error =
                run(&store, "update_prototype", json!({ "id": "WEB-P1", "files": files })).unwrap_err().to_string();
            assert!(error.contains(why), "{why}: {error}");
        }
        assert_eq!(run(&store, "get_prototype", json!({ "id": "WEB-P1" })).unwrap()["version"], 1);
        assert_eq!(stored(&folder, &store, &project).1.len(), 3);
        drop(store);
        std::fs::remove_dir_all(folder).unwrap();
    }

    #[test]
    fn a_new_version_stores_only_what_changed_and_the_one_before_reads_as_it_was() {
        let (folder, store, project) = store("prototype-version");
        checkout(&store);
        let before = stored(&folder, &store, &project).1;
        let changed = json!([{ "path": "app.js", "text": "go.onclick = () => document.body.dataset.screen = 3;" }]);
        let saved = run(
            &store,
            "update_prototype",
            json!({ "id": "WEB-P1", "files": changed, "note": "Skips to the last step" }),
        )
        .unwrap();
        assert_eq!(
            (saved["version"].as_i64(), saved["files"].as_i64(), saved["stored"].as_i64()),
            (Some(2), Some(3), Some(1)),
            "{saved}"
        );
        let after = stored(&folder, &store, &project).1;
        assert_eq!(after.len(), before.len() + 1, "one new file on disk: {after:?}");

        // The other files carry over; version 1 still reads as it was.
        assert_eq!(
            texts(&store, 2, &["app.js", "style.css"]),
            json!({ "app.js": "go.onclick = () => document.body.dataset.screen = 3;", "style.css": "body { margin: 0 }" })
        );
        assert_eq!(
            texts(&store, 1, &["app.js"]),
            json!({ "app.js": "go.onclick = () => document.body.dataset.screen = 2;" })
        );
        let read = run(&store, "get_prototype", json!({ "id": "WEB-P1", "versions": true })).unwrap();
        assert_eq!((read["version"].as_i64(), read["note"].as_str()), (Some(2), Some("Skips to the last step")));
        assert_eq!(read["versions"][0]["version"], 2);
        assert_eq!(read["versions"][1]["by"], "claude");

        // The same files again are not a version; a path can be dropped; replace takes the files as all of them.
        let error =
            run(&store, "update_prototype", json!({ "id": "WEB-P1", "files": changed })).unwrap_err().to_string();
        assert!(error.contains("Nothing changed"), "{error}");
        let dropped = run(&store, "update_prototype", json!({ "id": "WEB-P1", "remove": ["style.css"] })).unwrap();
        assert_eq!(
            (dropped["version"].as_i64(), dropped["files"].as_i64(), dropped["stored"].as_i64()),
            (Some(3), Some(2), Some(0))
        );
        assert!(run(&store, "update_prototype", json!({ "id": "WEB-P1", "remove": ["style.css"] })).is_err());
        let only = json!([{ "path": "index.html", "text": "<p>One page</p>" }]);
        let replaced =
            run(&store, "update_prototype", json!({ "id": "WEB-P1", "files": only, "replace": true })).unwrap();
        assert_eq!((replaced["version"].as_i64(), replaced["files"].as_i64()), (Some(4), Some(1)));
        assert!(
            run(&store, "update_prototype", json!({ "id": "WEB-P1", "note": "alone" })).is_err(),
            "a note needs files"
        );
        drop(store);
        std::fs::remove_dir_all(folder).unwrap();
    }

    /// A page of `lines` lines, each different, so a change to one of them is a small change.
    fn page(name: &str, lines: usize, changed: usize) -> String {
        (0..lines)
            .map(|line| {
                let mark =
                    if line == lines / 2 && changed > 0 { format!(" /* edit {changed} */") } else { String::new() };
                format!(
                    ".{name}-rule-{line} {{ padding: {}px; color: #{:06x}; }}{mark}\n",
                    line % 17,
                    line * 7919 % 0xffffff
                )
            })
            .collect()
    }

    #[test]
    fn twenty_versions_cost_less_than_two_and_the_next_one_drops_the_oldest() {
        let (folder, store, project) = store("prototype-twenty");
        let names = ["index.html", "app.js", "style.css", "data.json", "icons.svg"];
        let first: Vec<Value> = names.iter().map(|name| json!({ "path": name, "text": page(name, 60, 0) })).collect();
        run(&store, "create_prototype", json!({ "project": "WEB", "name": "Five files", "files": first })).unwrap();
        let (files, _) = stored(&folder, &store, &project);
        let one_version = bytes_in(&files);

        // Versions 2 to 20 change one file each, a different one each time.
        let mut expected = vec![names.map(|name| page(name, 60, 0))];
        for version in 2..=20usize {
            let mut texts = expected.last().unwrap().clone();
            let index = version % names.len();
            texts[index] = page(names[index], 60, version);
            let changed = json!([{ "path": names[index], "text": texts[index] }]);
            let saved = run(&store, "update_prototype", json!({ "id": "WEB-P1", "files": changed })).unwrap();
            assert_eq!((saved["version"].as_u64(), saved["stored"].as_u64()), (Some(version as u64), Some(1)));
            expected.push(texts);
        }
        let twenty = bytes_in(&files);
        assert!(twenty < one_version * 2, "20 versions take {twenty} bytes, one takes {one_version}");
        let read_all = |expected: &[[String; 5]], from: usize, to: usize| {
            for version in from..=to {
                let read = texts(&store, version as i64, &names);
                for (name, text) in names.iter().zip(&expected[version - 1]) {
                    assert_eq!(read[name].as_str(), Some(text.as_str()), "version {version}, {name}");
                }
            }
        };
        read_all(&expected, 1, 20);

        // A file put back as it was some versions ago is the file already stored, and still reads.
        let mut back = expected.last().unwrap().clone();
        back[2] = expected[11][2].clone();
        assert_ne!(back[2], expected[19][2]);
        expected.push(back.clone());
        let saved = run(
            &store,
            "update_prototype",
            json!({ "id": "WEB-P1", "files": [{ "path": names[2], "text": back[2] }] }),
        )
        .unwrap();
        assert_eq!((saved["version"].as_u64(), saved["stored"].as_u64()), (Some(21), Some(0)));

        // Version 21 dropped version 1, and the files only version 1 used.
        let kept =
            store.prototype_versions(store.prototypes(project.id.clone(), false).unwrap()[0].id.clone()).unwrap();
        assert_eq!((kept.len(), kept[0].number, kept.last().unwrap().number), (20, 21, 2));
        assert!(
            run(&store, "get_prototype", json!({ "id": "WEB-P1", "version": 1 }))
                .unwrap_err()
                .to_string()
                .contains("no version 1")
        );
        read_all(&expected, 2, 21);
        let used: HashSet<String> =
            kept.iter().flat_map(|version| &version.files).map(|file| file.hash.clone()).collect();
        let (_, on_disk) = stored(&folder, &store, &project);
        assert_eq!(on_disk.len(), used.len(), "no file is kept that no version uses: {on_disk:?}");
        assert!(bytes_in(&files) < one_version * 2);
        // What version 1 changed away from is gone, and nothing was left half written.
        assert!(on_disk.iter().all(|name| is_hash(name.strip_suffix(".delta").unwrap_or(name))), "{on_disk:?}");
        drop(store);
        std::fs::remove_dir_all(folder).unwrap();
    }

    #[test]
    fn a_difference_is_kept_only_from_a_newer_file_and_damage_is_noticed() {
        let old = b"one\ntwo\nthree\nfour\n".repeat(20);
        let mut new = old.clone();
        new.splice(100..103, *b"THREE and more");
        let (old_hash, new_hash) = (hex(&attachments::sha256(&old)), hex(&attachments::sha256(&new)));
        let (folder, _) = scratch("prototype-pack");
        store_content(&folder, &old_hash, &old).unwrap();
        store_content(&folder, &new_hash, &new).unwrap();
        compact(&folder, &[(old_hash.clone(), new_hash.clone())]);
        assert!(!folder.join(&old_hash).exists() && folder.join(format!("{old_hash}.delta")).exists());
        assert!(std::fs::metadata(folder.join(format!("{old_hash}.delta"))).unwrap().len() < 120);
        assert_eq!(content(&folder, &old_hash, DEPTH).unwrap(), old);
        assert_eq!(content(&folder, &new_hash, DEPTH).unwrap(), new);
        // Stored once: the same content again makes no file.
        assert!(!store_content(&folder, &old_hash, &old).unwrap());
        // Files that share nothing stay whole.
        let other = vec![7u8; 400];
        let other_hash = hex(&attachments::sha256(&other));
        store_content(&folder, &other_hash, &other).unwrap();
        compact(&folder, &[(other_hash.clone(), new_hash.clone())]);
        assert!(folder.join(&other_hash).exists());
        // A difference whose newer file changed under it, or is gone, is an error, never wrong content.
        remove_file(&folder.join(&new_hash)).unwrap();
        std::fs::write(folder.join(&new_hash), b"something else").unwrap();
        assert!(content(&folder, &old_hash, DEPTH).unwrap_err().to_string().contains("damaged"));
        remove_file(&folder.join(&new_hash)).unwrap();
        assert!(content(&folder, &old_hash, DEPTH).is_err());
        assert!(content(&folder, "../escape", DEPTH).is_err());
        // Empty and equal files pack to nothing but the header.
        assert_eq!(pack(b"", b"", &new_hash).len(), pack(b"same", b"same", &new_hash).len());
        remove_tree(&folder);
        assert!(!folder.exists());
    }

    #[test]
    fn variants_sit_beside_a_version_and_the_next_version_goes_on_from_the_pick() {
        let (folder, store, project) = store("prototype-variants");
        checkout(&store);
        let id = store.prototypes(project.id.clone(), false).unwrap()[0].id.clone();
        let wide = json!([{ "path": "style.css", "text": "body { margin: 40px }" }]);
        let saved = run(&store, "update_prototype", json!({ "id": "WEB-P1", "files": wide, "variant": "b" })).unwrap();
        assert_eq!(
            (saved["version"].as_i64(), saved["variant"].as_str(), saved["files"].as_i64(), saved["stored"].as_i64()),
            (Some(1), Some("B"), Some(3), Some(1)),
            "{saved}"
        );
        let error = run(&store, "update_prototype", json!({ "id": "WEB-P1", "files": wide, "variant": "B" }))
            .unwrap_err()
            .to_string();
        assert!(error.contains("already has variant B"), "{error}");
        assert!(run(&store, "update_prototype", json!({ "id": "WEB-P1", "files": wide, "variant": "D" })).is_err());
        let read = run(&store, "get_prototype", json!({ "id": "WEB-P1" })).unwrap();
        assert_eq!(read["variants"], json!(["A", "B"]));
        assert!(read.get("picked_variant").is_none());
        assert_eq!(texts(&store, 1, &["style.css"])["style.css"], "body { margin: 0 }");

        // The user picks B; a read then shows B, and the next version carries B's files on.
        assert!(store.pick_prototype_variant(id.clone(), "C".into()).is_err());
        store.pick_prototype_variant(id.clone(), "B".into()).unwrap();
        let read = run(&store, "get_prototype", json!({ "id": "WEB-P1", "files": ["style.css"] })).unwrap();
        assert_eq!((read["picked_variant"].as_str(), read["shown"].as_str()), (Some("B"), Some("1B")));
        assert_eq!(read["texts"]["style.css"], "body { margin: 40px }");
        run(&store, "update_prototype", json!({ "id": "WEB-P1", "files": [{ "path": "app.js", "text": "// next" }] }))
            .unwrap();
        let read = run(&store, "get_prototype", json!({ "id": "WEB-P1", "files": ["style.css"] })).unwrap();
        assert_eq!(read["texts"]["style.css"], "body { margin: 40px }");
        assert!(read.get("picked_variant").is_none() && read.get("variants").is_none(), "{read}");
        drop(store);
        std::fs::remove_dir_all(folder).unwrap();
    }

    #[test]
    fn only_the_app_approves_and_the_hand_off_is_the_approved_version() {
        let (folder, store, project) = store("prototype-state");
        let task = run(&store, "create_task", json!({ "project": "WEB", "title": "Build the checkout" })).unwrap();
        run(
            &store,
            "create_prototype",
            json!({ "project": "WEB", "name": "Checkout", "files": three(), "task": task["id"] }),
        )
        .unwrap();
        let id = store.prototypes(project.id.clone(), false).unwrap()[0].id.clone();
        let review = run(
            &store,
            "update_prototype",
            json!({ "id": "WEB-P1", "state": "In review", "description": "Three steps" }),
        )
        .unwrap();
        assert_eq!(review["state"], "review");
        let error =
            run(&store, "update_prototype", json!({ "id": "WEB-P1", "state": "approved" })).unwrap_err().to_string();
        assert!(error.contains("Only the user approves"), "{error}");
        assert!(run(&store, "update_prototype", json!({ "id": "WEB-P1", "state": "done" })).is_err());
        let error = run(&store, "hand_off_prototype", json!({ "id": "WEB-P1" })).unwrap_err().to_string();
        assert!(error.contains("not approved yet (it is in review)"), "{error}");

        // The app sets it (as the user: no actor), with a comment and tweak values on the way.
        store.set_actor("");
        store
            .add_prototype_comment(
                id.clone(),
                "Make it green".into(),
                "#go".into(),
                "Next".into(),
                String::new(),
                0,
                String::new(),
            )
            .unwrap();
        store.set_prototype_tweaks(id.clone(), json!({ "Spacing": 12, "Dense": true })).unwrap();
        let approved = store.set_prototype_state(id.clone(), "approved".into()).unwrap();
        assert_eq!((approved.state.as_str(), approved.approved_version), ("approved", Some(1)));
        store.set_actor("claude");
        let brief = run(&store, "hand_off_prototype", json!({ "id": "WEB-P1" })).unwrap();
        assert_eq!(
            (brief["version"].as_i64(), brief["variant"].as_str(), brief["state"].as_str()),
            (Some(1), Some("A"), Some("approved"))
        );
        assert_eq!(brief["files"].as_array().unwrap().len(), 3);
        assert_eq!(brief["files"][2], json!({ "path": "style.css", "text": "body { margin: 0 }" }));
        assert_eq!(brief["tweaks"], json!({ "Spacing": 12, "Dense": true }));
        assert_eq!(brief["task"], json!({ "id": "WEB-1", "title": "Build the checkout" }));
        assert_eq!(brief["comments"][0]["text"], "Make it green");
        assert_eq!(brief["description"], "Three steps");
        assert!(Path::new(brief["run_folder"].as_str().unwrap()).join("index.html").is_file());

        // A version after the approval is to be looked at again.
        run(&store, "update_prototype", json!({ "id": "WEB-P1", "files": [{ "path": "app.js", "text": "// more" }] }))
            .unwrap();
        let after = store.prototype(id.clone()).unwrap();
        assert_eq!((after.state.as_str(), after.approved_version), ("review", None));
        assert!(run(&store, "hand_off_prototype", json!({ "id": "WEB-P1" })).is_err());
        // The link goes with its work item, and names one of the same project only.
        let unlinked = run(&store, "update_prototype", json!({ "id": "WEB-P1", "task": "" })).unwrap();
        assert!(unlinked.get("task").is_none());
        assert_eq!(store.prototype(id.clone()).unwrap().task_id, None);
        let other = store.create_project("Other".into()).unwrap();
        let lane = store.lanes(other.id).unwrap().remove(1);
        let elsewhere = store.create_task(lane.id, "Elsewhere".into(), false).unwrap();
        assert!(
            store
                .set_prototype_task(id.clone(), Some(elsewhere.id))
                .unwrap_err()
                .to_string()
                .contains("its own project")
        );
        let fields: Vec<String> = run(&store, "get_history", json!({ "id": "WEB" })).unwrap()["history"]
            .as_array()
            .unwrap()
            .iter()
            .filter(|entry| entry["item"] == "prototype")
            .map(|entry| format!("{} by {}", entry["field"].as_str().unwrap(), entry["actor"].as_str().unwrap()))
            .collect();
        for field in [
            "created by claude",
            "state by claude",
            "state by ",
            "comment by ",
            "tweaks by ",
            "version by claude",
            "work item by claude",
            "description by claude",
        ] {
            assert!(fields.iter().any(|entry| entry == field), "{field}: {fields:?}");
        }
        drop(store);
        std::fs::remove_dir_all(folder).unwrap();
    }

    #[test]
    fn comments_errors_and_tweaks_reach_agents() {
        let (folder, store, project) = store("prototype-loop");
        checkout(&store);
        let id = store.prototypes(project.id.clone(), false).unwrap()[0].id.clone();
        let place = r#"{"x":12,"y":40,"width":80,"height":32}"#;
        store.set_actor("");
        store
            .add_prototype_comment(
                id.clone(),
                "This should say Continue".into(),
                "#go".into(),
                "Next".into(),
                place.into(),
                1,
                "A".into(),
            )
            .unwrap();
        let general = store
            .add_prototype_comment(
                id.clone(),
                "Feels cramped".into(),
                String::new(),
                String::new(),
                "not json".into(),
                0,
                String::new(),
            )
            .unwrap();
        assert_eq!((general.number, general.version, general.place.as_str()), (2, 1, ""));
        assert!(
            store
                .add_prototype_comment(
                    id.clone(),
                    " ".into(),
                    String::new(),
                    String::new(),
                    String::new(),
                    0,
                    String::new()
                )
                .is_err()
        );

        store.set_actor("claude");
        let listed = run(&store, "list_prototypes", json!({ "project": "WEB" })).unwrap();
        assert_eq!(listed[0]["comments"], 2);
        let read = run(&store, "get_prototype", json!({ "id": "WEB-P1" })).unwrap();
        assert_eq!(
            read["comments"][0],
            json!({ "comment": 1, "text": "This should say Continue", "version": 1, "selector": "#go", "element_text": "Next", "place": { "x": 12, "y": 40, "width": 80, "height": 32 } })
        );
        assert_eq!(read["comments"][1], json!({ "comment": 2, "text": "Feels cramped", "version": 1 }));

        let resolved = run(
            &store,
            "resolve_prototype_comment",
            json!({ "id": "WEB-P1", "comment": 1, "reply": "Renamed in version 2" }),
        )
        .unwrap();
        assert_eq!(
            (resolved["state"].as_str(), resolved["reply"].as_str()),
            (Some("resolved"), Some("Renamed in version 2"))
        );
        assert!(
            run(&store, "resolve_prototype_comment", json!({ "id": "WEB-P1", "comment": 9, "reply": "x" })).is_err()
        );
        let read = run(&store, "get_prototype", json!({ "id": "WEB-P1" })).unwrap();
        assert_eq!(read["comments"].as_array().unwrap().len(), 1);
        let all = run(&store, "get_prototype", json!({ "id": "WEB-P1", "comments": "all" })).unwrap();
        assert_eq!(all["comments"][0]["reply"], "Renamed in version 2");
        assert_eq!(store.prototype_comments(id.clone()).unwrap()[0].resolved_by, "claude");
        // The app can open it again.
        assert_eq!(store.resolve_prototype_comment(id.clone(), 1, false, String::new()).unwrap().state, "open");

        // The errors of the last run, as the app saw them.
        let before = store.prototype(id.clone()).unwrap().updated_at;
        store
            .set_prototype_errors(
                id.clone(),
                1,
                "A".into(),
                vec!["ReferenceError: nope is not defined (app.js:3)".into()],
            )
            .unwrap();
        let read = run(&store, "get_prototype", json!({ "id": "WEB-P1" })).unwrap();
        assert_eq!(read["errors"]["messages"], json!(["ReferenceError: nope is not defined (app.js:3)"]));
        assert_eq!(read["errors"]["version"], 1);
        assert_eq!(run(&store, "list_prototypes", json!({ "project": "WEB" })).unwrap()[0]["errors"], 1);
        assert_eq!(store.prototype(id.clone()).unwrap().updated_at, before, "a run is not an edit");
        store.set_prototype_errors(id.clone(), 1, "A".into(), Vec::new()).unwrap();
        assert!(run(&store, "get_prototype", json!({ "id": "WEB-P1" })).unwrap().get("errors").is_none());
        assert!(store.set_prototype_errors("nope".into(), 1, "A".into(), Vec::new()).is_err());

        // Tweaks: the knobs are checked when the file is saved, the values when they are set.
        let knobs = r##"[{"name":"Spacing","kind":"number","var":"--space","min":4,"max":32,"step":2,"unit":"px","value":12},
            {"name":"Accent","kind":"color","var":"--accent","value":"#2563eb"},
            {"name":"Dense","kind":"switch","var":"--dense"},
            {"name":"Corner","kind":"choice","var":"--radius","options":["0px","6px"]}]"##;
        run(&store, "update_prototype", json!({ "id": "WEB-P1", "files": [{ "path": "tweaks.json", "text": knobs }] }))
            .unwrap();
        for (bad, why) in [
            ("{}", "must be a list of knobs"),
            (r#"[{"name":"A","kind":"number","var":"--a","min":5,"max":1}]"#, "min below max"),
            (r#"[{"name":"A","kind":"dial","var":"--a"}]"#, "Kinds: number, color, switch, choice"),
            (r#"[{"name":"A","kind":"color","var":"accent"}]"#, "like --space"),
            (r#"[{"name":"A","kind":"choice","var":"--a","options":[]}]"#, "1 to 12 words"),
            (r#"[{"name":"A","kind":"color","var":"--a"},{"name":"a","kind":"color","var":"--b"}]"#, "its own name"),
        ] {
            let files = json!([{ "path": "tweaks.json", "text": bad }]);
            let error =
                run(&store, "update_prototype", json!({ "id": "WEB-P1", "files": files })).unwrap_err().to_string();
            assert!(error.contains(why), "{why}: {error}");
        }
        store.set_prototype_tweaks(id.clone(), json!({ "Spacing": 12, "Accent": "#2563eb", "Dense": true })).unwrap();
        let read = run(&store, "get_prototype", json!({ "id": "WEB-P1" })).unwrap();
        assert_eq!(read["tweaks"], json!({ "Spacing": 12, "Accent": "#2563eb", "Dense": true }));
        assert!(store.set_prototype_tweaks(id.clone(), json!({ "Spacing": [1] })).is_err());
        assert!(store.set_prototype_tweaks(id.clone(), json!("12")).is_err());
        assert_eq!(
            tweaks_in_words(&json!({ "Spacing": 12, "Dense": true, "Accent": "#fff" })),
            "Accent #fff, Dense on, Spacing 12"
        );
        drop(store);
        std::fs::remove_dir_all(folder).unwrap();
    }

    #[test]
    fn an_archived_prototype_leaves_the_list_and_a_deleted_project_takes_its_files() {
        let (folder, store, project) = store("prototype-archive");
        checkout(&store);
        let archived = run(&store, "archive_prototype", json!({ "id": "WEB-P1" })).unwrap();
        assert_eq!(archived["archived"], true);
        assert_eq!(run(&store, "list_prototypes", json!({ "project": "WEB" })).unwrap(), json!([]));
        assert_eq!(
            run(&store, "list_prototypes", json!({ "project": "WEB", "archived": true })).unwrap()[0]["id"],
            "WEB-P1"
        );
        // Its number isn't given away while it is archived.
        assert_eq!(checkout(&store)["id"], "WEB-P2");
        run(&store, "restore_prototype", json!({ "id": "WEB-P1" })).unwrap();
        assert_eq!(run(&store, "list_prototypes", json!({ "project": "WEB" })).unwrap().as_array().unwrap().len(), 2);
        assert!(store.prototypes_size(project.id.clone()) >= THREE as u64 * 2);

        let folder_of_project = folder.join("Prototypes").join(&project.id);
        assert!(folder_of_project.is_dir());
        store.delete_project(project.id.clone()).unwrap();
        assert!(!folder_of_project.exists(), "the project's prototypes went with it");
        let rows: i64 =
            store.connection().query_row("SELECT count(*) FROM prototype_version", [], |row| row.get(0)).unwrap();
        assert_eq!(rows, 0);
        drop(store);
        std::fs::remove_dir_all(folder).unwrap();
    }

    /// Makes `link` a link to the folder `target`: a junction on Windows, a symbolic link elsewhere.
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

    fn unlink_folder(link: &Path) {
        #[cfg(windows)]
        std::fs::remove_dir(link).unwrap();
        #[cfg(not(windows))]
        std::fs::remove_file(link).unwrap();
    }

    #[test]
    fn files_come_from_disk_but_never_through_a_link() {
        let (folder, store, _) = store("prototype-disk");
        let source = folder.join("checkout");
        std::fs::create_dir_all(source.join("css")).unwrap();
        std::fs::create_dir_all(source.join("img")).unwrap();
        std::fs::write(source.join("index.html"), "<link rel=stylesheet href=css/site.css><img src=img/logo.png>")
            .unwrap();
        std::fs::write(source.join("css").join("site.css"), "img { width: 40px }").unwrap();
        std::fs::write(source.join("img").join("logo.png"), PNG).unwrap();
        let from = |path: &Path| path.to_string_lossy().into_owned();
        let made = run(
            &store,
            "create_prototype",
            json!({ "project": "WEB", "name": "From a folder", "folder": from(&source) }),
        )
        .unwrap();
        assert_eq!((made["files"].as_i64(), made["bytes"].as_u64()), (Some(3), Some((61 + 19 + PNG.len()) as u64)));
        let read = run(&store, "get_prototype", json!({ "id": "WEB-P1", "files": ["css/site.css"] })).unwrap();
        assert_eq!(read["files"][0]["path"], "css/site.css");
        assert_eq!(read["texts"]["css/site.css"], "img { width: 40px }");
        let error =
            run(&store, "get_prototype", json!({ "id": "WEB-P1", "files": ["img/logo.png"] })).unwrap_err().to_string();
        assert!(error.contains("is not text"), "{error}");

        // A folder is the whole version; one file comes by its path.
        std::fs::write(source.join("css").join("site.css"), "img { width: 80px }").unwrap();
        std::fs::remove_file(source.join("img").join("logo.png")).unwrap();
        std::fs::remove_dir(source.join("img")).unwrap();
        let saved = run(&store, "update_prototype", json!({ "id": "WEB-P1", "folder": from(&source) })).unwrap();
        assert_eq!(
            (saved["version"].as_i64(), saved["files"].as_i64(), saved["stored"].as_i64()),
            (Some(2), Some(2), Some(1))
        );
        let picture = folder.join("mark.png");
        std::fs::write(&picture, PNG).unwrap();
        let files = json!([{ "path": "img/mark.png", "source": from(&picture) }]);
        assert_eq!(run(&store, "update_prototype", json!({ "id": "WEB-P1", "files": files })).unwrap()["files"], 3);

        // A file of another kind in the folder, a missing folder, a file given as a folder.
        std::fs::write(source.join("README.md"), "notes").unwrap();
        let error = run(&store, "update_prototype", json!({ "id": "WEB-P1", "folder": from(&source) }))
            .unwrap_err()
            .to_string();
        assert!(error.contains("'README.md'") && error.contains("kinds allowed"), "{error}");
        std::fs::remove_file(source.join("README.md")).unwrap();
        for bad in [from(&folder.join("missing")), from(&picture), "relative".to_string()] {
            assert!(run(&store, "update_prototype", json!({ "id": "WEB-P1", "folder": bad })).is_err());
        }

        // Through a linked folder: the files are there, only the way to them is wrong.
        let link = folder.join("link");
        link_folder(&source, &link);
        assert!(link.join("index.html").is_file());
        let error =
            run(&store, "update_prototype", json!({ "id": "WEB-P1", "folder": from(&link) })).unwrap_err().to_string();
        assert!(error.contains("a link to one doesn't count"), "{error}");
        let files = json!([{ "path": "site.css", "source": from(&link.join("css").join("site.css")) }]);
        let error = run(&store, "update_prototype", json!({ "id": "WEB-P1", "files": files })).unwrap_err().to_string();
        assert!(error.contains("which is a link to another folder"), "{error}");
        unlink_folder(&link);
        let inside = source.join("more");
        link_folder(&folder.join("Prototypes"), &inside);
        let error = run(&store, "update_prototype", json!({ "id": "WEB-P1", "folder": from(&source) }))
            .unwrap_err()
            .to_string();
        assert!(error.contains("'more' in the folder is a link"), "{error}");
        unlink_folder(&inside);
        assert_eq!(run(&store, "get_prototype", json!({ "id": "WEB-P1" })).unwrap()["version"], 3);
        drop(store);
        std::fs::remove_dir_all(folder).unwrap();
    }

    #[test]
    fn a_linked_prototypes_folder_is_refused() {
        let (folder, store, _) = store("prototype-link");
        let elsewhere = folder.join("elsewhere");
        std::fs::create_dir_all(&elsewhere).unwrap();
        link_folder(&elsewhere, &folder.join("Prototypes"));
        let error = run(&store, "create_prototype", json!({ "project": "WEB", "name": "Linked", "files": three() }))
            .unwrap_err()
            .to_string();
        assert!(error.contains("cannot be a link"), "{error}");
        assert_eq!(std::fs::read_dir(&elsewhere).unwrap().count(), 0, "nothing was written through the link");
        assert_eq!(run(&store, "list_prototypes", json!({ "project": "WEB" })).unwrap(), json!([]));
        unlink_folder(&folder.join("Prototypes"));
        drop(store);
        std::fs::remove_dir_all(folder).unwrap();
    }

    #[test]
    fn a_version_becomes_a_folder_a_browser_can_open() {
        let (folder, store, project) = store("prototype-run");
        let files = json!([
            { "path": "index.html", "text": "<script src=js/app.js></script>" },
            { "path": "js/app.js", "text": "let screen = 1; // the first screen of several\n".repeat(8) },
        ]);
        run(&store, "create_prototype", json!({ "project": "WEB", "name": "Runs", "files": files })).unwrap();
        let read = run(&store, "get_prototype", json!({ "id": "WEB-P1", "run_folder": true })).unwrap();
        let first = PathBuf::from(read["run_folder"].as_str().unwrap());
        assert!(first.ends_with(Path::new("run").join("1A")), "{}", first.display());
        assert_eq!(std::fs::read_to_string(first.join("index.html")).unwrap(), "<script src=js/app.js></script>");
        assert!(std::fs::read_to_string(first.join("js").join("app.js")).unwrap().starts_with("let screen = 1;"));
        // Asked for again, it is the same folder, not made again.
        let made = std::fs::metadata(&first).unwrap().modified().unwrap();
        let again = run(&store, "get_prototype", json!({ "id": "WEB-P1", "run_folder": true })).unwrap();
        assert_eq!(again["run_folder"], read["run_folder"]);
        assert_eq!(std::fs::metadata(&first).unwrap().modified().unwrap(), made);

        // The next version's folder takes its place, and the older version still runs from its
        // stored files, one of which is now kept as a difference.
        let changed = json!([{ "path": "js/app.js", "text": "let screen = 1; // the first screen of several\n".repeat(8) + "screen = 2;" }]);
        run(&store, "update_prototype", json!({ "id": "WEB-P1", "files": changed })).unwrap();
        let (_, names) = stored(&folder, &store, &project);
        assert!(names.iter().any(|name| name.ends_with(".delta")), "{names:?}");
        let second = run(&store, "get_prototype", json!({ "id": "WEB-P1", "run_folder": true })).unwrap();
        let second = PathBuf::from(second["run_folder"].as_str().unwrap());
        assert!(second.ends_with(Path::new("run").join("2A")) && !first.exists());
        assert!(std::fs::read_to_string(second.join("js").join("app.js")).unwrap().ends_with("screen = 2;"));
        let old = run(&store, "get_prototype", json!({ "id": "WEB-P1", "version": 1, "run_folder": true })).unwrap();
        let old = PathBuf::from(old["run_folder"].as_str().unwrap());
        assert!(std::fs::read_to_string(old.join("js").join("app.js")).unwrap().ends_with("several\n"));
        assert!(!second.exists(), "one run folder at a time");
        // Deleting the run folder (it is only a cache) leaves the stored files whole.
        remove_tree(&old);
        assert_eq!(texts(&store, 2, &["index.html"])["index.html"], "<script src=js/app.js></script>");

        // A file list that names a path outside its folder (a damaged store) is never followed.
        let id = store.prototypes(project.id.clone(), false).unwrap()[0].id.clone();
        store
            .connection()
            .execute(
                "UPDATE prototype_version SET files = replace(files, 'js/app.js', '../../../escaped.js') WHERE number = 2",
                [],
            )
            .unwrap();
        assert!(store.prototype_folder(id, Some(2), None).is_err());
        assert!(!folder.join("Prototypes").join("escaped.js").exists() && !folder.join("escaped.js").exists());
        drop(store);
        std::fs::remove_dir_all(folder).unwrap();
    }

    #[test]
    fn records_and_comments_travel_in_the_export_file_and_the_files_stay() {
        let (folder, store, project) = store("prototype-export");
        checkout(&store);
        let id = store.prototypes(project.id.clone(), false).unwrap()[0].id.clone();
        store
            .add_prototype_comment(
                id.clone(),
                "Make it green".into(),
                "#go".into(),
                "Next".into(),
                String::new(),
                0,
                String::new(),
            )
            .unwrap();
        store.set_prototype_errors(id.clone(), 1, "A".into(), vec!["boom".into()]).unwrap();
        run(&store, "update_prototype", json!({ "id": "WEB-P1", "state": "review" })).unwrap();
        let exported = store.export_json().unwrap();
        let file: Value = serde_json::from_str(&exported).unwrap();
        assert_eq!(file["version"], 18);
        assert_eq!(file["prototypes"][0]["name"], "Checkout, three steps");
        assert_eq!(file["prototypes"][0]["versions"][0]["files"].as_array().unwrap().len(), 3);
        assert!(file["prototypes"][0]["errors"].is_null(), "a run's errors stay here");
        assert!(!exported.contains("document.body.dataset"), "the files are not in the export file");

        // On another device the record and the comment come back; the files say where they are.
        let (other_folder, other_path) = scratch("prototype-import");
        let other = ProjectStore::open(other_path).unwrap();
        other.import_json(exported.clone(), crate::ImportMode::Merge).unwrap();
        let read = run(&other, "get_prototype", json!({ "id": "WEB-P1" })).unwrap();
        assert_eq!(
            (read["state"].as_str(), read["version"].as_i64(), read["comments"][0]["text"].as_str()),
            (Some("review"), Some(1), Some("Make it green"))
        );
        assert_eq!(read["files"].as_array().unwrap().len(), 3);
        let error =
            run(&other, "get_prototype", json!({ "id": "WEB-P1", "files": ["app.js"] })).unwrap_err().to_string();
        assert!(error.contains("not on this device"), "{error}");
        // Imported again, it is the same prototype, not a second one.
        other.import_json(exported.clone(), crate::ImportMode::Merge).unwrap();
        assert_eq!(run(&other, "list_prototypes", json!({ "project": "WEB" })).unwrap().as_array().unwrap().len(), 1);

        // A file from before prototypes still imports, and a replace with it leaves none, on disk too.
        let mut older = file.clone();
        older.as_object_mut().unwrap().remove("prototypes");
        older["version"] = json!(16);
        store.import_json(older.to_string(), crate::ImportMode::Merge).unwrap();
        assert_eq!(run(&store, "list_prototypes", json!({ "project": "WEB" })).unwrap().as_array().unwrap().len(), 1);
        assert_eq!(texts(&store, 1, &["style.css"])["style.css"], "body { margin: 0 }");
        store.import_json(older.to_string(), crate::ImportMode::Replace).unwrap();
        assert_eq!(run(&store, "list_prototypes", json!({ "project": "WEB" })).unwrap(), json!([]));
        assert!(!folder.join("Prototypes").join(&project.id).exists(), "the files of a prototype that is gone go too");

        // What a file can't be trusted with is set right or left out.
        let mut odd = file.clone();
        odd["prototypes"][0]["state"] = json!("shipped");
        odd["prototypes"][0]["versions"][0]["files"][0]["path"] = json!("../../outside.js");
        odd["prototypes"][0]["task_id"] = json!("no-such-task");
        store.import_json(odd.to_string(), crate::ImportMode::Merge).unwrap();
        let back = store.prototype(id.clone()).unwrap();
        assert_eq!((back.state.as_str(), back.version, back.task_id), ("draft", 0, None));
        drop((store, other));
        std::fs::remove_dir_all(folder).unwrap();
        std::fs::remove_dir_all(other_folder).unwrap();
    }

    #[test]
    fn an_undone_batch_leaves_no_prototype_behind() {
        let (folder, store, project) = store("prototype-batch");
        let calls = [
            json!({ "tool": "create_prototype", "args": { "project": "WEB", "name": "In a batch", "files": three() } }),
            json!({ "tool": "update_prototype", "args": { "id": "$1.id", "state": "approved" } }),
        ];
        let error = crate::agent::run_batch(&store, &calls).unwrap_err().to_string();
        assert!(error.contains("Call 2") && error.contains("Nothing was saved"), "{error}");
        assert_eq!(run(&store, "list_prototypes", json!({ "project": "WEB" })).unwrap(), json!([]));
        assert!(!folder.join("Prototypes").join(&project.id).exists(), "its folder went with it");
        // The same batch without the refused call saves the prototype and its files.
        let saved = crate::agent::run_batch(&store, &calls[..1]).unwrap();
        assert_eq!(saved[0]["id"], "WEB-P1");
        assert_eq!(texts(&store, 1, &["style.css"])["style.css"], "body { margin: 0 }");
        drop(store);
        std::fs::remove_dir_all(folder).unwrap();
    }

    #[test]
    fn mcp_lists_a_hundred_prototypes_in_under_20_kb() {
        let (folder, store, _) = store("prototype-hundred");
        let files = json!([{ "path": "index.html", "text": "<p>Small</p>" }]);
        for number in 1..=100 {
            let name = format!("Checkout step {number}, with a name of usual length");
            run(&store, "create_prototype", json!({ "project": "WEB", "name": name, "files": files })).unwrap();
        }
        let call = |name: &str, arguments: Value| {
            let message = json!({ "jsonrpc": "2.0", "id": 1, "method": "tools/call", "params": { "name": name, "arguments": arguments } });
            crate::agent::handle_mcp(&store, &message).unwrap()["result"].clone()
        };
        let listed = call("list_prototypes", json!({ "project": "WEB" }));
        let text = listed["content"][0]["text"].as_str().unwrap();
        assert_eq!(serde_json::from_str::<Value>(text).unwrap().as_array().unwrap().len(), 100);
        assert!(text.len() < 20_000, "{} bytes", text.len());
        // The same tools as the command: a read, a version, and what a missing argument answers.
        let saved =
            call("update_prototype", json!({ "id": "WEB-P7", "files": [{ "path": "app.js", "text": "// more" }] }));
        assert!(saved["content"][0]["text"].as_str().unwrap().contains("\"version\":2"), "{saved}");
        let read = call("get_prototype", json!({ "id": "WEB-P7", "files": ["app.js"] }));
        assert!(read["content"][0]["text"].as_str().unwrap().contains("// more"), "{read}");
        let missing = call("create_prototype", json!({ "project": "WEB" }));
        assert_eq!(
            (missing["isError"].as_bool(), missing["content"][0]["text"].as_str()),
            (Some(true), Some("'name' is required."))
        );
        let unknown = call("get_prototype", json!({ "id": "WEB-P7", "file": "app.js" }));
        assert!(
            unknown["content"][0]["text"].as_str().unwrap().contains("get_prototype has no argument 'file'"),
            "{unknown}"
        );
        let tools =
            crate::agent::handle_mcp(&store, &json!({ "jsonrpc": "2.0", "id": 2, "method": "tools/list" })).unwrap();
        let names: Vec<&str> =
            tools["result"]["tools"].as_array().unwrap().iter().filter_map(|tool| tool["name"].as_str()).collect();
        for tool in TOOLS {
            assert!(names.contains(&tool.name), "{}", tool.name);
            let error = run(&store, tool.name, json!({ "no_such_argument": 1 })).unwrap_err().to_string();
            assert!(error.contains(&format!("{} has no argument 'no_such_argument'", tool.name)), "{error}");
        }
        assert!(!names.iter().any(|name| name.contains("delete")), "agents archive");
        drop(store);
        std::fs::remove_dir_all(folder).unwrap();
    }

    #[test]
    fn the_command_has_a_word_for_every_prototype_tool() {
        use crate::agent::{Command, parse_command};
        let argv = |line: &str| line.split('|').map(str::to_string).collect::<Vec<_>>();
        // Every flag the guide shows parses.
        for line in [
            "prototypes|WEB|--archived",
            "prototype|WEB-P3|--file|app.js|--file|style.css|--version|2|--variant|B|--comments|all|--versions|--run-folder",
            "prototype-add|WEB|Checkout,|three|steps|--folder|proto|--description|d|--note|n|--task|WEB-12",
            "prototype-add|WEB|Date picker|--file|index.html|--file|app.js",
            "prototype-save|WEB-P3|--file|app.js|--replace|--remove|old.css|--remove|older.css|--variant|B|--note|n",
            "prototype-save|WEB-P3|--folder|proto",
            "prototype-edit|WEB-P3|--name|n|--description|d|--state|review|--task|WEB-12",
            "prototype-edit|WEB-P3|--no-task",
            "prototype-resolve|WEB-P3|2|--reply|Done in version 4",
            "prototype-archive|WEB-P3",
            "prototype-restore|WEB-P3",
            "prototype-handoff|WEB-P3",
        ] {
            assert!(matches!(parse_command(&argv(line)), Ok(Command::Tool(..))), "{line}");
        }
        let Ok(Command::Tool(tool, args)) =
            parse_command(&argv("prototype-add|WEB|Date|picker|--file|pages/index.html|--file|app.js"))
        else {
            panic!("not a tool")
        };
        assert_eq!(
            (tool, args["name"].as_str(), args["project"].as_str()),
            ("create_prototype", Some("Date picker"), Some("WEB"))
        );
        // A file on disk is read by its absolute path and keeps the path it was given by.
        assert_eq!(args["files"][0]["path"], "pages/index.html");
        assert!(Path::new(args["files"][0]["source"].as_str().unwrap()).is_absolute());
        assert_eq!(args["files"][1]["path"], "app.js");
        let absolute = std::env::temp_dir().join("elsewhere").join("style.css").to_string_lossy().into_owned();
        let line = format!("prototype-save|WEB-P3|--file|{absolute}|--file|./app.js|--file|..\\outside.html");
        let Ok(Command::Tool(_, args)) = parse_command(&argv(&line)) else { panic!("not a tool") };
        let paths: Vec<&str> =
            args["files"].as_array().unwrap().iter().filter_map(|file| file["path"].as_str()).collect();
        assert_eq!(paths, ["style.css", "app.js", "..\\outside.html"]);
        assert!(clean_path(paths[2]).is_err());
        let Ok(Command::Tool(tool, args)) = parse_command(&argv("prototype|WEB-P3|--file|app.js|--version|2")) else {
            panic!("not a tool")
        };
        assert_eq!((tool, &args), ("get_prototype", &json!({ "id": "WEB-P3", "files": ["app.js"], "version": "2" })));
        let Ok(Command::Tool(_, args)) = parse_command(&argv("prototype-edit|WEB-P3|--no-task")) else {
            panic!("not a tool")
        };
        assert_eq!(args, json!({ "id": "WEB-P3", "task": "" }));
        for line in [
            "prototypes",
            "prototype|WEB-P3|extra",
            "prototype-add|WEB|No files",
            "prototype-save|WEB-P3",
            "prototype-edit|WEB-P3|--file|app.js",
            "prototype-edit|WEB-P3|--statee|review",
            "prototype-resolve|WEB-P3",
            "prototype-delete|WEB-P3",
            "prototype-archive|WEB-P3|--yes",
        ] {
            assert!(parse_command(&argv(line)).is_err(), "{line}");
        }
        // Other commands keep their one --file.
        assert!(
            matches!(parse_command(&argv("export|--file|a.json|--file|b.json")), Ok(Command::Tool("export_data", args)) if args["file"] == "b.json")
        );
    }
}
