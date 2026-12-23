//! What agents, the command, and the Windows app use to read and change canvases: one set of calls
//! with the same rules for all three (the app reaches them through `ffi.rs`'s `canvas` call).
//!
//! Callers name a canvas the way people see it, `WEB-C1` (project key, `-C`, its number), and a work
//! item on a task node as `WEB-12`. Answers stay small: lists have names and counts, a read can ask
//! for an outline, one group, or one kind, and a write answers with counts and the new ids.

use std::collections::{HashMap, HashSet};

use rusqlite::{Connection, params};
use serde_json::{Map, Value, json};

use super::layout::Direction;
use super::{Applied, Canvas, Document, Edit, Node, comments, handoff, images, mermaid};
use crate::agent::Tool;
use crate::db;
use crate::error::CoreError;
use crate::model::Project;
use crate::store::ProjectStore;

pub(super) type Args = Map<String, Value>;

const NODE_HELP: &str = "A node is {type, text or label, …}: text {text: Markdown}; shape {text, shape: rectangle|rounded|ellipse|diamond}; table {label, rows: [[cell, …] or {cells: […], key: true}]}; image {file: absolute path, label}; group {label}; task {task: WEB-12}. Any node takes id (one is made when left out), color (indigo, blue, teal, green, yellow, orange, red, pink, purple, gray, or #rrggbb), group (the id of the group node it is in), and x, y, width, height: leave x and y out and the canvas places the node by its arrows; leave the size out and it fits the content.";
const MERMAID_HELP: &str = "Mermaid text (flowchart or graph, and erDiagram) to add as real nodes and arrows, placed for you inside one group: a flowchart's nodes become shapes, its subgraphs groups; an erDiagram's entities become tables with their columns, its relations labeled lines. Other kinds of Mermaid are refused.";
const EDGE_HELP: &str = "An arrow is {from, to} (node ids) with optional id, label, fromSide and toSide (top, right, bottom, left), fromEnd and toEnd (none, arrow; an arrow at the end unless said), line (straight, elbow), color.";

/// The canvas tools MCP clients see. Deleting is on the command only, as for work items.
pub const TOOLS: &[Tool] = &[
    Tool {
        name: "list_canvases",
        description: "List a project's canvases (boards of nodes and arrows: ER diagrams, flows, research): id (WEB-C1), name, counts of nodes, arrows, and open comments, when it changed, who made it. No documents.",
        schema: || {
            json!({
                "type": "object",
                "properties": {
                    "project": { "type": "string", "description": "Project key, like WEB" },
                    "archived": { "type": "boolean", "description": "List the archived canvases instead" }
                },
                "required": ["project"]
            })
        },
    },
    Tool {
        name: "get_canvas",
        description: "Read one canvas (WEB-C1): its nodes and arrows in the JSON Canvas shape. view 'outline' gives ids, kinds, labels, groups, and arrows without positions, as lines of text (per kind `id label`, arrows `from>to: label`, a chain as `a>b>c`; a 200-node canvas in under 10 KB); 'history' gives its changes, newest first. group or kind keep only that group's or that kind's nodes and the arrows among them.",
        schema: || {
            json!({
                "type": "object",
                "properties": {
                    "canvas": { "type": "string", "description": "Canvas id, like WEB-C1" },
                    "view": { "type": "string", "enum": ["full", "outline", "history"] },
                    "group": { "type": "string", "description": "Only this group node and what is in it" },
                    "kind": { "type": "string", "enum": ["text", "shape", "table", "image", "group", "task"] },
                    "full": { "type": "boolean", "description": "With view history: each change's operations too" }
                },
                "required": ["canvas"]
            })
        },
    },
    Tool {
        name: "create_canvas",
        description: "Create a canvas in a project, with nodes and arrows in the same call. Positions can be left out: the canvas lays the nodes out by their arrows (direction right or down). Answers with its id, counts, and the new ids; get_canvas reads it.",
        schema: || {
            json!({
                "type": "object",
                "properties": {
                    "project": { "type": "string", "description": "Project key, like WEB" },
                    "name": { "type": "string" },
                    "nodes": { "type": "array", "items": { "type": "object" }, "description": NODE_HELP },
                    "edges": { "type": "array", "items": { "type": "object" }, "description": EDGE_HELP },
                    "mermaid": { "type": "string", "description": MERMAID_HELP },
                    "direction": { "type": "string", "enum": ["right", "down"], "description": "Which way the arrows run when the canvas places nodes; right unless given" }
                },
                "required": ["project", "name"]
            })
        },
    },
    Tool {
        name: "update_canvas",
        description: "Change a canvas by operations, not by sending it back whole: add nodes and arrows, update them by id (only the fields given change; null sets a field back to its default, and for width and height to the size the content needs), remove them by id. All of one call is saved, or none of it with what to fix. Moving a group moves what is in it; removing a node removes its arrows. name renames the canvas.",
        schema: || {
            json!({
                "type": "object",
                "properties": {
                    "canvas": { "type": "string", "description": "Canvas id, like WEB-C1" },
                    "name": { "type": "string" },
                    "add_nodes": { "type": "array", "items": { "type": "object" }, "description": NODE_HELP },
                    "update_nodes": { "type": "array", "items": { "type": "object" }, "description": "Each {id, …fields to change}" },
                    "remove_nodes": { "type": "array", "items": { "type": "string" }, "description": "Node ids" },
                    "add_edges": { "type": "array", "items": { "type": "object" }, "description": EDGE_HELP },
                    "update_edges": { "type": "array", "items": { "type": "object" }, "description": "Each {id, …fields to change}" },
                    "remove_edges": { "type": "array", "items": { "type": "string" }, "description": "Arrow ids" },
                    "mermaid": { "type": "string", "description": MERMAID_HELP },
                    "direction": { "type": "string", "enum": ["right", "down"] }
                },
                "required": ["canvas"]
            })
        },
    },
    Tool {
        name: "duplicate_canvas",
        description: "Copy a canvas into a new one in the same project, to try an alternative beside it. Comments and History stay with the original.",
        schema: || json!({"type":"object", "properties":{"canvas":{"type":"string"}, "name":{"type":"string", "description":"The copy's name; '<name> copy' when left out"}}, "required":["canvas"]}),
    },
    Tool {
        name: "archive_canvas",
        description: "Archive a canvas: it leaves the list and keeps everything. restore_canvas brings it back.",
        schema: || json!({"type":"object", "properties":{"canvas":{"type":"string"}}, "required":["canvas"]}),
    },
    Tool {
        name: "restore_canvas",
        description: "Bring an archived canvas back to the list.",
        schema: || json!({"type":"object", "properties":{"canvas":{"type":"string"}}, "required":["canvas"]}),
    },
    Tool {
        name: "list_canvas_comments",
        description: "The open comments of a canvas, oldest first: what a person asks to change. Each has its id, text, author, and what it is on: 'on' is the id of a node or arrow, with that node or arrow as the canvas has it now ('gone' when it was removed), or x and y for a spot; a comment with neither is about the whole canvas. Change the canvas with update_canvas, then resolve_canvas_comment. resolved: true adds the resolved ones with their replies.",
        schema: || json!({"type":"object", "properties":{"canvas":{"type":"string"}, "resolved":{"type":"boolean", "description":"Also the resolved comments"}}, "required":["canvas"]}),
    },
    Tool {
        name: "add_canvas_comment",
        description: "Leave a comment on a canvas for a person or another agent: on a node or an arrow (on: its id), on a spot (x and y), or on the canvas as a whole.",
        schema: || json!({"type":"object", "properties":{"canvas":{"type":"string"}, "text":{"type":"string", "description":"Markdown"}, "on":{"type":"string", "description":"The id of the node or arrow it is about"}, "x":{"type":"number"}, "y":{"type":"number"}}, "required":["canvas", "text"]}),
    },
    Tool {
        name: "resolve_canvas_comment",
        description: "Resolve a comment once the canvas has what it asked for, with a one-line reply that says what changed. reopen: true opens a resolved comment again.",
        schema: || json!({"type":"object", "properties":{"canvas":{"type":"string"}, "comment":{"type":"integer", "description":"The comment's id from list_canvas_comments"}, "reply":{"type":"string"}, "reopen":{"type":"boolean"}}, "required":["canvas", "comment"]}),
    },
    Tool {
        name: "canvas_handoff",
        description: "One canvas as text to build from: its outline, the tables as Markdown tables with their relations, everything else as a Mermaid flowchart, the open comments, and the work items on it. Read this before writing code from a canvas.",
        schema: || json!({"type":"object", "properties":{"canvas":{"type":"string"}}, "required":["canvas"]}),
    },
    Tool {
        name: "get_canvas_image",
        description: "Return the picture of one image node of a canvas, to look at it. node can be left out when the canvas has one image.",
        schema: || json!({"type":"object", "properties":{"canvas":{"type":"string"}, "node":{"type":"string", "description":"The image node's id"}}, "required":["canvas"]}),
    },
];

/// What the canvas calls that aren't MCP tools take: the command's and the app's own.
pub(crate) const COMMAND_ARGUMENTS: &[(&str, &[&str])] = &[
    ("delete_canvas", &["canvas"]),
    ("canvas_counts", &[]),
    ("search_canvases", &["query", "limit"]),
    ("is_mermaid", &["text"]),
];

/// Arguments the command sends under its own names (`--outline`, `--history`).
pub(crate) const ALSO_TAKEN: &[(&str, &[&str])] = &[("get_canvas", &["outline", "history"])];

pub(crate) fn handles(tool: &str) -> bool {
    TOOLS.iter().any(|known| known.name == tool) || COMMAND_ARGUMENTS.iter().any(|(name, _)| *name == tool)
}

/// Runs one canvas tool.
pub(crate) fn call(store: &ProjectStore, tool: &str, args: &Args) -> Result<Value, CoreError> {
    match tool {
        "list_canvases" => list(store, args),
        "get_canvas" => read(store, args),
        // For the app's paste: whether text is Mermaid that update_canvas takes.
        "is_mermaid" => Ok(json!(mermaid::is_read(&text(args, "text").unwrap_or_default()))),
        "create_canvas" => create(store, args),
        "update_canvas" => update(store, args),
        "duplicate_canvas" => duplicate(store, args),
        "archive_canvas" => set_archived(store, args, true),
        "restore_canvas" => set_archived(store, args, false),
        "get_canvas_image" => image(store, args).map(|(about, _)| about),
        "list_canvas_comments" => comments::list(store, args),
        "add_canvas_comment" => comments::add(store, args),
        "resolve_canvas_comment" => comments::resolve(store, args),
        "canvas_handoff" => handoff::handoff(store, args),
        "delete_canvas" => delete(store, args),
        "canvas_counts" => counts(store),
        "search_canvases" => search(store, args),
        other => Err(CoreError::invalid(format!("Unknown tool '{other}'."))),
    }
}

// MARK: Arguments

pub(super) fn text(args: &Args, key: &str) -> Option<String> {
    match args.get(key)? {
        Value::String(text) => Some(text.clone()),
        Value::Null => None,
        other => Some(other.to_string()),
    }
}

pub(super) fn required(args: &Args, key: &str) -> Result<String, CoreError> {
    text(args, key)
        .filter(|text| !text.trim().is_empty())
        .ok_or_else(|| CoreError::invalid(format!("'{key}' is required.")))
}

pub(super) fn flag(args: &Args, key: &str) -> bool {
    args.get(key).and_then(Value::as_bool).unwrap_or(false)
}

/// A value the command gave as text: JSON, or `@file` for JSON (or Mermaid) kept in a file.
fn from_text(given: &str, key: &str) -> Result<String, CoreError> {
    match given.trim().strip_prefix('@') {
        Some(file) => std::fs::read_to_string(file)
            .map_err(|error| CoreError::invalid(format!("'{key}': couldn't read the file '{file}': {error}"))),
        None => Ok(given.to_string()),
    }
}

/// A list of objects: as JSON from an MCP client, or as JSON text or `@file` from the command.
fn objects(args: &Args, key: &str) -> Result<Vec<Args>, CoreError> {
    let wrong = || CoreError::invalid(format!("'{key}' is a JSON list of objects, like [{{\"id\": \"n1\"}}]."));
    let list = match args.get(key) {
        None | Some(Value::Null) => return Ok(Vec::new()),
        Some(Value::String(given)) => serde_json::from_str::<Value>(&from_text(given, key)?)
            .map_err(|error| CoreError::invalid(format!("'{key}' is not JSON ({error}).")))?,
        Some(other) => other.clone(),
    };
    match list {
        Value::Object(one) => Ok(vec![one]),
        Value::Array(items) => items
            .into_iter()
            .map(|item| match item {
                Value::Object(map) => Ok(map),
                _ => Err(wrong()),
            })
            .collect(),
        _ => Err(wrong()),
    }
}

/// A list of ids: a JSON list, or `n1,n2` from the command.
fn ids(args: &Args, key: &str) -> Result<Vec<String>, CoreError> {
    let wrong = || CoreError::invalid(format!("'{key}' is a list of ids, like [\"n1\", \"n2\"]."));
    let words =
        |items: &[Value]| items.iter().map(|item| item.as_str().map(str::to_string).ok_or_else(wrong)).collect();
    match args.get(key) {
        None | Some(Value::Null) => Ok(Vec::new()),
        Some(Value::Array(items)) => words(items),
        Some(Value::String(given)) if given.trim().starts_with('[') => {
            words(serde_json::from_str::<Value>(given).ok().as_ref().and_then(Value::as_array).ok_or_else(wrong)?)
        }
        Some(Value::String(given)) => {
            Ok(given.split(',').map(|id| id.trim().to_string()).filter(|id| !id.is_empty()).collect())
        }
        Some(_) => Err(wrong()),
    }
}

// MARK: Finding things

/// A project by its key (`WEB`), its name, or its id in the store (what the app has).
fn project_for(conn: &Connection, wanted: &str) -> Result<Project, CoreError> {
    let wanted = wanted.trim();
    let projects = db::projects(conn, true)?;
    projects
        .iter()
        .find(|project| project.key.eq_ignore_ascii_case(wanted) || project.id == wanted)
        .or_else(|| projects.iter().find(|project| project.name.eq_ignore_ascii_case(wanted)))
        .cloned()
        .ok_or_else(|| {
            let keys: Vec<String> =
                projects.iter().filter(|p| !p.archived).map(|p| format!("{} ({})", p.key, p.name)).collect();
            CoreError::invalid(format!("No project '{wanted}'. Projects: {}.", keys.join(", ")))
        })
}

pub(super) fn canvas_key(project: &Project, canvas: &Canvas) -> String {
    format!("{}-C{}", project.key, canvas.number)
}

/// `WEB-C1`, or a canvas's id in the store, to the canvas and its project.
pub(super) fn find(conn: &Connection, wanted: &str) -> Result<(Canvas, Project), CoreError> {
    let wanted = wanted.trim();
    if let Some(canvas) = super::by_id(conn, wanted)? {
        let project = db::project(conn, &canvas.project_id)?;
        return Ok((canvas, project));
    }
    let named = wanted
        .rsplit_once('-')
        .and_then(|(key, number)| Some((key, number.strip_prefix(['C', 'c'])?.parse::<i64>().ok()?)));
    let Some((key, number)) = named else {
        return Err(CoreError::invalid(format!("'{wanted}' is not a canvas id. Ids look like WEB-C1.")));
    };
    let project = project_for(conn, key)?;
    let canvas = super::by_number(conn, &project.id, number)?.ok_or_else(|| {
        CoreError::invalid(format!("No canvas {wanted}. `openboard canvases {}` lists them.", project.key))
    })?;
    Ok((canvas, project))
}

/// A work item by `WEB-12` or by its id in the store, as (id, key).
fn find_task(conn: &Connection, wanted: &str) -> Result<(String, String), CoreError> {
    let wanted = wanted.trim();
    let by_key = wanted.rsplit_once('-').and_then(|(key, number)| Some((key, number.parse::<i64>().ok()?)));
    if let Some((key, number)) = by_key
        && let Ok(project) = project_for(conn, key)
        && let Some(task) = db::task_by_number(conn, &project.id, number)?
    {
        return Ok((task.id, format!("{}-{}", project.key, task.number)));
    }
    let task = db::task(conn, wanted).map_err(|_| CoreError::invalid(format!("No work item '{wanted}'.")))?;
    let project = db::project(conn, &task.project_id)?;
    Ok((task.id, format!("{}-{}", project.key, task.number)))
}

// MARK: Answers

/// A canvas as lists show it. Empty fields are left out.
fn canvas_json(project: &Project, canvas: &Canvas) -> Value {
    let mut value = json!({
        "id": canvas_key(project, canvas),
        "name": canvas.name,
        "nodes": canvas.nodes,
        "edges": canvas.edges,
        "updated_at": canvas.updated_at,
        "created_by": canvas.created_by,
    });
    if canvas.open_comments > 0 {
        value["open_comments"] = json!(canvas.open_comments);
    }
    if canvas.archived_at.is_some() {
        value["archived"] = json!(true);
    }
    value
}

/// A node as callers get it: a task node names its work item as people do, with its title and
/// status as they are now.
pub(super) fn node_json(conn: &Connection, node: &Node) -> Value {
    let mut value = serde_json::to_value(node).unwrap_or_default();
    if node.kind == "task" {
        match db::task(conn, &node.task).ok().and_then(|task| Some((db::project(conn, &task.project_id).ok()?, task))) {
            Some((project, task)) => {
                value["task"] = json!(format!("{}-{}", project.key, task.number));
                value["task_id"] = json!(task.id);
                value["title"] = json!(task.title);
                value["status"] = json!(task.status.as_str());
            }
            None => value["missing"] = json!(true),
        }
    }
    value
}

/// A label for the outline: the first line, 60 characters at most.
fn short(text: &str) -> String {
    let line = text.lines().next().unwrap_or_default().trim();
    if line.chars().count() > 60 { line.chars().take(59).collect::<String>() + "…" } else { line.to_string() }
}

/// Ids, kinds, labels, groups, and arrows, with no positions, as lines of text (an answer in JSON
/// costs ten bytes a node in quotes alone): per kind one line a node, `id label`; `groups` by id
/// with their label and what is in them, in the same form; `arrows` as `from>to` or
/// `from>to: label`, and `a>b>c` for arrows without a label that follow each other.
fn outline(conn: &Connection, document: &Document) -> Value {
    fn part(conn: &Connection, document: &Document, container: &str, depth: usize) -> Map<String, Value> {
        let mut lines = Map::new();
        let mut groups = Map::new();
        // A node whose group isn't in what is shown (a read of one group or one kind) stands at the top.
        let here =
            |node: &&Node| node.group == container || (container.is_empty() && document.node(&node.group).is_none());
        for node in document.nodes.iter().filter(here) {
            if node.kind == "group" {
                let mut inside = if depth < 32 { part(conn, document, &node.id, depth + 1) } else { Map::new() };
                inside.insert("label".into(), json!(short(&node.label)));
                groups.insert(node.id.clone(), Value::Object(inside));
                continue;
            }
            let label = match node.kind.as_str() {
                "text" | "shape" => short(&node.text),
                "task" => {
                    let shown = node_json(conn, node);
                    format!(
                        "{} {}",
                        shown["task"].as_str().unwrap_or("?"),
                        short(shown["title"].as_str().unwrap_or(""))
                    )
                }
                "table" => format!("{} ({} rows)", short(&node.label), node.rows.len()),
                _ => short(&node.label),
            };
            if let Value::String(text) = lines.entry(node.kind.clone()).or_insert_with(|| json!("")) {
                if !text.is_empty() {
                    text.push('\n');
                }
                text.push_str(format!("{} {label}", node.id).trim_end());
            }
        }
        if !groups.is_empty() {
            lines.insert("groups".into(), Value::Object(groups));
        }
        lines
    }
    let mut value = part(conn, document, "", 0);
    // One line an arrow, and an arrow without a label that starts where such a line ends goes on
    // that line: `a>b>c`.
    let mut arrows: Vec<String> = Vec::new();
    let mut ends: HashMap<&str, usize> = HashMap::new();
    for edge in &document.edges {
        if !edge.label.is_empty() {
            arrows.push(format!("{}>{}: {}", edge.from, edge.to, short(&edge.label)));
            continue;
        }
        let line = match ends.remove(edge.from.as_str()) {
            Some(line) => {
                arrows[line].push('>');
                arrows[line].push_str(&edge.to);
                line
            }
            None => {
                arrows.push(format!("{}>{}", edge.from, edge.to));
                arrows.len() - 1
            }
        };
        ends.insert(&edge.to, line);
    }
    if !arrows.is_empty() {
        value.insert("arrows".into(), json!(arrows.join("\n")));
    }
    Value::Object(value)
}

/// The answer to a write: the canvas as lists show it, and the ids the write made.
fn written(conn: &Connection, project: &Project, id: &str, applied: &Applied) -> Result<Value, CoreError> {
    let canvas = super::by_id(conn, id)?.ok_or_else(|| CoreError::not_found(id))?;
    let mut value = canvas_json(project, &canvas);
    if !applied.added_nodes.is_empty() {
        value["added_nodes"] = json!(applied.added_nodes);
    }
    if !applied.added_edges.is_empty() {
        value["added_edges"] = json!(applied.added_edges);
    }
    Ok(value)
}

// MARK: Reading

fn list(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let conn = store.connection();
    let project = project_for(&conn, &required(args, "project")?)?;
    let canvases = super::list(&conn, &project.id, flag(args, "archived"))?;
    Ok(Value::Array(canvases.iter().map(|canvas| canvas_json(&project, canvas)).collect()))
}

/// Per project id, its canvases and their open comments: what the sidebar's row shows.
fn counts(store: &ProjectStore) -> Result<Value, CoreError> {
    let conn = store.connection();
    let mut statement = conn.prepare_cached(
        "SELECT c.project_id, COUNT(*), (SELECT COUNT(*) FROM canvas_comment m JOIN canvas o ON o.id = m.canvas_id \
         WHERE o.project_id = c.project_id AND o.archived_at IS NULL AND m.resolved_at IS NULL) \
         FROM canvas c WHERE c.archived_at IS NULL GROUP BY c.project_id",
    )?;
    let rows = statement.query_map([], |row| {
        Ok((
            row.get::<_, String>(0)?,
            json!({ "canvases": row.get::<_, i64>(1)?, "open_comments": row.get::<_, i64>(2)? }),
        ))
    })?;
    Ok(Value::Object(rows.collect::<Result<Map<String, Value>, _>>()?))
}

fn read(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let conn = store.connection();
    let (canvas, project) = find(&conn, &required(args, "canvas")?)?;
    let view = match text(args, "view").unwrap_or_default().trim().to_lowercase().as_str() {
        "history" => "history",
        "outline" => "outline",
        "" | "full" if flag(args, "history") => "history",
        "" | "full" if flag(args, "outline") => "outline",
        "" | "full" => "full",
        other => return Err(CoreError::invalid(format!("View '{other}' is not one of full, outline, history."))),
    };
    let mut value = canvas_json(&project, &canvas);
    if view == "history" {
        value["history"] = history(&conn, &canvas.id, flag(args, "full") || flag(args, "history"))?;
        return Ok(value);
    }
    let mut document = super::document(&conn, &canvas.id)?;
    if let Some(group) = text(args, "group").filter(|group| !group.is_empty()) {
        if document.node(&group).is_none_or(|node| node.kind != "group") {
            let known: Vec<&str> =
                document.nodes.iter().filter(|node| node.kind == "group").map(|node| node.id.as_str()).collect();
            return Err(CoreError::invalid(format!(
                "No group '{group}' in {}. Groups: {}.",
                canvas_key(&project, &canvas),
                if known.is_empty() { "none".to_string() } else { known.join(", ") }
            )));
        }
        let kept: Vec<Node> = document
            .nodes
            .iter()
            .filter(|node| node.id == group || document.is_inside(node, &group))
            .cloned()
            .collect();
        document.nodes = kept;
    }
    if let Some(kind) = text(args, "kind").filter(|kind| !kind.is_empty()) {
        if !super::KINDS.contains(&kind.as_str()) {
            return Err(CoreError::invalid(format!("Kind '{kind}' is not one of {}.", super::KINDS.join(", "))));
        }
        document.nodes.retain(|node| node.kind == kind);
    }
    let kept: HashSet<&str> = document.nodes.iter().map(|node| node.id.as_str()).collect();
    document.edges.retain(|edge| kept.contains(edge.from.as_str()) && kept.contains(edge.to.as_str()));
    if view == "outline" {
        value["outline"] = outline(&conn, &document);
        return Ok(value);
    }
    if document.nodes.iter().any(|node| node.kind == "image")
        && let Some(folder) = images::folder_path(store.path(), &project.id)
    {
        value["image_folder"] = json!(folder);
    }
    value["nodes"] = Value::Array(document.nodes.iter().map(|node| node_json(&conn, node)).collect());
    value["edges"] = json!(document.edges);
    Ok(value)
}

/// The canvas's last 50 changes, newest first: who, when, and what in a line. `full` adds the
/// operations themselves.
fn history(conn: &Connection, canvas_id: &str, full: bool) -> Result<Value, CoreError> {
    let mut statement = conn.prepare_cached(
        "SELECT seq, at, actor, summary, ops FROM canvas_change WHERE canvas_id = ?1 ORDER BY seq DESC LIMIT 50",
    )?;
    let rows = statement.query_map([canvas_id], |row| {
        let mut entry = json!({
            "change": row.get::<_, i64>(0)?,
            "at": row.get::<_, i64>(1)?,
            "actor": row.get::<_, String>(2)?,
            "summary": row.get::<_, String>(3)?,
        });
        if full {
            entry["ops"] = serde_json::from_str(&row.get::<_, String>(4)?).unwrap_or_default();
        }
        Ok(entry)
    })?;
    Ok(Value::Array(rows.collect::<Result<_, _>>()?))
}

/// One image node's file, with its bytes for MCP (the command prints where the file is).
pub(crate) fn image(store: &ProjectStore, args: &Args) -> Result<(Value, Vec<u8>), CoreError> {
    let conn = store.connection();
    let (canvas, project) = find(&conn, &required(args, "canvas")?)?;
    let document = super::document(&conn, &canvas.id)?;
    let key = canvas_key(&project, &canvas);
    let pictures: Vec<&Node> = document.nodes.iter().filter(|node| node.kind == "image").collect();
    let node = match text(args, "node").filter(|node| !node.trim().is_empty()) {
        Some(id) => *pictures
            .iter()
            .find(|node| node.id == id.trim())
            .ok_or_else(|| CoreError::invalid(format!("{key} has no image node '{id}'.")))?,
        None => match pictures.as_slice() {
            [only] => *only,
            [] => return Err(CoreError::invalid(format!("{key} has no images."))),
            many => {
                let known: Vec<&str> = many.iter().map(|node| node.id.as_str()).collect();
                return Err(CoreError::invalid(format!(
                    "{key} has {} images; pass 'node': {}.",
                    many.len(),
                    known.join(", ")
                )));
            }
        },
    };
    let path = images::path(store.path(), &project.id, &node.image)?;
    let bytes = std::fs::read(&path)?;
    let about = json!({
        "canvas": key,
        "node": node.id,
        "name": node.image,
        "path": path.to_string_lossy(),
        "size": bytes.len(),
        "media_type": images::media_type(&node.image),
    });
    Ok((about, bytes))
}

/// Canvases whose name or content has every word of the query, newest first: for Ctrl K.
fn search(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let words: Vec<String> = required(args, "query")?.split_whitespace().map(str::to_lowercase).collect();
    let limit = text(args, "limit").and_then(|limit| limit.parse::<usize>().ok()).unwrap_or(8);
    let conn = store.connection();
    // ponytail: every canvas's search text is read for each query; an FTS table if a store gets
    // thousands of canvases.
    let mut statement = conn.prepare_cached(
        "SELECT c.id, c.name, c.search_text FROM canvas c JOIN project p ON p.id = c.project_id \
         WHERE c.archived_at IS NULL AND p.archived = 0 ORDER BY c.updated_at DESC",
    )?;
    let rows = statement
        .query_map([], |row| Ok((row.get::<_, String>(0)?, row.get::<_, String>(1)?, row.get::<_, String>(2)?)))?
        .collect::<Result<Vec<_>, _>>()?;
    let mut found = Vec::new();
    for (id, name, content) in rows {
        let name = name.to_lowercase();
        if words.iter().all(|word| name.contains(word) || content.contains(word)) {
            let (canvas, project) = find(&conn, &id)?;
            let mut value = canvas_json(&project, &canvas);
            value["project"] = json!(project.key);
            value["project_id"] = json!(project.id);
            found.push(value);
            if found.len() == limit {
                break;
            }
        }
    }
    Ok(Value::Array(found))
}

// MARK: Writing

/// Turns what callers give into what the document keeps, on every node of the edit: an image's
/// `file` is copied into the project's images and becomes `image`, and a task's `WEB-12` becomes the
/// work item's id. What `get_canvas` adds to a task node (its title and status) is dropped, so a node
/// read from one canvas can be given to another.
fn prepare(store_path: &str, conn: &Connection, project: &Project, edit: &mut Edit) -> Result<(), CoreError> {
    for node in edit.add_nodes.iter_mut().chain(edit.update_nodes.iter_mut()) {
        for shown in ["task_id", "title", "status", "missing"] {
            node.remove(shown);
        }
        if let Some(file) = node.remove("file") {
            let file = file.as_str().ok_or_else(|| CoreError::invalid("'file' is the path of an image."))?;
            let (name, size) = images::add(store_path, &project.id, file)?;
            node.insert("image".into(), json!(name));
            if let Some((width, height)) = size
                && !node.contains_key("width")
                && !node.contains_key("height")
                && width > 0
                && height > 0
            {
                // As large as it is, up to 480 by 360.
                let scale = (480.0 / f64::from(width)).min(360.0 / f64::from(height)).min(1.0);
                node.insert("width".into(), json!((f64::from(width) * scale).round().max(40.0)));
                node.insert("height".into(), json!((f64::from(height) * scale).round().max(40.0)));
            }
        } else if let Some(name) = node.get("image").and_then(Value::as_str) {
            images::path(store_path, &project.id, name)?;
        }
        if let Some(task) = node.get("task").and_then(Value::as_str).map(str::to_string) {
            node.insert("task".into(), json!(find_task(conn, &task)?.0));
        }
    }
    Ok(())
}

/// Mermaid text given with a call becomes nodes and arrows of its edit, before the call's own.
/// `taken` is the ids the canvas has.
fn add_mermaid(args: &Args, mut taken: HashSet<String>, edit: &mut Edit) -> Result<(), CoreError> {
    let Some(given) = text(args, "mermaid").filter(|given| !given.trim().is_empty()) else {
        return Ok(());
    };
    taken.extend(
        edit.add_nodes.iter().chain(&edit.add_edges).filter_map(|own| own.get("id")?.as_str().map(String::from)),
    );
    let diagram = mermaid::read(&from_text(&given, "mermaid")?, &taken)?;
    edit.add_nodes.splice(0..0, diagram.nodes);
    edit.add_edges.splice(0..0, diagram.edges);
    if text(args, "direction").is_none() {
        edit.direction = diagram.direction;
    }
    Ok(())
}

fn edit_from(args: &Args, nodes: &str, edges: &str) -> Result<Edit, CoreError> {
    Ok(Edit {
        add_nodes: objects(args, nodes)?,
        update_nodes: objects(args, "update_nodes")?,
        remove_nodes: ids(args, "remove_nodes")?,
        add_edges: objects(args, edges)?,
        update_edges: objects(args, "update_edges")?,
        remove_edges: ids(args, "remove_edges")?,
        direction: Direction::parse(&text(args, "direction").unwrap_or_default())?,
    })
}

fn create(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let actor = store.current_actor();
    let conn = store.connection();
    db::in_write(&conn, || {
        let project = project_for(&conn, &required(args, "project")?)?;
        let mut edit = edit_from(args, "nodes", "edges")?;
        add_mermaid(args, HashSet::new(), &mut edit)?;
        prepare(store.path(), &conn, &project, &mut edit)?;
        let mut document = Document::default();
        let applied = super::apply(&mut document, &edit)?;
        let canvas = super::insert(&conn, &project.id, &required(args, "name")?, &document, &actor)?;
        written(&conn, &project, &canvas.id, &applied)
    })
}

pub(super) fn open(conn: &Connection, args: &Args) -> Result<(Canvas, Project), CoreError> {
    let (canvas, project) = find(conn, &required(args, "canvas")?)?;
    if canvas.archived_at.is_some() {
        let key = canvas_key(&project, &canvas);
        return Err(CoreError::invalid(format!(
            "{key} is archived. Restore it first (`openboard canvas-restore {key}`)."
        )));
    }
    Ok((canvas, project))
}

fn update(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let actor = store.current_actor();
    let conn = store.connection();
    db::in_write(&conn, || {
        let (canvas, project) = open(&conn, args)?;
        let mut edit = edit_from(args, "add_nodes", "add_edges")?;
        if args.contains_key("mermaid") {
            let document = super::document(&conn, &canvas.id)?;
            let taken = document.nodes.iter().map(|node| &node.id).chain(document.edges.iter().map(|edge| &edge.id));
            add_mermaid(args, taken.cloned().collect(), &mut edit)?;
        }
        let name = text(args, "name").map(|name| name.trim().to_string());
        if edit.is_empty() && name.is_none() {
            return Err(CoreError::invalid(
                "Nothing to change: give name, add_nodes, update_nodes, remove_nodes, add_edges, update_edges, remove_edges, or mermaid.",
            ));
        }
        if let Some(name) = name.filter(|name| *name != canvas.name) {
            let name = crate::model::required_text(&name, "A canvas's name")?;
            conn.execute(
                "UPDATE canvas SET name = ?2, updated_at = ?3 WHERE id = ?1",
                params![canvas.id, name, db::now_millis()],
            )?;
            let renamed = json!({ "rename": [canvas.name, name] });
            super::record(&conn, &canvas.id, &actor, "edit", &format!("Renamed to '{name}'"), vec![renamed])?;
        }
        prepare(store.path(), &conn, &project, &mut edit)?;
        let applied = super::edit(&conn, &canvas, &edit, &actor)?;
        written(&conn, &project, &canvas.id, &applied)
    })
}

fn duplicate(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let actor = store.current_actor();
    let conn = store.connection();
    db::in_write(&conn, || {
        let (canvas, project) = find(&conn, &required(args, "canvas")?)?;
        let name = text(args, "name").filter(|name| !name.trim().is_empty()).unwrap_or(format!("{} copy", canvas.name));
        let document = super::document(&conn, &canvas.id)?;
        let copy = super::insert(&conn, &project.id, &name, &document, &actor)?;
        Ok(canvas_json(&project, &copy))
    })
}

fn set_archived(store: &ProjectStore, args: &Args, archived: bool) -> Result<Value, CoreError> {
    let actor = store.current_actor();
    let conn = store.connection();
    db::in_write(&conn, || {
        let (canvas, project) = find(&conn, &required(args, "canvas")?)?;
        if canvas.archived_at.is_some() != archived {
            let now = db::now_millis();
            conn.execute(
                "UPDATE canvas SET archived_at = ?2, updated_at = ?3 WHERE id = ?1",
                params![canvas.id, archived.then_some(now), now],
            )?;
            let word = if archived { "Archived" } else { "Restored" };
            super::record(&conn, &canvas.id, &actor, "edit", word, vec![json!({ "archived": archived })])?;
        }
        written(&conn, &project, &canvas.id, &Applied::default())
    })
}

/// Deletes a canvas for good, with its comments and History, and the images no other canvas of the
/// project shows. For the command (`--yes`) and the app; agents archive.
fn delete(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    let conn = store.connection();
    let (key, project_id) = db::in_write(&conn, || {
        let (canvas, project) = find(&conn, &required(args, "canvas")?)?;
        conn.execute("DELETE FROM canvas WHERE id = ?1", [&canvas.id])?;
        Ok((canvas_key(&project, &canvas), project.id))
    })?;
    // Files go once the delete is saved; inside a batch that could still undo it, they stay.
    if conn.is_autocommit() {
        let mut used = HashSet::new();
        let mut statement =
            conn.prepare_cached("SELECT document FROM canvas WHERE project_id = ?1 AND document LIKE '%\"image\":%'")?;
        let documents = statement.query_map([&project_id], |row| row.get::<_, String>(0))?;
        for document in documents {
            let document: Document = serde_json::from_str(&document?).unwrap_or_default();
            used.extend(document.nodes.into_iter().map(|node| node.image).filter(|image| !image.is_empty()));
        }
        images::remove_unused(store.path(), &project_id, &used);
    }
    Ok(json!({ "deleted": key }))
}

// MARK: The command line

pub(crate) fn is_command(command: &str) -> bool {
    command == "canvases" || command == "canvas" || command.starts_with("canvas-")
}

/// Turns `openboard canvas-edit WEB-C1 --add-nodes @nodes.json` into a tool and its arguments, like
/// `agent::parse_command` does for work items. The inner `Err` is a refusal to explain (a delete
/// without `--yes`).
pub(crate) fn parse(
    command: &str,
    positional: &[String],
    options: &mut Args,
) -> Result<Result<&'static str, String>, CoreError> {
    let exactly = |count: usize, usage: &str| -> Result<(), CoreError> {
        match positional.get(count) {
            _ if positional.len() < count => Err(CoreError::invalid(format!("Usage: openboard {usage}"))),
            Some(extra) => Err(CoreError::invalid(format!("Unexpected '{extra}'. Usage: openboard {usage}"))),
            None => Ok(()),
        }
    };
    let tool = match command {
        "canvases" => {
            exactly(1, "canvases <PROJECT> [--archived]")?;
            options.insert("project".into(), json!(positional[0]));
            "list_canvases"
        }
        "canvas" => {
            exactly(1, "canvas <ID> [--outline | --history] [--group GROUP] [--kind KIND]")?;
            options.insert("canvas".into(), json!(positional[0]));
            "get_canvas"
        }
        "canvas-add" => {
            if positional.len() < 2 {
                return Err(CoreError::invalid(
                    "Usage: openboard canvas-add <PROJECT> <NAME> [--nodes JSON|@FILE] [--edges JSON|@FILE] [--mermaid TEXT|@FILE] [--direction right|down]",
                ));
            }
            options.insert("project".into(), json!(positional[0]));
            options.insert("name".into(), json!(positional[1..].join(" ")));
            "create_canvas"
        }
        "canvas-edit" => {
            exactly(
                1,
                "canvas-edit <ID> [--name …] [--add-nodes JSON|@FILE] [--update-nodes …] [--remove-nodes n1,n2] [--add-edges …] [--update-edges …] [--remove-edges e1] [--direction right|down]",
            )?;
            options.insert("canvas".into(), json!(positional[0]));
            "update_canvas"
        }
        "canvas-image" => {
            if positional.is_empty() || positional.len() > 2 {
                return Err(CoreError::invalid("Usage: openboard canvas-image <ID> [NODE]"));
            }
            options.insert("canvas".into(), json!(positional[0]));
            if let Some(node) = positional.get(1) {
                options.insert("node".into(), json!(node));
            }
            "get_canvas_image"
        }
        "canvas-duplicate" | "canvas-archive" | "canvas-restore" => {
            exactly(1, &format!("{command} <ID>"))?;
            options.insert("canvas".into(), json!(positional[0]));
            match command {
                "canvas-duplicate" => "duplicate_canvas",
                "canvas-archive" => "archive_canvas",
                _ => "restore_canvas",
            }
        }
        "canvas-handoff" => {
            exactly(1, "canvas-handoff <ID>")?;
            options.insert("canvas".into(), json!(positional[0]));
            "canvas_handoff"
        }
        "canvas-comments" => {
            exactly(1, "canvas-comments <ID> [--all]")?;
            options.insert("canvas".into(), json!(positional[0]));
            if let Some(all) = options.remove("all") {
                options.insert("resolved".into(), all);
            }
            "list_canvas_comments"
        }
        "canvas-comment" => {
            if positional.len() < 2 {
                return Err(CoreError::invalid(
                    "Usage: openboard canvas-comment <ID> <TEXT> [--on NODE | --x N --y N]",
                ));
            }
            options.insert("canvas".into(), json!(positional[0]));
            options.insert("text".into(), json!(positional[1..].join(" ")));
            "add_canvas_comment"
        }
        "canvas-resolve" => {
            exactly(2, "canvas-resolve <ID> <COMMENT> [--reply …] [--reopen]")?;
            options.insert("canvas".into(), json!(positional[0]));
            options.insert("comment".into(), json!(positional[1]));
            "resolve_canvas_comment"
        }
        "canvas-delete" => {
            exactly(1, "canvas-delete <ID> --yes")?;
            if options.remove("yes").is_none() {
                return Ok(Err(format!(
                    "Deleting {} can't be undone; canvas-archive keeps it. Run `openboard canvas-delete {} --yes` to confirm.",
                    positional[0], positional[0]
                )));
            }
            options.insert("canvas".into(), json!(positional[0]));
            "delete_canvas"
        }
        other => return Err(CoreError::invalid(format!("Unknown command '{other}'. Run `openboard help`."))),
    };
    Ok(Ok(tool))
}

#[cfg(test)]
mod tests {
    use std::sync::Arc;

    use super::*;
    use crate::agent;
    use crate::store::IN_MEMORY;

    fn store() -> Arc<ProjectStore> {
        let store = ProjectStore::open(IN_MEMORY.into()).unwrap();
        for (name, key) in [("Website", "WEB"), ("Reading", "READ")] {
            let project = store.create_project(name.into()).unwrap();
            store.update_project(Project { key: key.into(), ..project }).unwrap();
        }
        store.set_actor("claude");
        store
    }

    fn run(store: &Arc<ProjectStore>, tool: &str, args: Value) -> Result<Value, CoreError> {
        agent::call(store, tool, &args)
    }

    fn command(store: &Arc<ProjectStore>, line: &[&str]) -> Result<Value, CoreError> {
        let words: Vec<String> = line.iter().map(|word| word.to_string()).collect();
        match agent::parse_command(&words)? {
            agent::Command::Tool(tool, args) => agent::call(store, tool, &args),
            other => Err(CoreError::invalid(format!("{other:?}"))),
        }
    }

    fn flow(store: &Arc<ProjectStore>) -> Value {
        run(
            store,
            "create_canvas",
            json!({ "project": "WEB", "name": "Checkout flow",
                "nodes": [
                    { "id": "cart", "type": "shape", "text": "Cart" },
                    { "id": "pay", "type": "shape", "text": "Paid?", "shape": "diamond" },
                    { "id": "done", "type": "shape", "text": "Thank you" },
                ],
                "edges": [{ "from": "cart", "to": "pay" }, { "from": "pay", "to": "done", "label": "yes" }] }),
        )
        .unwrap()
    }

    #[test]
    fn a_canvas_is_made_placed_listed_for_its_project_and_read_back() {
        let store = store();
        let made = flow(&store);
        assert_eq!((&made["id"], &made["nodes"], &made["edges"]), (&json!("WEB-C1"), &json!(3), &json!(2)));
        assert_eq!(made["added_nodes"], json!(["cart", "pay", "done"]));
        assert_eq!(made["created_by"], "claude");
        let listed = run(&store, "list_canvases", json!({ "project": "WEB" })).unwrap();
        assert_eq!(listed.as_array().unwrap().len(), 1);
        assert_eq!(listed[0]["name"], "Checkout flow");
        assert!(listed[0].get("document").is_none() && listed[0].get("open_comments").is_none());
        assert_eq!(run(&store, "list_canvases", json!({ "project": "READ" })).unwrap(), json!([]));

        let read = run(&store, "get_canvas", json!({ "canvas": "web-c1" })).unwrap();
        let nodes = read["nodes"].as_array().unwrap();
        let rect = |node: &Value| {
            let number = |key: &str| node[key].as_i64().unwrap();
            (number("x"), number("y"), number("width"), number("height"))
        };
        for (index, a) in nodes.iter().enumerate() {
            for b in &nodes[index + 1..] {
                let ((ax, ay, aw, ah), (bx, by, bw, bh)) = (rect(a), rect(b));
                assert!(ax + aw <= bx || bx + bw <= ax || ay + ah <= by || by + bh <= ay, "{a} overlaps {b}");
            }
        }
        assert_eq!(read["edges"][1], json!({ "id": "e2", "fromNode": "pay", "toNode": "done", "label": "yes" }));
        // The same through the command, which also reads JSON from a file.
        let nodes_file = std::env::temp_dir().join(format!("openboard-canvas-{}.json", uuid::Uuid::new_v4()));
        std::fs::write(&nodes_file, r#"[{"type":"table","label":"users","rows":[["id","uuid"]]}]"#).unwrap();
        let from_file = format!("@{}", nodes_file.display());
        let second = command(&store, &["canvas-add", "READ", "ER", "diagram", "--nodes", &from_file]).unwrap();
        std::fs::remove_file(nodes_file).unwrap();
        assert_eq!(
            (&second["id"], &second["name"], &second["added_nodes"]),
            (&json!("READ-C1"), &json!("ER diagram"), &json!(["n1"]))
        );
        assert_eq!(command(&store, &["canvases", "READ"]).unwrap().as_array().unwrap().len(), 1);
        let by_command = command(&store, &["canvas", "READ-C1", "--kind", "table"]).unwrap();
        assert_eq!(by_command["nodes"][0]["rows"], json!([["id", "uuid"]]));
        assert_eq!(run(&store, "canvas_counts", json!({})).unwrap().as_object().unwrap().len(), 2);
    }

    #[test]
    fn a_refused_edit_saves_nothing_and_an_update_changes_one_node_with_history() {
        let store = store();
        flow(&store);
        let before = run(&store, "get_canvas", json!({ "canvas": "WEB-C1" })).unwrap();
        let error = run(
            &store,
            "update_canvas",
            json!({ "canvas": "WEB-C1", "add_nodes": [{ "id": "late", "type": "shape", "text": "Late" }],
                "add_edges": [{ "from": "late", "to": "ghost" }] }),
        )
        .unwrap_err()
        .to_string();
        assert!(error.contains("'ghost'") && error.contains("not a node"), "{error}");
        let after = run(&store, "get_canvas", json!({ "canvas": "WEB-C1" })).unwrap();
        assert_eq!(after, before, "the node of the refused call was not saved either");

        store.set_actor("codex");
        let changed =
            command(&store, &["canvas-edit", "WEB-C1", "--update-nodes", r#"[{"id":"pay","text":"Payment taken?"}]"#])
                .unwrap();
        assert!(changed.get("added_nodes").is_none());
        let now = run(&store, "get_canvas", json!({ "canvas": "WEB-C1" })).unwrap();
        for (old, new) in before["nodes"].as_array().unwrap().iter().zip(now["nodes"].as_array().unwrap()) {
            if old["id"] == "pay" {
                assert_eq!(new["text"], "Payment taken?");
                assert_eq!((&new["x"], &new["y"], &new["shape"]), (&old["x"], &old["y"], &old["shape"]));
            } else {
                assert_eq!(old, new);
            }
        }
        let history = command(&store, &["canvas", "WEB-C1", "--history"]).unwrap();
        let entries = history["history"].as_array().unwrap();
        assert_eq!(entries.len(), 2);
        assert_eq!((&entries[0]["actor"], &entries[0]["summary"]), (&json!("codex"), &json!("Changed pay (text)")));
        assert_eq!(entries[0]["ops"][0]["was"], json!({ "text": "Paid?" }));
        assert_eq!(
            (&entries[1]["actor"], &entries[1]["summary"]),
            (&json!("claude"), &json!("Created with 3 nodes and 2 arrows"))
        );
        assert_eq!(history["nodes"], 3, "a count, not the nodes");
        // Without `full`, an agent gets the lines and not the operations.
        let brief = run(&store, "get_canvas", json!({ "canvas": "WEB-C1", "view": "history" })).unwrap();
        assert!(brief["history"][0].get("ops").is_none());
        let error = run(&store, "update_canvas", json!({ "canvas": "WEB-C1" })).unwrap_err().to_string();
        assert!(error.contains("Nothing to change"), "{error}");
        let error = run(&store, "update_canvas", json!({ "canvas": "WEB-C9", "name": "x" })).unwrap_err().to_string();
        assert!(error.contains("No canvas WEB-C9"), "{error}");
        let error = run(&store, "update_canvas", json!({ "canvas": "WEB-C1", "colour": "x" })).unwrap_err().to_string();
        assert!(error.contains("update_canvas has no argument 'colour'") && error.contains("add_nodes"), "{error}");
    }

    #[test]
    fn a_hundred_moves_of_one_node_are_one_small_history_entry() {
        let store = store();
        flow(&store);
        let size = |sql: &str| store.connection().query_row(sql, [], |row| row.get::<_, i64>(0)).unwrap();
        let before = (
            size("SELECT COUNT(*) FROM canvas_change"),
            size("SELECT COALESCE(SUM(LENGTH(ops) + LENGTH(summary)), 0) FROM canvas_change"),
        );
        for step in 1..=100 {
            run(
                &store,
                "update_canvas",
                json!({ "canvas": "WEB-C1", "update_nodes": [{ "id": "cart", "x": step * 7, "y": -step }] }),
            )
            .unwrap();
        }
        let after = (
            size("SELECT COUNT(*) FROM canvas_change"),
            size("SELECT SUM(LENGTH(ops) + LENGTH(summary)) FROM canvas_change"),
        );
        assert_eq!(after.0 - before.0, 1, "one entry for the hundred moves");
        assert!(after.1 - before.1 < 200, "{} bytes", after.1 - before.1);
        let history =
            run(&store, "get_canvas", json!({ "canvas": "WEB-C1", "view": "history", "full": true })).unwrap();
        assert_eq!(history["history"][0]["summary"], "Moved cart");
        assert_eq!(history["history"][0]["ops"][0]["set"], json!({ "x": 700, "y": -100 }));
        // Another actor's move is its own entry, and so is an edit that isn't a move.
        store.set_actor("codex");
        run(&store, "update_canvas", json!({ "canvas": "WEB-C1", "update_nodes": [{ "id": "cart", "x": 0 }] }))
            .unwrap();
        run(&store, "update_canvas", json!({ "canvas": "WEB-C1", "update_nodes": [{ "id": "cart", "color": "red" }] }))
            .unwrap();
        run(&store, "update_canvas", json!({ "canvas": "WEB-C1", "update_nodes": [{ "id": "cart", "x": 5 }] }))
            .unwrap();
        assert_eq!(size("SELECT COUNT(*) FROM canvas_change") - after.0, 3);
        // No history grows from reading.
        let stored = size("SELECT SUM(LENGTH(document)) FROM canvas");
        run(&store, "get_canvas", json!({ "canvas": "WEB-C1" })).unwrap();
        run(&store, "get_canvas", json!({ "canvas": "WEB-C1", "view": "outline" })).unwrap();
        assert_eq!(
            (size("SELECT COUNT(*) FROM canvas_change") - after.0, size("SELECT SUM(LENGTH(document)) FROM canvas")),
            (3, stored)
        );
    }

    fn big(store: &Arc<ProjectStore>, count: usize) -> Value {
        // A realistic large board: ten groups of steps, each step with a short label and a color on
        // some, joined in chains with labels on a third of the arrows.
        let mut nodes: Vec<Value> = (0..10)
            .map(|group| json!({ "id": format!("g{group}"), "type": "group", "label": format!("Stage {group}") }))
            .collect();
        let mut edges = Vec::new();
        for index in 0..count - 10 {
            let mut node = json!({ "type": "shape", "text": format!("Step {index}: check the order"), "group": format!("g{}", index % 10) });
            if index % 4 == 0 {
                node["shape"] = json!("diamond");
                node["color"] = json!("orange");
            }
            nodes.push(node);
            if index >= 10 {
                let mut edge = json!({ "from": format!("n{}", index - 9), "to": format!("n{}", index + 1) });
                if index % 3 == 0 {
                    edge["label"] = json!("on success");
                }
                edges.push(edge);
            }
        }
        run(store, "create_canvas", json!({ "project": "WEB", "name": "Big", "nodes": nodes, "edges": edges })).unwrap()
    }

    #[test]
    fn two_hundred_nodes_are_small_in_the_store_and_smaller_as_an_outline() {
        let store = store();
        let made = big(&store, 200);
        assert_eq!(made["nodes"], 200);
        let stored: i64 =
            store.connection().query_row("SELECT LENGTH(document) FROM canvas", [], |row| row.get(0)).unwrap();
        assert!(stored < 100 * 1024, "{stored} bytes in the store");
        let message = json!({ "jsonrpc": "2.0", "id": 1, "method": "tools/call",
            "params": { "name": "get_canvas", "arguments": { "canvas": "WEB-C1", "view": "outline" } } });
        let answer = agent::handle_mcp(&store, &message).unwrap();
        let outline = answer["result"]["content"][0]["text"].as_str().unwrap();
        assert!(answer.to_string().len() < 10 * 1024, "{} bytes over MCP", answer.to_string().len());
        let outline: Value = serde_json::from_str(outline).unwrap();
        let outline = &outline["outline"];
        let stage = outline["groups"]["g3"]["shape"].as_str().unwrap();
        assert_eq!(stage.lines().count(), 19);
        assert_eq!(
            outline["groups"]["g0"]["shape"].as_str().unwrap().lines().next(),
            Some("n1 Step 0: check the order")
        );
        assert_eq!(outline["groups"]["g3"]["label"], "Stage 3");
        let arrows: Vec<&str> = outline["arrows"].as_str().unwrap().lines().collect();
        assert!(arrows.contains(&"n3>n13: on success"), "a labeled arrow has its own line");
        assert!(arrows.iter().any(|line| line.matches('>').count() > 1), "arrows that follow each other share a line");
        assert_eq!(arrows.iter().map(|line| line.matches('>').count()).sum::<usize>(), 180);
        // One group: only its nodes, and the arrows among them.
        let group = run(&store, "get_canvas", json!({ "canvas": "WEB-C1", "group": "g3" })).unwrap();
        let nodes = group["nodes"].as_array().unwrap();
        assert_eq!(nodes.len(), 20);
        assert!(nodes.iter().all(|node| node["id"] == "g3" || node["group"] == "g3"));
        assert_eq!(group["edges"].as_array().unwrap().len(), 18);
        let error = run(&store, "get_canvas", json!({ "canvas": "WEB-C1", "group": "n1" })).unwrap_err().to_string();
        assert!(error.contains("No group 'n1'") && error.contains("g0"), "{error}");
        // Nothing the canvas placed overlaps inside a group.
        for a in nodes.iter().filter(|node| node["id"] != "g3") {
            for b in nodes.iter().filter(|node| node["id"] != "g3" && node["id"] != a["id"]) {
                let n = |node: &Value, key: &str| node[key].as_i64().unwrap();
                assert!(
                    n(a, "x") + n(a, "width") <= n(b, "x")
                        || n(b, "x") + n(b, "width") <= n(a, "x")
                        || n(a, "y") + n(a, "height") <= n(b, "y")
                        || n(b, "y") + n(b, "height") <= n(a, "y"),
                    "{a} overlaps {b}"
                );
            }
        }
    }

    #[test]
    fn images_are_checked_stored_once_per_project_and_go_with_the_last_canvas() {
        use crate::attachments::tests::{PNG, file, scratch};
        let (folder, path) = scratch("canvas-tools");
        let store = ProjectStore::open(path.clone()).unwrap();
        let project = store.create_project("Website".into()).unwrap();
        let project = store.update_project(Project { key: "WEB".into(), ..project }).unwrap();
        let png = file(&folder, "shot.png", PNG);
        let fake = file(&folder, "notes.png", b"only text, renamed");
        let image = |source: &str| json!([{ "id": "shot", "type": "image", "file": source, "label": "Before" }]);
        let made =
            run(&store, "create_canvas", json!({ "project": "WEB", "name": "One", "nodes": image(&png) })).unwrap();
        assert_eq!(made["id"], "WEB-C1");
        let error = run(&store, "create_canvas", json!({ "project": "WEB", "name": "Bad", "nodes": image(&fake) }))
            .unwrap_err()
            .to_string();
        assert!(error.contains("not a PNG, JPEG, WebP, or GIF"), "{error}");
        assert_eq!(run(&store, "list_canvases", json!({ "project": "WEB" })).unwrap().as_array().unwrap().len(), 1);
        run(&store, "create_canvas", json!({ "project": "WEB", "name": "Two", "nodes": image(&png) })).unwrap();
        let read = run(&store, "get_canvas", json!({ "canvas": "WEB-C2" })).unwrap();
        let stored = std::path::PathBuf::from(read["image_folder"].as_str().unwrap());
        assert_eq!(std::fs::read_dir(&stored).unwrap().count(), 1, "the same picture twice is one file");
        let name = read["nodes"][0]["image"].as_str().unwrap().to_string();
        assert!(read["nodes"][0].get("file").is_none() && name.ends_with(".png"));
        let (about, bytes) = image_of(&store, "WEB-C2");
        assert_eq!((bytes.as_slice(), about["media_type"].as_str().unwrap()), (PNG, "image/png"));
        // Over MCP the picture itself comes back.
        let message = json!({ "jsonrpc": "2.0", "id": 1, "method": "tools/call",
            "params": { "name": "get_canvas_image", "arguments": { "canvas": "WEB-C2", "node": "shot" } } });
        let answer = agent::handle_mcp(&store, &message).unwrap();
        assert_eq!(answer["result"]["content"][0]["type"], "image");
        // Deleting one canvas keeps the file the other shows; deleting the last removes it.
        assert!(matches!(
            agent::parse_command(&["canvas-delete".to_string(), "WEB-C1".to_string()]).unwrap(),
            agent::Command::Refused(_)
        ));
        command(&store, &["canvas-delete", "WEB-C1", "--yes"]).unwrap();
        assert!(stored.join(&name).is_file());
        command(&store, &["canvas-delete", "WEB-C2", "--yes"]).unwrap();
        assert!(!stored.join(&name).exists());
        // A project's delete takes its canvases along.
        run(&store, "create_canvas", json!({ "project": "WEB", "name": "Three" })).unwrap();
        store.delete_project(project.id).unwrap();
        let left: i64 = store.connection().query_row("SELECT COUNT(*) FROM canvas", [], |row| row.get(0)).unwrap();
        assert_eq!(left, 0);
        drop(store);
        std::fs::remove_dir_all(folder).unwrap();
    }

    fn image_of(store: &Arc<ProjectStore>, canvas: &str) -> (Value, Vec<u8>) {
        image(store, json!({ "canvas": canvas }).as_object().unwrap()).unwrap()
    }

    #[test]
    fn task_nodes_show_the_work_item_as_it_is_now() {
        let store = store();
        run(&store, "create_task", json!({ "project": "WEB", "title": "Build the cart" })).unwrap();
        let made = run(
            &store,
            "create_canvas",
            json!({ "project": "WEB", "name": "Plan", "nodes": [{ "type": "task", "task": "WEB-1" }] }),
        )
        .unwrap();
        let read = run(&store, "get_canvas", json!({ "canvas": made["id"] })).unwrap();
        let node = &read["nodes"][0];
        assert_eq!(
            (&node["task"], &node["title"], &node["status"]),
            (&json!("WEB-1"), &json!("Build the cart"), &json!("todo"))
        );
        run(&store, "update_task", json!({ "id": "WEB-1", "title": "Build the basket", "status": "doing" })).unwrap();
        let read = run(&store, "get_canvas", json!({ "canvas": "WEB-C1" })).unwrap();
        assert_eq!(
            (&read["nodes"][0]["title"], &read["nodes"][0]["status"]),
            (&json!("Build the basket"), &json!("doing"))
        );
        let outline = run(&store, "get_canvas", json!({ "canvas": "WEB-C1", "view": "outline" })).unwrap();
        assert_eq!(outline["outline"]["task"], "n1 WEB-1 Build the basket");
        // A node as it was read goes back in as it is.
        let copied = read["nodes"][0].clone();
        run(&store, "create_canvas", json!({ "project": "WEB", "name": "Copy", "nodes": [copied] })).unwrap();
        let error = run(
            &store,
            "update_canvas",
            json!({ "canvas": "WEB-C1", "add_nodes": [{ "type": "task", "task": "WEB-99" }] }),
        )
        .unwrap_err()
        .to_string();
        assert!(error.contains("No work item 'WEB-99'"), "{error}");
    }

    #[test]
    fn canvases_archive_restore_duplicate_rename_and_are_found_by_their_words() {
        let store = store();
        flow(&store);
        let copy = run(&store, "duplicate_canvas", json!({ "canvas": "WEB-C1" })).unwrap();
        assert_eq!(
            (&copy["id"], &copy["name"], &copy["nodes"]),
            (&json!("WEB-C2"), &json!("Checkout flow copy"), &json!(3))
        );
        run(&store, "update_canvas", json!({ "canvas": "WEB-C2", "name": "Checkout, second try" })).unwrap();
        let found = run(&store, "search_canvases", json!({ "query": "thank CHECKOUT" })).unwrap();
        assert_eq!(found.as_array().unwrap().len(), 2);
        assert_eq!(found[0]["project"], "WEB");
        assert_eq!(run(&store, "search_canvases", json!({ "query": "second" })).unwrap()[0]["id"], "WEB-C2");
        assert_eq!(run(&store, "search_canvases", json!({ "query": "fromNode" })).unwrap(), json!([]));

        let archived = run(&store, "archive_canvas", json!({ "canvas": "WEB-C1" })).unwrap();
        assert_eq!(archived["archived"], true);
        let names = |archived: bool| -> Vec<String> {
            run(&store, "list_canvases", json!({ "project": "WEB", "archived": archived }))
                .unwrap()
                .as_array()
                .unwrap()
                .iter()
                .map(|canvas| canvas["id"].as_str().unwrap().to_string())
                .collect()
        };
        assert_eq!((names(false), names(true)), (vec!["WEB-C2".to_string()], vec!["WEB-C1".to_string()]));
        assert_eq!(run(&store, "search_canvases", json!({ "query": "thank" })).unwrap().as_array().unwrap().len(), 1);
        let error = run(&store, "update_canvas", json!({ "canvas": "WEB-C1", "name": "x" })).unwrap_err().to_string();
        assert!(error.contains("is archived"), "{error}");
        command(&store, &["canvas-restore", "WEB-C1"]).unwrap();
        assert_eq!(names(false), ["WEB-C1", "WEB-C2"]);
        let history = run(&store, "get_canvas", json!({ "canvas": "WEB-C1", "view": "history" })).unwrap();
        let lines: Vec<&str> =
            history["history"].as_array().unwrap().iter().map(|entry| entry["summary"].as_str().unwrap()).collect();
        assert_eq!(lines, ["Restored", "Archived", "Created with 3 nodes and 2 arrows"]);
    }

    #[test]
    fn canvases_travel_in_the_export_file_and_an_older_file_has_none() {
        let store = store();
        flow(&store);
        run(&store, "create_task", json!({ "project": "WEB", "title": "Build the cart" })).unwrap();
        run(&store, "update_canvas", json!({ "canvas": "WEB-C1", "add_nodes": [{ "type": "task", "task": "WEB-1" }] }))
            .unwrap();
        run(&store, "create_canvas", json!({ "project": "READ", "name": "Books" })).unwrap();
        run(&store, "archive_canvas", json!({ "canvas": "READ-C1" })).unwrap();
        let exported = store.export_json().unwrap();
        let file: Value = serde_json::from_str(&exported).unwrap();
        assert_eq!((&file["version"], file["canvases"].as_array().unwrap().len()), (&json!(17), 2));
        // The file lists canvases by project id, which is random: find ours by name.
        let flow_at =
            file["canvases"].as_array().unwrap().iter().position(|canvas| canvas["name"] == "Checkout flow").unwrap();
        assert_eq!(
            file["canvases"][flow_at]["document"]["nodes"][0]["type"], "shape",
            "the document is JSON, not text"
        );

        let copy = ProjectStore::open(IN_MEMORY.into()).unwrap();
        copy.import_json(exported.clone(), crate::ImportMode::Replace).unwrap();
        let original = run(&store, "get_canvas", json!({ "canvas": "WEB-C1" })).unwrap();
        assert_eq!(run(&copy, "get_canvas", json!({ "canvas": "WEB-C1" })).unwrap(), original);
        assert_eq!(original["nodes"][3]["title"], "Build the cart");
        assert_eq!(
            run(&copy, "list_canvases", json!({ "project": "READ", "archived": true })).unwrap()[0]["name"],
            "Books"
        );
        // Importing again overwrites by id: still one canvas in WEB. One project alone exports its own.
        copy.import_json(exported.clone(), crate::ImportMode::Merge).unwrap();
        assert_eq!(run(&copy, "list_canvases", json!({ "project": "WEB" })).unwrap().as_array().unwrap().len(), 1);
        let web = store.projects(false).unwrap().into_iter().find(|project| project.key == "WEB").unwrap();
        let one: Value = serde_json::from_str(&store.export_project_json(web.id).unwrap()).unwrap();
        assert_eq!(one["canvases"].as_array().unwrap().len(), 1);

        // A file from before canvases imports, and brings none.
        let mut older = file.clone();
        older["version"] = json!(16);
        older.as_object_mut().unwrap().remove("canvases");
        let old = ProjectStore::open(IN_MEMORY.into()).unwrap();
        old.import_json(older.to_string(), crate::ImportMode::Replace).unwrap();
        assert_eq!(run(&old, "list_canvases", json!({ "project": "WEB" })).unwrap(), json!([]));
        // A file with a canvas that breaks the rules is refused whole.
        let mut broken = file.clone();
        broken["canvases"][flow_at]["document"]["edges"][0]["toNode"] = json!("nowhere");
        let error = old.import_json(broken.to_string(), crate::ImportMode::Merge).unwrap_err().to_string();
        assert!(error.contains("Canvas 'Checkout flow'") && error.contains("'nowhere'"), "{error}");
    }

    #[test]
    fn the_app_makes_the_same_calls_through_the_bridge() {
        let store = store();
        let web = store.projects(false).unwrap().into_iter().find(|project| project.key == "WEB").unwrap();
        let call = |tool: &str, args: Value| crate::ffi::call(&store, "canvas", &json!({ "tool": tool, "args": args }));
        let made = call("create_canvas", json!({ "project": web.id, "name": "From the app" }));
        assert_eq!(made["ok"]["id"], "WEB-C1");
        assert_eq!(call("canvas_counts", json!({}))["ok"][&web.id], json!({ "canvases": 1, "open_comments": 0 }));
        assert_eq!(call("update_canvas", json!({ "canvas": "WEB-C1" }))["error"]["kind"], "invalid_input");
        assert_eq!(call("delete_task", json!({ "id": "WEB-1" }))["error"]["kind"], "bad_call");
        assert_eq!(call("delete_canvas", json!({ "canvas": "WEB-C1" }))["ok"]["deleted"], "WEB-C1");
    }

    #[test]
    fn every_canvas_tool_is_listed_refuses_what_it_does_not_take_and_names_what_is_missing() {
        let store = store();
        let listed = agent::handle_mcp(&store, &json!({ "jsonrpc": "2.0", "id": 1, "method": "tools/list" })).unwrap();
        let names: Vec<&str> =
            listed["result"]["tools"].as_array().unwrap().iter().map(|tool| tool["name"].as_str().unwrap()).collect();
        for tool in TOOLS {
            assert!(names.contains(&tool.name), "{} is not listed", tool.name);
            assert!(agent::guide().contains(tool.name), "the guide doesn't name {}", tool.name);
        }
        assert!(!names.contains(&"delete_canvas"), "deleting is for the command only");
        for name in TOOLS.iter().map(|tool| tool.name).chain(COMMAND_ARGUMENTS.iter().map(|(name, _)| *name)) {
            let error = run(&store, name, json!({ "no_such_argument": 1 })).unwrap_err().to_string();
            assert!(error.contains(&format!("{name} has no argument 'no_such_argument'")), "{name}: {error}");
        }
        let message = json!({ "jsonrpc": "2.0", "id": 1, "method": "tools/call",
            "params": { "name": "create_canvas", "arguments": { "project": "WEB" } } });
        let answer = agent::handle_mcp(&store, &message).unwrap();
        assert_eq!(answer["result"]["isError"], true);
        assert_eq!(answer["result"]["content"][0]["text"], "'name' is required.");
        let error = command(&store, &["canvas-edit", "WEB-C1", "--colour", "x"]).unwrap_err().to_string();
        assert!(error.contains("has no --colour"), "{error}");
    }

    #[test]
    fn comments_come_with_what_they_are_on_are_resolved_with_a_reply_and_counted() {
        let store = store();
        flow(&store);
        let web = store.projects(false).unwrap().into_iter().find(|project| project.key == "WEB").unwrap();
        // The person writes in the app (no actor), on a node, on an arrow, on a spot, and on the canvas.
        store.set_actor("");
        let first = run(
            &store,
            "add_canvas_comment",
            json!({ "canvas": "WEB-C1", "text": " Ask for the address first ", "on": "pay" }),
        )
        .unwrap();
        assert_eq!(
            (&first["id"], &first["text"], &first["author"]),
            (&json!(1), &json!("Ask for the address first"), &json!(""))
        );
        assert_eq!(first["node"]["text"], "Paid?");
        run(&store, "add_canvas_comment", json!({ "canvas": "WEB-C1", "text": "Say what 'yes' means", "on": "e2" }))
            .unwrap();
        command(
            &store,
            &["canvas-comment", "WEB-C1", "Something", "is", "missing", "here", "--x", "400", "--y", "-20.4"],
        )
        .unwrap();
        run(&store, "add_canvas_comment", json!({ "canvas": "WEB-C1", "text": "Too wide" })).unwrap();
        for (args, says) in [
            (json!({ "canvas": "WEB-C1", "text": "x", "on": "nowhere" }), "WEB-C1 has no node or arrow 'nowhere'"),
            (json!({ "canvas": "WEB-C1", "text": "x", "x": 5 }), "takes both 'x' and 'y'"),
            (json!({ "canvas": "WEB-C1", "text": "  " }), "'text' is required"),
            (json!({ "canvas": "WEB-C1", "text": "x".repeat(4_001) }), "4000 characters at most"),
            (json!({ "canvas": "WEB-C9", "text": "x" }), "No canvas WEB-C9"),
        ] {
            let error = run(&store, "add_canvas_comment", args).unwrap_err().to_string();
            assert!(error.contains(says), "{error}");
        }

        // The agent reads the open ones in one call, each with what it is on.
        store.set_actor("codex");
        let open = command(&store, &["canvas-comments", "WEB-C1"]).unwrap();
        assert_eq!((&open["canvas"], &open["name"]), (&json!("WEB-C1"), &json!("Checkout flow")));
        let comments = open["comments"].as_array().unwrap();
        assert_eq!(comments.len(), 4);
        assert_eq!((&comments[0]["on"], &comments[0]["node"]["shape"]), (&json!("pay"), &json!("diamond")));
        assert_eq!((&comments[1]["arrow"]["fromNode"], &comments[1]["arrow"]["label"]), (&json!("pay"), &json!("yes")));
        assert_eq!(
            (&comments[2]["x"], &comments[2]["y"], &comments[2]["text"]),
            (&json!(400), &json!(-20), &json!("Something is missing here"))
        );
        assert!(comments[3].get("on").is_none() && comments[3].get("x").is_none());
        assert_eq!(run(&store, "list_canvases", json!({ "project": "WEB" })).unwrap()[0]["open_comments"], 4);
        assert_eq!(run(&store, "canvas_counts", json!({})).unwrap()[&web.id]["open_comments"], 4);

        // It changes the canvas and resolves the comment with a line of reply. The canvas's History
        // has the change, not the comments.
        run(&store, "update_canvas", json!({ "canvas": "WEB-C1", "remove_nodes": ["pay"] })).unwrap();
        let resolved = command(&store, &["canvas-resolve", "WEB-C1", "1", "--reply", "Took the step out"]).unwrap();
        assert_eq!(
            (&resolved["resolved"], &resolved["resolved_by"], &resolved["reply"], &resolved["gone"]),
            (&json!(true), &json!("codex"), &json!("Took the step out"), &json!(true))
        );
        let open = run(&store, "list_canvas_comments", json!({ "canvas": "WEB-C1" })).unwrap();
        assert_eq!(open["comments"].as_array().unwrap().len(), 3);
        // The arrow went with its node: its comment says so.
        assert_eq!(open["comments"][0]["gone"], true);
        let all = command(&store, &["canvas-comments", "WEB-C1", "--all"]).unwrap();
        assert_eq!(all["comments"].as_array().unwrap().len(), 4);
        assert_eq!(run(&store, "canvas_counts", json!({})).unwrap()[&web.id]["open_comments"], 3);
        let history = run(&store, "get_canvas", json!({ "canvas": "WEB-C1", "view": "history" })).unwrap();
        assert_eq!(history["history"].as_array().unwrap().len(), 2);

        // Reopened, the reply stays; resolving again without one keeps it.
        let reopened =
            run(&store, "resolve_canvas_comment", json!({ "canvas": "WEB-C1", "comment": 1, "reopen": true })).unwrap();
        assert!(reopened.get("resolved").is_none());
        assert_eq!(reopened["reply"], "Took the step out");
        let again = run(&store, "resolve_canvas_comment", json!({ "canvas": "WEB-C1", "comment": "1" })).unwrap();
        assert_eq!((&again["resolved"], &again["reply"]), (&json!(true), &json!("Took the step out")));
        let error = run(&store, "resolve_canvas_comment", json!({ "canvas": "WEB-C1", "comment": 99 })).unwrap_err();
        assert!(error.to_string().contains("WEB-C1 has no comment 99"), "{error}");
        let error = run(&store, "resolve_canvas_comment", json!({ "canvas": "WEB-C1" })).unwrap_err();
        assert!(error.to_string().contains("'comment' is required"), "{error}");

        // Comments travel in the export file, resolved or not, and go with their canvas.
        let copy = ProjectStore::open(IN_MEMORY.into()).unwrap();
        copy.import_json(store.export_json().unwrap(), crate::ImportMode::Replace).unwrap();
        let there = run(&copy, "list_canvas_comments", json!({ "canvas": "WEB-C1", "resolved": true })).unwrap();
        let texts = |answer: &Value| -> Vec<Value> {
            answer["comments"]
                .as_array()
                .unwrap()
                .iter()
                .map(|comment| json!([comment["text"], comment["resolved_by"], comment["reply"], comment["on"]]))
                .collect()
        };
        assert_eq!(
            texts(&there),
            texts(&all)
                .iter()
                .enumerate()
                .map(|(index, comment)| {
                    // Only the first is resolved now; `all` was read before it was reopened and resolved again.
                    if index == 0 {
                        json!(["Ask for the address first", "codex", "Took the step out", "pay"])
                    } else {
                        comment.clone()
                    }
                })
                .collect::<Vec<_>>()
        );
        run(&store, "delete_canvas", json!({ "canvas": "WEB-C1" })).unwrap();
        let left: i64 =
            store.connection().query_row("SELECT COUNT(*) FROM canvas_comment", [], |row| row.get(0)).unwrap();
        assert_eq!(left, 0);
    }

    #[test]
    fn mermaid_is_taken_in_as_nodes_and_the_hand_off_gives_the_canvas_back_as_text() {
        let store = store();
        run(&store, "create_task", json!({ "project": "WEB", "title": "Build the cart" })).unwrap();
        let flowchart = "flowchart LR\n  cart[Cart] --> pay{Paid?}\n  pay -->|yes| done((Thank \"you\"))\n  subgraph ship [Shipping]\n    pack[Pack]\n  end\n  done --> pack";
        let made = command(&store, &["canvas-add", "WEB", "Checkout", "--mermaid", flowchart]).unwrap();
        assert_eq!((&made["nodes"], &made["edges"]), (&json!(6), &json!(3)));
        assert_eq!(made["added_nodes"], json!(["m1", "cart", "pay", "done", "ship", "pack"]));
        let read = run(&store, "get_canvas", json!({ "canvas": "WEB-C1" })).unwrap();
        let nodes = read["nodes"].as_array().unwrap();
        let of = |id: &str| nodes.iter().find(|node| node["id"] == id).unwrap();
        assert_eq!(
            (&of("pay")["shape"], &of("done")["shape"], &of("pack")["group"]),
            (&json!("diamond"), &json!("ellipse"), &json!("ship"))
        );
        assert_eq!(
            (&of("ship")["type"], &of("ship")["label"], &of("ship")["group"]),
            (&json!("group"), &json!("Shipping"), &json!("m1"))
        );
        // Placed along the arrows, left to right as the flowchart says, with nothing on top of another.
        let x = |id: &str| of(id)["x"].as_i64().unwrap();
        assert!(x("cart") < x("pay") && x("pay") < x("done") && x("done") < x("pack"));
        let boxes: Vec<(i64, i64, i64, i64)> = nodes
            .iter()
            .filter(|node| node["type"] != "group")
            .map(|node| {
                (
                    node["x"].as_i64().unwrap(),
                    node["y"].as_i64().unwrap(),
                    node["width"].as_i64().unwrap(),
                    node["height"].as_i64().unwrap(),
                )
            })
            .collect();
        for (index, a) in boxes.iter().enumerate() {
            for b in &boxes[index + 1..] {
                assert!(
                    a.0 + a.2 <= b.0 || b.0 + b.2 <= a.0 || a.1 + a.3 <= b.1 || b.1 + b.3 <= a.1,
                    "{a:?} overlaps {b:?}"
                );
            }
        }
        // The group it made holds the nodes and keeps the source.
        let holder = of("m1");
        assert!(
            holder["x"].as_i64().unwrap() <= x("cart")
                && holder["mermaid"].as_str().unwrap().starts_with("flowchart LR\ncart[Cart]")
        );

        // An ER diagram joins it in the same call as a work item node.
        let er = "erDiagram\n  users ||--o{ orders : places\n  users {\n    uuid id PK\n    text email\n  }";
        let added = run(
            &store,
            "update_canvas",
            json!({ "canvas": "WEB-C1", "mermaid": er, "add_nodes": [{ "id": "t", "type": "task", "task": "WEB-1" }] }),
        )
        .unwrap();
        assert_eq!(added["added_nodes"], json!(["m2", "users", "orders", "t"]));
        // Another kind is refused with those read, and nothing of the call is saved.
        let error = run(
            &store,
            "update_canvas",
            json!({ "canvas": "WEB-C1", "mermaid": "pie\n  \"a\": 1", "add_nodes": [{ "type": "text", "text": "x" }] }),
        )
        .unwrap_err()
        .to_string();
        assert_eq!(error, "Mermaid 'pie' is not read. Kinds read: flowchart (or graph) and erDiagram.");
        assert_eq!(run(&store, "list_canvases", json!({ "project": "WEB" })).unwrap()[0]["nodes"], 10);
        assert_eq!(run(&store, "is_mermaid", json!({ "text": er })).unwrap(), json!(true));
        assert_eq!(run(&store, "is_mermaid", json!({ "text": "Just a note" })).unwrap(), json!(false));

        store.set_actor("");
        run(
            &store,
            "add_canvas_comment",
            json!({ "canvas": "WEB-C1", "text": "Ask for the\naddress first", "on": "pay" }),
        )
        .unwrap();
        run(&store, "add_canvas_comment", json!({ "canvas": "WEB-C1", "text": "Resolved already" })).unwrap();
        run(&store, "resolve_canvas_comment", json!({ "canvas": "WEB-C1", "comment": 2 })).unwrap();
        let handoff = command(&store, &["canvas-handoff", "WEB-C1"]).unwrap();
        assert_eq!((&handoff["canvas"], &handoff["name"]), (&json!("WEB-C1"), &json!("Checkout")));
        let text = handoff["handoff"].as_str().unwrap();
        for part in [
            "# Checkout (WEB-C1)\n\n## Outline\n\n- `m1` group: Flowchart\n  - `cart` shape: Cart\n",
            "    - `pack` shape: Pack\n",
            "  - `users` table: users (2 rows)\n",
            "- `t` task: WEB-1 Build the cart\n",
            "## Tables\n\n### users (`users`)\n\n| column | type | key |\n|---|---|---|\n| id | uuid | yes |\n| email | text |  |\n",
            "### Relations\n\n- users -> orders: 1 places 0..n\n",
            "## Flows\n\n```mermaid\nflowchart LR\n  subgraph m1[\"Flowchart\"]\n    cart[\"Cart\"]\n    pay{\"Paid?\"}\n    done((\"Thank #quot;you#quot;\"))\n    subgraph ship[\"Shipping\"]\n      pack[\"Pack\"]\n    end\n  end\n",
            "  t[\"WEB-1 Build the cart\"]\n",
            "  cart --> pay\n  pay -->|\"yes\"| done\n  done --> pack\n```\n",
            "## Mermaid `m1` was made from\n\nThe canvas may have changed since.\n\n```mermaid\nflowchart LR\ncart[Cart] --> pay{Paid?}\n",
            "## Open comments\n\n- #1 on `pay` (Paid?), by the owner: Ask for the address first\n",
            "## Work items\n\n- WEB-1 Build the cart (",
        ] {
            assert!(text.contains(part), "the hand-off lacks:\n{part}\nin:\n{text}");
        }
        assert!(
            !text.contains("Resolved already") && !text.contains("users -->") && !text.contains("subgraph m2"),
            "{text}"
        );

        // What the hand-off writes as a flowchart is Mermaid that can be taken in again, under other ids.
        let flow = text.split("```mermaid\n").nth(1).unwrap().split("```").next().unwrap();
        let again = run(&store, "update_canvas", json!({ "canvas": "WEB-C1", "mermaid": flow })).unwrap();
        let ids = again["added_nodes"].as_array().unwrap();
        assert!(
            ids.contains(&json!("m3")) && ids.contains(&json!("cart_1")) && ids.contains(&json!("ship_1")),
            "{ids:?}"
        );
        let read = run(&store, "get_canvas", json!({ "canvas": "WEB-C1" })).unwrap();
        let copy = read["nodes"].as_array().unwrap().iter().find(|node| node["id"] == "done_1").unwrap();
        assert_eq!((&copy["text"], &copy["shape"]), (&json!("Thank \"you\""), &json!("ellipse")));
    }
}
