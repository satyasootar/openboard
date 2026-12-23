//! Comments on a canvas: pinned to a node, an arrow, or a spot, and open until resolved. This is
//! how a person tells an agent what to change: the agent reads the open ones, each with what it is
//! on as the canvas has it now, changes the canvas, and resolves each with a line of reply.
//!
//! A comment's own columns say who wrote and who resolved it, so comments add nothing to the
//! canvas's History and leave its `updated_at` alone.

use rusqlite::{Connection, OptionalExtension, params};
use serde_json::{Value, json};

use super::Document;
use super::tools::{Args, canvas_key, find, flag, node_json, open, required, text};
use crate::db;
use crate::error::CoreError;
use crate::store::ProjectStore;

/// A comment says what to change; anything longer belongs in a text node.
const MAX_TEXT: usize = 4_000;

struct Comment {
    id: i64,
    on: String,
    spot: Option<(i64, i64)>,
    text: String,
    author: String,
    created_at: i64,
    resolved_at: Option<i64>,
    resolved_by: String,
    reply: String,
}

const COLUMNS: &str = "id, node, x, y, text, author, created_at, resolved_at, resolved_by, reply";

fn from_row(row: &rusqlite::Row) -> rusqlite::Result<Comment> {
    Ok(Comment {
        id: row.get(0)?,
        on: row.get(1)?,
        spot: row.get::<_, Option<i64>>(2)?.zip(row.get::<_, Option<i64>>(3)?),
        text: row.get(4)?,
        author: row.get(5)?,
        created_at: row.get(6)?,
        resolved_at: row.get(7)?,
        resolved_by: row.get(8)?,
        reply: row.get(9)?,
    })
}

/// A comment as callers get it. `on` is the id it is pinned to, and `node` or `arrow` is that
/// element as the canvas has it now (`gone` when it was removed since), so one read is enough to
/// act on it. Empty fields are left out.
fn comment_json(conn: &Connection, document: &Document, comment: &Comment) -> Value {
    let mut value = json!({
        "id": comment.id,
        "text": comment.text,
        "author": comment.author,
        "created_at": comment.created_at,
    });
    if !comment.on.is_empty() {
        value["on"] = json!(comment.on);
        if let Some(node) = document.node(&comment.on) {
            value["node"] = node_json(conn, node);
        } else if let Some(edge) = document.edges.iter().find(|edge| edge.id == comment.on) {
            value["arrow"] = json!(edge);
        } else {
            value["gone"] = json!(true);
        }
    }
    if let Some((x, y)) = comment.spot {
        value["x"] = json!(x);
        value["y"] = json!(y);
    }
    if let Some(at) = comment.resolved_at {
        value["resolved"] = json!(true);
        value["resolved_at"] = json!(at);
        value["resolved_by"] = json!(comment.resolved_by);
    }
    if !comment.reply.is_empty() {
        value["reply"] = json!(comment.reply);
    }
    value
}

fn one(conn: &Connection, canvas_id: &str, id: i64) -> Result<Option<Comment>, CoreError> {
    Ok(conn
        .query_row(
            &format!("SELECT {COLUMNS} FROM canvas_comment WHERE canvas_id = ?1 AND id = ?2"),
            params![canvas_id, id],
            from_row,
        )
        .optional()?)
}

/// A whole number an MCP client gave as a number, or the command as text.
fn number(args: &Args, key: &str) -> Result<Option<i64>, CoreError> {
    let wrong = || CoreError::invalid(format!("'{key}' is a number."));
    match args.get(key) {
        None | Some(Value::Null) => Ok(None),
        Some(Value::Number(number)) => number.as_f64().map(|value| Some(value.round() as i64)).ok_or_else(wrong),
        Some(Value::String(given)) => {
            given.trim().parse::<f64>().map(|value| Some(value.round() as i64)).map_err(|_| wrong())
        }
        Some(_) => Err(wrong()),
    }
}

/// The canvas's open comments, oldest first; `resolved` adds the resolved ones.
pub(super) fn list(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let conn = store.connection();
    let (canvas, project) = find(&conn, &required(args, "canvas")?)?;
    let document = super::document(&conn, &canvas.id)?;
    let open_only = if flag(args, "resolved") { "" } else { "AND resolved_at IS NULL" };
    let mut statement = conn.prepare_cached(&format!(
        "SELECT {COLUMNS} FROM canvas_comment WHERE canvas_id = ?1 {open_only} ORDER BY id"
    ))?;
    let comments = statement.query_map([&canvas.id], from_row)?.collect::<Result<Vec<_>, _>>()?;
    Ok(json!({
        "canvas": canvas_key(&project, &canvas),
        "name": canvas.name,
        "comments": comments.iter().map(|comment| comment_json(&conn, &document, comment)).collect::<Vec<_>>(),
    }))
}

/// Adds a comment: on a node or an arrow (`on`), on a spot (`x` and `y`), or on the canvas as a whole.
pub(super) fn add(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let actor = store.current_actor();
    let conn = store.connection();
    db::in_write(&conn, || {
        let (canvas, project) = open(&conn, args)?;
        let key = canvas_key(&project, &canvas);
        let words = required(args, "text")?.trim().to_string();
        if words.chars().count() > MAX_TEXT {
            return Err(CoreError::invalid(format!(
                "A comment is {MAX_TEXT} characters at most; this one has {}. Put long text in a text node.",
                words.chars().count()
            )));
        }
        let document = super::document(&conn, &canvas.id)?;
        let on = text(args, "on").map(|on| on.trim().to_string()).unwrap_or_default();
        if !on.is_empty() && document.node(&on).is_none() && !document.edges.iter().any(|edge| edge.id == on) {
            return Err(CoreError::invalid(format!(
                "{key} has no node or arrow '{on}'. `get_canvas` with view 'outline' lists them."
            )));
        }
        let spot = match (number(args, "x")?, number(args, "y")?) {
            (Some(x), Some(y)) => Some((x, y)),
            (None, None) => None,
            _ => return Err(CoreError::invalid("A comment on a spot takes both 'x' and 'y'.")),
        };
        conn.execute(
            "INSERT INTO canvas_comment (canvas_id, node, x, y, text, author, created_at) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7)",
            params![canvas.id, on, spot.map(|spot| spot.0), spot.map(|spot| spot.1), words, actor, db::now_millis()],
        )?;
        let made = one(&conn, &canvas.id, conn.last_insert_rowid())?.ok_or_else(|| CoreError::not_found("comment"))?;
        Ok(comment_json(&conn, &document, &made))
    })
}

/// Resolves a comment, with a line of reply when there is something to say; `reopen` opens it again.
pub(super) fn resolve(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let actor = store.current_actor();
    let conn = store.connection();
    db::in_write(&conn, || {
        let (canvas, project) = find(&conn, &required(args, "canvas")?)?;
        let key = canvas_key(&project, &canvas);
        let id = number(args, "comment")?
            .ok_or_else(|| CoreError::invalid("'comment' is required: a comment's id from list_canvas_comments."))?;
        let missing = || {
            CoreError::invalid(format!(
                "{key} has no comment {id}. `openboard canvas-comments {key} --all` lists them."
            ))
        };
        one(&conn, &canvas.id, id)?.ok_or_else(missing)?;
        if flag(args, "reopen") {
            // The reply stays: it is what was tried.
            conn.execute(
                "UPDATE canvas_comment SET resolved_at = NULL, resolved_by = '' WHERE canvas_id = ?1 AND id = ?2",
                params![canvas.id, id],
            )?;
        } else {
            let reply = text(args, "reply").map(|reply| reply.trim().to_string()).filter(|reply| !reply.is_empty());
            if reply.as_ref().is_some_and(|reply| reply.chars().count() > MAX_TEXT) {
                return Err(CoreError::invalid(format!("A reply is {MAX_TEXT} characters at most.")));
            }
            conn.execute(
                "UPDATE canvas_comment SET resolved_at = ?3, resolved_by = ?4, reply = COALESCE(?5, reply) \
                 WHERE canvas_id = ?1 AND id = ?2",
                params![canvas.id, id, db::now_millis(), actor, reply],
            )?;
        }
        let document = super::document(&conn, &canvas.id)?;
        let now = one(&conn, &canvas.id, id)?.ok_or_else(missing)?;
        Ok(comment_json(&conn, &document, &now))
    })
}
