//! Canvases: boards of nodes and arrows, any number per project.
//!
//! A canvas is one row: its name, and its document as compact JSON in the open JSON Canvas shape
//! (`nodes` with `id, type, x, y, width, height`; `edges` with `fromNode, toNode, fromSide, toSide,
//! label`), with our node kinds in place of JSON Canvas's `file` and `link`. The list reads the
//! row's own counts and never a document.
//!
//! A canvas is changed by operations ([`Edit`]): the nodes and arrows to add, change, and remove.
//! `apply` runs them on the document, places the nodes that came without a position (`layout`),
//! and answers with what changed, which is what History keeps (`record`): never a copy of the
//! document. Moves of the same nodes within a minute fold into one entry.
//!
//! Canvases belong to this device: they are in the export file, and not in the change feed.

use std::collections::{HashMap, HashSet};

use rusqlite::{Connection, OptionalExtension, params};
use serde::{Deserialize, Serialize};
use serde_json::{Map, Value, json};

use crate::db;
use crate::error::CoreError;

pub(crate) mod comments;
pub(crate) mod handoff;
pub(crate) mod images;
pub(crate) mod layout;
pub(crate) mod mermaid;
pub(crate) mod tools;

pub(crate) const KINDS: [&str; 6] = ["text", "shape", "table", "image", "group", "task"];
const SHAPES: [&str; 4] = ["rectangle", "rounded", "ellipse", "diamond"];
/// The label colors, so a canvas reads like the rest of the app. `#rrggbb` is taken too, and JSON
/// Canvas's presets `1` to `6` become their names.
const COLORS: [&str; 10] = ["indigo", "blue", "teal", "green", "yellow", "orange", "red", "pink", "purple", "gray"];
const PRESETS: [&str; 6] = ["red", "orange", "yellow", "green", "teal", "purple"];
const SIDES: [&str; 4] = ["top", "right", "bottom", "left"];

/// What a canvas may hold. A document past these is refused with the number that was passed.
pub(crate) const MAX_NODES: usize = 5_000;
pub(crate) const MAX_EDGES: usize = 10_000;
pub(crate) const MAX_TEXT: usize = 20_000;
pub(crate) const MAX_BYTES: usize = 2 * 1024 * 1024;
const MAX_ROWS: usize = 200;
const MAX_CELLS: usize = 12;
const MAX_COORDINATE: i64 = 1_000_000;

/// How long after a move the next move of the same nodes still counts as the same one.
const MOVE_WINDOW_MS: i64 = 60_000;

pub(crate) fn create_tables(conn: &Connection) -> Result<(), CoreError> {
    conn.execute_batch(
        r#"
        CREATE TABLE IF NOT EXISTS canvas (
            id          TEXT PRIMARY KEY,
            project_id  TEXT NOT NULL REFERENCES project(id) ON DELETE CASCADE,
            number      INTEGER NOT NULL,
            name        TEXT NOT NULL,
            document    TEXT NOT NULL DEFAULT '{"nodes":[],"edges":[]}',
            node_count  INTEGER NOT NULL DEFAULT 0,
            edge_count  INTEGER NOT NULL DEFAULT 0,
            search_text TEXT NOT NULL DEFAULT '',
            created_at  INTEGER NOT NULL,
            updated_at  INTEGER NOT NULL,
            created_by  TEXT NOT NULL DEFAULT '',
            archived_at INTEGER
        );
        CREATE INDEX IF NOT EXISTS canvas_by_project ON canvas (project_id, number);
        CREATE TABLE IF NOT EXISTS canvas_change (
            seq        INTEGER PRIMARY KEY AUTOINCREMENT,
            canvas_id  TEXT NOT NULL REFERENCES canvas(id) ON DELETE CASCADE,
            at         INTEGER NOT NULL,
            actor      TEXT NOT NULL DEFAULT '',
            kind       TEXT NOT NULL DEFAULT 'edit',
            summary    TEXT NOT NULL DEFAULT '',
            ops        TEXT NOT NULL DEFAULT '[]'
        );
        CREATE INDEX IF NOT EXISTS canvas_change_by_canvas ON canvas_change (canvas_id, seq);
        CREATE TABLE IF NOT EXISTS canvas_comment (
            id          INTEGER PRIMARY KEY AUTOINCREMENT,
            canvas_id   TEXT NOT NULL REFERENCES canvas(id) ON DELETE CASCADE,
            node        TEXT NOT NULL DEFAULT '',
            x           INTEGER,
            y           INTEGER,
            text        TEXT NOT NULL,
            author      TEXT NOT NULL DEFAULT '',
            created_at  INTEGER NOT NULL,
            resolved_at INTEGER,
            resolved_by TEXT NOT NULL DEFAULT '',
            reply       TEXT NOT NULL DEFAULT ''
        );
        CREATE INDEX IF NOT EXISTS canvas_comment_by_canvas ON canvas_comment (canvas_id, resolved_at);
        "#,
    )?;
    Ok(())
}

// MARK: The document

#[derive(Debug, Clone, PartialEq, Default, Serialize, Deserialize)]
pub(crate) struct Document {
    #[serde(default)]
    pub nodes: Vec<Node>,
    #[serde(default)]
    pub edges: Vec<Edge>,
}

/// A table row: its cells, or its cells marked as the key (an ER entity's primary key).
#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(untagged)]
pub(crate) enum Row {
    Cells(Vec<String>),
    Marked {
        cells: Vec<String>,
        #[serde(default)]
        key: bool,
    },
}

impl Row {
    pub(crate) fn cells(&self) -> &[String] {
        match self {
            Row::Cells(cells) | Row::Marked { cells, .. } => cells,
        }
    }

    pub(crate) fn is_key(&self) -> bool {
        matches!(self, Row::Marked { key: true, .. })
    }
}

#[derive(Debug, Clone, PartialEq, Default, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub(crate) struct Node {
    pub id: String,
    /// One of [`KINDS`].
    #[serde(rename = "type")]
    pub kind: String,
    pub x: i64,
    pub y: i64,
    pub width: i64,
    pub height: i64,
    /// Markdown of a text node, the words in a shape.
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub text: String,
    /// The name of a table or group, an image's caption.
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub label: String,
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub color: String,
    /// One of [`SHAPES`]; a rectangle when empty.
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub shape: String,
    #[serde(default, skip_serializing_if = "Vec::is_empty")]
    pub rows: Vec<Row>,
    /// An image node's file in the project's images folder: `<32 hex>.<ext>`, named by its content.
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub image: String,
    /// A work item's id in the store (callers give and get `WEB-12`).
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub task: String,
    /// The group this node is in: it moves with the group.
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub group: String,
    /// On a group made from Mermaid text: that text, for the hand-off.
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub mermaid: String,
}

#[derive(Debug, Clone, PartialEq, Default, Serialize, Deserialize)]
#[serde(deny_unknown_fields)]
pub(crate) struct Edge {
    pub id: String,
    #[serde(rename = "fromNode", alias = "from")]
    pub from: String,
    #[serde(rename = "toNode", alias = "to")]
    pub to: String,
    /// The side it leaves by; the nearest one when empty.
    #[serde(rename = "fromSide", default, skip_serializing_if = "String::is_empty")]
    pub from_side: String,
    #[serde(rename = "toSide", default, skip_serializing_if = "String::is_empty")]
    pub to_side: String,
    /// `arrow` for a head at the start; none when empty (JSON Canvas's default).
    #[serde(rename = "fromEnd", default, skip_serializing_if = "String::is_empty")]
    pub from_end: String,
    /// `none` for no head at the end; an arrow when empty (JSON Canvas's default).
    #[serde(rename = "toEnd", default, skip_serializing_if = "String::is_empty")]
    pub to_end: String,
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub label: String,
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub color: String,
    /// `elbow` for right angles; straight when empty.
    #[serde(default, skip_serializing_if = "String::is_empty")]
    pub line: String,
}

impl Document {
    pub(crate) fn node(&self, id: &str) -> Option<&Node> {
        self.nodes.iter().find(|node| node.id == id)
    }

    /// The node and every group it is inside, nearest first.
    pub(crate) fn is_inside(&self, node: &Node, group: &str) -> bool {
        let mut at = node;
        // A document that passed `check` has no loop of groups; the count guards one that didn't.
        for _ in 0..self.nodes.len() {
            if at.group.is_empty() {
                return false;
            }
            if at.group == group {
                return true;
            }
            match self.node(&at.group) {
                Some(parent) => at = parent,
                None => return false,
            }
        }
        false
    }

    /// Every word a search may find: names, texts, cells, arrow labels, in lower case.
    fn search_text(&self) -> String {
        let mut text = String::new();
        let mut add = |part: &str| {
            if !part.is_empty() {
                text.push_str(&part.to_lowercase());
                text.push('\n');
            }
        };
        for node in &self.nodes {
            add(&node.text);
            add(&node.label);
            for row in &node.rows {
                add(&row.cells().join(" "));
            }
        }
        for edge in &self.edges {
            add(&edge.label);
        }
        text
    }
}

fn kind_fields(kind: &str) -> &'static [&'static str] {
    match kind {
        "text" => &["text"],
        "shape" => &["text", "shape"],
        "table" => &["label", "rows"],
        "image" => &["label", "image"],
        "group" => &["label", "mermaid"],
        _ => &["task"],
    }
}

fn check_color(color: &mut String, what: &str) -> Result<(), CoreError> {
    let wanted = color.trim().to_lowercase();
    *color = match wanted.parse::<usize>() {
        Ok(preset @ 1..=6) => PRESETS[preset - 1].to_string(),
        _ => wanted,
    };
    let hex = color.len() == 7 && color.starts_with('#') && color[1..].bytes().all(|byte| byte.is_ascii_hexdigit());
    if color.is_empty() || hex || COLORS.contains(&color.as_str()) {
        return Ok(());
    }
    Err(CoreError::invalid(format!("{what} has color '{color}'. Colors: {}, or #rrggbb.", COLORS.join(", "))))
}

fn check_id(id: &str, what: &str) -> Result<(), CoreError> {
    let fine = !id.is_empty()
        && id.len() <= 64
        && id.bytes().all(|byte| byte.is_ascii_alphanumeric() || matches!(byte, b'-' | b'_' | b'.'));
    if fine {
        Ok(())
    } else {
        Err(CoreError::invalid(format!(
            "{what} id '{id}' is not an id: letters, digits, '-', '_', and '.', 64 at most. Leave it out to get one."
        )))
    }
}

/// Checks one node by itself and puts its fields in their one form.
fn check_node(node: &mut Node) -> Result<(), CoreError> {
    check_id(&node.id, "Node")?;
    let kind = node.kind.trim().to_lowercase();
    if !KINDS.contains(&kind.as_str()) {
        return Err(CoreError::invalid(format!(
            "Node '{}' has kind '{}'. Kinds: {}.",
            node.id,
            node.kind,
            KINDS.join(", ")
        )));
    }
    node.kind = kind;
    let what = format!("Node '{}'", node.id);
    // A text or a shape has `text`, the others a `label`: either name is taken for the one it has.
    let fields = kind_fields(&node.kind);
    if fields.contains(&"text") && node.text.is_empty() {
        node.text = std::mem::take(&mut node.label);
    } else if fields.contains(&"label") && node.label.is_empty() {
        node.label = std::mem::take(&mut node.text);
    }
    let given = [
        ("text", !node.text.is_empty()),
        ("label", !node.label.is_empty()),
        ("shape", !node.shape.is_empty()),
        ("rows", !node.rows.is_empty()),
        ("image", !node.image.is_empty()),
        ("mermaid", !node.mermaid.is_empty()),
        ("task", !node.task.is_empty()),
    ];
    if let Some((field, _)) = given.iter().find(|(field, given)| *given && !fields.contains(field)) {
        return Err(CoreError::invalid(format!(
            "{what} is a {} node, which has no '{field}'. It takes: {}, color, group.",
            node.kind,
            fields.join(", ")
        )));
    }
    node.shape = node.shape.trim().to_lowercase();
    if node.shape == "rectangle" {
        node.shape.clear();
    }
    if !node.shape.is_empty() && !SHAPES.contains(&node.shape.as_str()) {
        return Err(CoreError::invalid(format!("{what} has shape '{}'. Shapes: {}.", node.shape, SHAPES.join(", "))));
    }
    check_color(&mut node.color, &what)?;
    if node.text.len() > MAX_TEXT || node.label.len() > MAX_TEXT || node.mermaid.len() > MAX_TEXT {
        return Err(CoreError::invalid(format!("{what} has more text than a node can hold ({MAX_TEXT} bytes).")));
    }
    if node.rows.len() > MAX_ROWS || node.rows.iter().any(|row| row.cells().len() > MAX_CELLS) {
        return Err(CoreError::invalid(format!(
            "{what} is too large a table: {MAX_ROWS} rows of {MAX_CELLS} cells at most."
        )));
    }
    for row in &mut node.rows {
        if matches!(row, Row::Marked { key: false, .. }) {
            *row = Row::Cells(row.cells().to_vec());
        }
    }
    if node.kind == "image" && node.image.is_empty() {
        return Err(CoreError::invalid(format!("{what} is an image node without an image: give 'file', a path.")));
    }
    if node.kind == "task" && node.task.is_empty() {
        return Err(CoreError::invalid(format!("{what} is a task node without 'task', a work item's id (WEB-12).")));
    }
    if [node.x, node.y, node.width, node.height].iter().any(|number| number.abs() > MAX_COORDINATE) {
        return Err(CoreError::invalid(format!("{what} is further out than a canvas goes ({MAX_COORDINATE}).")));
    }
    if node.width == 0 || node.height == 0 {
        let (width, height) = layout::natural_size(node);
        if node.width == 0 {
            node.width = width;
        }
        if node.height == 0 {
            node.height = height;
        }
    }
    node.width = node.width.max(20);
    node.height = node.height.max(20);
    Ok(())
}

fn check_edge(edge: &mut Edge) -> Result<(), CoreError> {
    check_id(&edge.id, "Arrow")?;
    let what = format!("Arrow '{}'", edge.id);
    for (side, name) in [(&mut edge.from_side, "fromSide"), (&mut edge.to_side, "toSide")] {
        *side = side.trim().to_lowercase();
        if !side.is_empty() && !SIDES.contains(&side.as_str()) {
            return Err(CoreError::invalid(format!("{what} has {name} '{side}'. Sides: {}.", SIDES.join(", "))));
        }
    }
    for (end, name, usual) in [(&mut edge.from_end, "fromEnd", "none"), (&mut edge.to_end, "toEnd", "arrow")] {
        *end = end.trim().to_lowercase();
        if *end == usual {
            end.clear();
        }
        if !end.is_empty() && !["none", "arrow"].contains(&end.as_str()) {
            return Err(CoreError::invalid(format!("{what} has {name} '{end}'. Ends: none, arrow.")));
        }
    }
    edge.line = edge.line.trim().to_lowercase();
    if edge.line == "straight" {
        edge.line.clear();
    }
    if !edge.line.is_empty() && edge.line != "elbow" {
        return Err(CoreError::invalid(format!("{what} has line '{}'. Lines: straight, elbow.", edge.line)));
    }
    if edge.label.len() > 500 {
        return Err(CoreError::invalid(format!("{what} has a label longer than 500 bytes.")));
    }
    check_color(&mut edge.color, &what)
}

/// Checks the document whole: sizes, ids used once, arrows between nodes that are there, and
/// groups that are groups and hold no loop.
pub(crate) fn check(document: &Document) -> Result<(), CoreError> {
    if document.nodes.len() > MAX_NODES || document.edges.len() > MAX_EDGES {
        return Err(CoreError::invalid(format!(
            "A canvas holds {MAX_NODES} nodes and {MAX_EDGES} arrows at most; this would be {} and {}. Split it into several canvases.",
            document.nodes.len(),
            document.edges.len()
        )));
    }
    let mut ids = HashSet::new();
    for id in document.nodes.iter().map(|node| &node.id).chain(document.edges.iter().map(|edge| &edge.id)) {
        if !ids.insert(id.as_str()) {
            return Err(CoreError::invalid(format!("The id '{id}' is used twice. Every node and arrow has its own.")));
        }
    }
    let kinds: HashMap<&str, &str> = document.nodes.iter().map(|node| (node.id.as_str(), node.kind.as_str())).collect();
    for edge in &document.edges {
        for (end, word) in [(&edge.from, "from"), (&edge.to, "to")] {
            if !kinds.contains_key(end.as_str()) {
                return Err(CoreError::invalid(format!(
                    "Arrow '{}' goes {word} '{end}', which is not a node of this canvas.",
                    edge.id
                )));
            }
        }
    }
    for node in document.nodes.iter().filter(|node| !node.group.is_empty()) {
        if kinds.get(node.group.as_str()) != Some(&"group") {
            return Err(CoreError::invalid(format!(
                "Node '{}' is in group '{}', which is not a group node of this canvas.",
                node.id, node.group
            )));
        }
        if node.group == node.id || document.is_inside(document.node(&node.group).unwrap_or(node), &node.id) {
            return Err(CoreError::invalid(format!("Group '{}' would be inside itself.", node.id)));
        }
    }
    Ok(())
}

// MARK: Operations

/// The changes of one call. All of them are saved, or none.
#[derive(Debug, Default)]
pub(crate) struct Edit {
    pub add_nodes: Vec<Map<String, Value>>,
    pub update_nodes: Vec<Map<String, Value>>,
    pub remove_nodes: Vec<String>,
    pub add_edges: Vec<Map<String, Value>>,
    pub update_edges: Vec<Map<String, Value>>,
    pub remove_edges: Vec<String>,
    pub direction: layout::Direction,
}

impl Edit {
    pub(crate) fn is_empty(&self) -> bool {
        self.add_nodes.is_empty()
            && self.update_nodes.is_empty()
            && self.remove_nodes.is_empty()
            && self.add_edges.is_empty()
            && self.update_edges.is_empty()
            && self.remove_edges.is_empty()
    }
}

/// What an edit did, for the answer and for History.
#[derive(Debug, Default)]
pub(crate) struct Applied {
    pub added_nodes: Vec<String>,
    pub added_edges: Vec<String>,
    /// One entry per thing that changed: `{"add": id}`, `{"update": id, "was": {…}, "set": {…}}`,
    /// `{"remove": node}`, and the same three with `_edge`.
    pub ops: Vec<Value>,
}

impl Applied {
    /// Only places and sizes changed: History folds such edits (`record`).
    fn is_move(&self) -> bool {
        !self.ops.is_empty()
            && self.ops.iter().all(|op| {
                op.get("update").is_some()
                    && op["set"]
                        .as_object()
                        .is_some_and(|set| set.keys().all(|key| ["x", "y", "width", "height"].contains(&key.as_str())))
            })
    }
}

fn text_of(map: &Map<String, Value>, key: &str) -> String {
    map.get(key).and_then(Value::as_str).unwrap_or_default().trim().to_string()
}

/// The highest number in an id `<prefix><number>` in use: new ids count up from it.
fn highest(prefix: &str, taken: &HashSet<String>) -> u64 {
    taken.iter().filter_map(|id| id.strip_prefix(prefix)).filter_map(|rest| rest.parse().ok()).max().unwrap_or(0)
}

fn next_id(prefix: &str, last: &mut u64, taken: &HashSet<String>) -> String {
    loop {
        *last += 1;
        let id = format!("{prefix}{last}");
        if !taken.contains(&id) {
            return id;
        }
    }
}

/// A node from the fields a caller gave over `base` (empty for a new node). A field given as null
/// goes back to its default: for `width` and `height` that is the size the content needs.
fn node_from(base: Map<String, Value>, given: &Map<String, Value>) -> Result<Node, CoreError> {
    let mut fields = base;
    for (key, value) in given {
        fields.insert(key.clone(), value.clone());
    }
    fields.retain(|_, value| !value.is_null());
    let id = text_of(&fields, "id");
    for key in ["x", "y", "width", "height"] {
        let number = match fields.get(key) {
            None => 0,
            Some(value) => value
                .as_f64()
                .filter(|number| number.is_finite())
                .map(|number| number.round() as i64)
                .ok_or_else(|| CoreError::invalid(format!("Node '{id}': '{key}' is a number.")))?,
        };
        fields.insert(key.into(), json!(number));
    }
    if let Some(rows) = fields.get_mut("rows") {
        *rows = rows_from(rows).ok_or_else(|| {
            CoreError::invalid(format!(
                "Node '{id}': 'rows' is a list of rows, each a list of cells or {{\"cells\": […], \"key\": true}}."
            ))
        })?;
    }
    let mut node: Node = serde_json::from_value(Value::Object(fields))
        .map_err(|error| CoreError::invalid(format!("Node '{id}': {error}.")))?;
    check_node(&mut node)?;
    Ok(node)
}

/// Rows as the document keeps them, with cells that came as numbers or booleans turned to text.
fn rows_from(rows: &Value) -> Option<Value> {
    let cell = |cell: &Value| match cell {
        Value::String(text) => Some(json!(text)),
        Value::Number(_) | Value::Bool(_) => Some(json!(cell.to_string())),
        Value::Null => Some(json!("")),
        _ => None,
    };
    let cells = |cells: &Value| cells.as_array()?.iter().map(cell).collect::<Option<Vec<Value>>>();
    let rows = rows.as_array()?.iter().map(|row| match row {
        Value::Array(_) => cells(row).map(Value::Array),
        Value::Object(marked) => {
            let key = marked.get("key").is_some_and(|key| key.as_bool() == Some(true));
            Some(json!({ "cells": cells(marked.get("cells")?)?, "key": key }))
        }
        _ => None,
    });
    rows.collect::<Option<Vec<Value>>>().map(Value::Array)
}

fn edge_from(base: Map<String, Value>, given: &Map<String, Value>) -> Result<Edge, CoreError> {
    let mut fields = base;
    for (key, value) in given {
        // `from` and `to` are taken for `fromNode` and `toNode`; over a saved arrow they replace them.
        let key = match key.as_str() {
            "from" => "fromNode",
            "to" => "toNode",
            other => other,
        };
        fields.insert(key.into(), value.clone());
    }
    fields.retain(|_, value| !value.is_null());
    let id = text_of(&fields, "id");
    let mut edge: Edge = serde_json::from_value(Value::Object(fields))
        .map_err(|error| CoreError::invalid(format!("Arrow '{id}': {error}.")))?;
    check_edge(&mut edge)?;
    Ok(edge)
}

fn as_map<T: Serialize>(value: &T) -> Map<String, Value> {
    match serde_json::to_value(value) {
        Ok(Value::Object(map)) => map,
        _ => Map::new(),
    }
}

/// `{"update": id, "was": {…}, "set": {…}}` with the fields that differ, or nothing when none does.
fn update_op(word: &str, id: &str, before: &Map<String, Value>, after: &Map<String, Value>) -> Option<Value> {
    let mut was = Map::new();
    let mut set = Map::new();
    for key in before.keys().chain(after.keys()) {
        let (old, new) = (before.get(key), after.get(key));
        if old != new && !set.contains_key(key) {
            was.insert(key.clone(), old.cloned().unwrap_or(Value::Null));
            set.insert(key.clone(), new.cloned().unwrap_or(Value::Null));
        }
    }
    (!set.is_empty()).then(|| json!({ word: id, "was": was, "set": set }))
}

/// Runs an edit on the document: adds, then changes, then removals. Nodes added without `x` and `y`
/// are placed by the arrows (`layout::place`). Nothing is kept when any part is refused: the caller
/// drops the document.
pub(crate) fn apply(document: &mut Document, edit: &Edit) -> Result<Applied, CoreError> {
    let mut applied = Applied::default();
    let mut taken: HashSet<String> =
        document.nodes.iter().map(|node| node.id.clone()).chain(document.edges.iter().map(|e| e.id.clone())).collect();
    let mut unplaced = HashSet::new();
    let (mut last_node, mut last_edge) = (highest("n", &taken), highest("e", &taken));

    for given in &edit.add_nodes {
        let mut fields = given.clone();
        let id = match text_of(given, "id") {
            id if id.is_empty() => next_id("n", &mut last_node, &taken),
            id => id,
        };
        fields.insert("id".into(), json!(id));
        fields.entry("type").or_insert_with(|| json!("text"));
        let has = |key: &str| given.get(key).is_some_and(|value| !value.is_null());
        let placed = match (has("x"), has("y")) {
            (true, true) => true,
            (false, false) => false,
            _ => {
                return Err(CoreError::invalid(format!(
                    "Node '{id}' has one of x and y. Give both, or neither to have the canvas place it."
                )));
            }
        };
        let node = node_from(Map::new(), &fields)?;
        if !taken.insert(node.id.clone()) {
            return Err(CoreError::invalid(format!(
                "The id '{}' is used twice. Every node and arrow has its own.",
                node.id
            )));
        }
        if !placed {
            unplaced.insert(node.id.clone());
        }
        applied.added_nodes.push(node.id.clone());
        applied.ops.push(json!({ "add": node.id }));
        document.nodes.push(node);
    }

    for given in &edit.update_nodes {
        let id = text_of(given, "id");
        let index = document
            .nodes
            .iter()
            .position(|node| node.id == id)
            .ok_or_else(|| CoreError::invalid(format!("No node '{id}' in this canvas to update.")))?;
        let before = as_map(&document.nodes[index]);
        let node = node_from(before.clone(), given)?;
        let (dx, dy) = (node.x - document.nodes[index].x, node.y - document.nodes[index].y);
        applied.ops.extend(update_op("update", &id, &before, &as_map(&node)));
        let moved_group = node.kind == "group" && (dx, dy) != (0, 0);
        document.nodes[index] = node;
        if moved_group {
            // A group takes what is in it along, except what this call places itself.
            let placed_here = |id: &str| {
                edit.update_nodes
                    .iter()
                    .any(|other| text_of(other, "id") == id && (other.contains_key("x") || other.contains_key("y")))
            };
            let inside: Vec<usize> = (0..document.nodes.len())
                .filter(|&other| document.is_inside(&document.nodes[other], &id))
                .filter(|&other| !placed_here(&document.nodes[other].id))
                .collect();
            for other in inside {
                let before = as_map(&document.nodes[other]);
                document.nodes[other].x += dx;
                document.nodes[other].y += dy;
                let after = as_map(&document.nodes[other]);
                applied.ops.extend(update_op("update", &document.nodes[other].id, &before, &after));
            }
        }
    }

    for given in &edit.add_edges {
        let mut fields = given.clone();
        let id = match text_of(given, "id") {
            id if id.is_empty() => next_id("e", &mut last_edge, &taken),
            id => id,
        };
        fields.insert("id".into(), json!(id));
        let edge = edge_from(Map::new(), &fields)?;
        if !taken.insert(edge.id.clone()) {
            return Err(CoreError::invalid(format!(
                "The id '{}' is used twice. Every node and arrow has its own.",
                edge.id
            )));
        }
        applied.added_edges.push(edge.id.clone());
        applied.ops.push(json!({ "add_edge": edge.id }));
        document.edges.push(edge);
    }

    for given in &edit.update_edges {
        let id = text_of(given, "id");
        let index = document
            .edges
            .iter()
            .position(|edge| edge.id == id)
            .ok_or_else(|| CoreError::invalid(format!("No arrow '{id}' in this canvas to update.")))?;
        let before = as_map(&document.edges[index]);
        let edge = edge_from(before.clone(), given)?;
        applied.ops.extend(update_op("update_edge", &id, &before, &as_map(&edge)));
        document.edges[index] = edge;
    }

    for id in &edit.remove_edges {
        let index = document
            .edges
            .iter()
            .position(|edge| &edge.id == id)
            .ok_or_else(|| CoreError::invalid(format!("No arrow '{id}' in this canvas to remove.")))?;
        applied.ops.push(json!({ "remove_edge": document.edges.remove(index) }));
    }

    for id in &edit.remove_nodes {
        let index = document
            .nodes
            .iter()
            .position(|node| &node.id == id)
            .ok_or_else(|| CoreError::invalid(format!("No node '{id}' in this canvas to remove.")))?;
        let removed = document.nodes.remove(index);
        // Its arrows go with it; what was in a removed group stays, in the group around it.
        let (gone, kept): (Vec<Edge>, Vec<Edge>) =
            std::mem::take(&mut document.edges).into_iter().partition(|edge| &edge.from == id || &edge.to == id);
        document.edges = kept;
        applied.ops.extend(gone.into_iter().map(|edge| json!({ "remove_edge": edge })));
        for node in document.nodes.iter_mut().filter(|node| &node.group == id) {
            let before = as_map(node);
            node.group = removed.group.clone();
            let after = as_map(node);
            applied.ops.extend(update_op("update", &node.id, &before, &after));
        }
        unplaced.remove(id);
        applied.ops.push(json!({ "remove": removed }));
    }

    check(document)?;
    layout::place(document, unplaced, edit.direction);
    Ok(applied)
}

// MARK: Rows in the store

/// A canvas without its document: what lists show.
#[derive(Debug, Clone, PartialEq)]
pub(crate) struct Canvas {
    pub id: String,
    pub project_id: String,
    pub number: i64,
    pub name: String,
    pub nodes: i64,
    pub edges: i64,
    pub created_at: i64,
    pub updated_at: i64,
    pub created_by: String,
    pub archived_at: Option<i64>,
    pub open_comments: i64,
}

const CANVAS_COLUMNS: &str = "c.id, c.project_id, c.number, c.name, c.node_count, c.edge_count, c.created_at, \
     c.updated_at, c.created_by, c.archived_at, \
     (SELECT COUNT(*) FROM canvas_comment m WHERE m.canvas_id = c.id AND m.resolved_at IS NULL)";

fn canvas_from_row(row: &rusqlite::Row) -> rusqlite::Result<Canvas> {
    Ok(Canvas {
        id: row.get(0)?,
        project_id: row.get(1)?,
        number: row.get(2)?,
        name: row.get(3)?,
        nodes: row.get(4)?,
        edges: row.get(5)?,
        created_at: row.get(6)?,
        updated_at: row.get(7)?,
        created_by: row.get(8)?,
        archived_at: row.get(9)?,
        open_comments: row.get(10)?,
    })
}

/// A project's canvases in the order they were made, or its archived ones. No document is read.
pub(crate) fn list(conn: &Connection, project_id: &str, archived: bool) -> Result<Vec<Canvas>, CoreError> {
    let sql = format!(
        "SELECT {CANVAS_COLUMNS} FROM canvas c WHERE c.project_id = ?1 AND (c.archived_at IS NOT NULL) = ?2 \
         ORDER BY c.number"
    );
    let mut statement = conn.prepare_cached(&sql)?;
    let rows = statement.query_map(params![project_id, archived], canvas_from_row)?;
    Ok(rows.collect::<Result<Vec<Canvas>, _>>()?)
}

pub(crate) fn by_id(conn: &Connection, id: &str) -> Result<Option<Canvas>, CoreError> {
    let sql = format!("SELECT {CANVAS_COLUMNS} FROM canvas c WHERE c.id = ?1");
    Ok(conn.prepare_cached(&sql)?.query_row([id], canvas_from_row).optional()?)
}

pub(crate) fn by_number(conn: &Connection, project_id: &str, number: i64) -> Result<Option<Canvas>, CoreError> {
    let sql = format!("SELECT {CANVAS_COLUMNS} FROM canvas c WHERE c.project_id = ?1 AND c.number = ?2");
    Ok(conn.prepare_cached(&sql)?.query_row(params![project_id, number], canvas_from_row).optional()?)
}

pub(crate) fn document(conn: &Connection, id: &str) -> Result<Document, CoreError> {
    let text: String =
        conn.prepare_cached("SELECT document FROM canvas WHERE id = ?1")?.query_row([id], |row| row.get(0))?;
    serde_json::from_str(&text).map_err(|error| CoreError::Storage { message: format!("Canvas {id}: {error}") })
}

fn next_number(conn: &Connection, project_id: &str) -> Result<i64, CoreError> {
    Ok(conn.query_row(
        "SELECT COALESCE(MAX(number), 0) + 1 FROM canvas WHERE project_id = ?1",
        [project_id],
        |row| row.get(0),
    )?)
}

/// The document as it is saved: compact, with no spaces or line breaks.
fn compact(document: &Document) -> Result<String, CoreError> {
    let text = serde_json::to_string(document).map_err(|error| CoreError::Storage { message: error.to_string() })?;
    if text.len() > MAX_BYTES {
        return Err(CoreError::invalid(format!(
            "This canvas would be {} KB; a canvas holds {} KB at most. Split it into several canvases.",
            text.len() / 1024,
            MAX_BYTES / 1024
        )));
    }
    Ok(text)
}

/// Saves a new canvas and its first History entry. Returns it as lists show it.
pub(crate) fn insert(
    conn: &Connection,
    project_id: &str,
    name: &str,
    document: &Document,
    actor: &str,
) -> Result<Canvas, CoreError> {
    let name = crate::model::required_text(name, "A canvas's name")?;
    let id = db::new_id();
    let now = db::now_millis();
    conn.prepare_cached(
        "INSERT INTO canvas (id, project_id, number, name, document, node_count, edge_count, search_text, \
         created_at, updated_at, created_by) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?9, ?10)",
    )?
    .execute(params![
        id,
        project_id,
        next_number(conn, project_id)?,
        name,
        compact(document)?,
        document.nodes.len() as i64,
        document.edges.len() as i64,
        document.search_text(),
        now,
        actor,
    ])?;
    let made = json!({ "created": { "nodes": document.nodes.len(), "edges": document.edges.len() } });
    let summary = format!("Created with {}", counted(document.nodes.len(), document.edges.len()));
    record(conn, &id, actor, "create", &summary, vec![made])?;
    by_id(conn, &id)?.ok_or_else(|| CoreError::not_found(&id))
}

/// Saves the document over the canvas's own. `updated_at` moves, so the app sees it.
pub(crate) fn save(conn: &Connection, id: &str, document: &Document) -> Result<(), CoreError> {
    conn.prepare_cached(
        "UPDATE canvas SET document = ?2, node_count = ?3, edge_count = ?4, search_text = ?5, updated_at = ?6 \
         WHERE id = ?1",
    )?
    .execute(params![
        id,
        compact(document)?,
        document.nodes.len() as i64,
        document.edges.len() as i64,
        document.search_text(),
        db::now_millis(),
    ])?;
    Ok(())
}

fn plural(count: usize, one: &str) -> String {
    if count == 1 { format!("1 {one}") } else { format!("{count} {one}s") }
}

fn counted(nodes: usize, edges: usize) -> String {
    format!("{} and {}", plural(nodes, "node"), plural(edges, "arrow"))
}

/// What an edit did, in a line: "Added 3 nodes and 2 arrows, changed n4 (text)".
pub(crate) fn summary(applied: &Applied) -> String {
    let count = |word: &str| applied.ops.iter().filter(|op| op.get(word).is_some()).count();
    let mut parts = Vec::new();
    let (nodes, edges) = (count("add"), count("add_edge"));
    if nodes + edges > 0 {
        parts.push(match (nodes, edges) {
            (nodes, 0) => format!("added {}", plural(nodes, "node")),
            (0, edges) => format!("added {}", plural(edges, "arrow")),
            _ => format!("added {}", counted(nodes, edges)),
        });
    }
    let updates: Vec<&Value> = applied.ops.iter().filter(|op| op.get("update").is_some()).collect();
    let word = if applied.is_move() { "moved" } else { "changed" };
    match updates.as_slice() {
        [] => {}
        [only] => {
            let mut fields: Vec<&str> =
                only["set"].as_object().into_iter().flatten().map(|(key, _)| key.as_str()).collect();
            fields.sort_unstable();
            let id = only["update"].as_str().unwrap_or_default();
            parts.push(if applied.is_move() {
                format!("moved {id}")
            } else {
                format!("{word} {id} ({})", fields.join(", "))
            });
        }
        many => parts.push(format!("{word} {}", plural(many.len(), "node"))),
    }
    for (word, text, one) in
        [("update_edge", "changed", "arrow"), ("remove", "removed", "node"), ("remove_edge", "removed", "arrow")]
    {
        if count(word) > 0 {
            parts.push(format!("{text} {}", plural(count(word), one)));
        }
    }
    let mut line = parts.join(", ");
    if let Some(first) = line.get(..1) {
        line = first.to_uppercase() + &line[1..];
    }
    line
}

/// Adds a History entry: who, when, and the operations, never the document. A move of the same nodes
/// by the same actor within a minute of the last entry extends that entry (its first `was`, the
/// newest `set`); moved back to where they began, the entry goes away.
pub(crate) fn record(
    conn: &Connection,
    canvas_id: &str,
    actor: &str,
    kind: &str,
    summary: &str,
    ops: Vec<Value>,
) -> Result<(), CoreError> {
    let now = db::now_millis();
    if kind == "move" {
        let last = conn
            .prepare_cached(
                "SELECT seq, at, actor, kind, ops FROM canvas_change WHERE canvas_id = ?1 ORDER BY seq DESC LIMIT 1",
            )?
            .query_row([canvas_id], |row| {
                Ok((
                    row.get::<_, i64>(0)?,
                    row.get::<_, i64>(1)?,
                    row.get::<_, String>(2)?,
                    row.get::<_, String>(3)?,
                    row.get::<_, String>(4)?,
                ))
            })
            .optional()?;
        if let Some((seq, at, last_actor, last_kind, last_ops)) = last
            && last_kind == "move"
            && last_actor == actor
            && now - at < MOVE_WINDOW_MS
            && let Some(folded) = fold(&serde_json::from_str::<Vec<Value>>(&last_ops).unwrap_or_default(), &ops)
        {
            if folded.is_empty() {
                conn.prepare_cached("DELETE FROM canvas_change WHERE seq = ?1")?.execute([seq])?;
            } else {
                conn.prepare_cached("UPDATE canvas_change SET at = ?2, ops = ?3 WHERE seq = ?1")?.execute(params![
                    seq,
                    now,
                    Value::Array(folded).to_string()
                ])?;
            }
            return Ok(());
        }
    }
    conn.prepare_cached(
        "INSERT INTO canvas_change (canvas_id, at, actor, kind, summary, ops) VALUES (?1, ?2, ?3, ?4, ?5, ?6)",
    )?
    .execute(params![canvas_id, now, actor, kind, summary, Value::Array(ops).to_string()])?;
    Ok(())
}

/// Two moves of the same nodes as one: each node's first `was` and newest `set`, without the fields
/// that are back where they began. `None` when they aren't moves of the same nodes.
fn fold(first: &[Value], second: &[Value]) -> Option<Vec<Value>> {
    let ids =
        |ops: &[Value]| ops.iter().map(|op| op["update"].as_str().map(str::to_string)).collect::<Option<HashSet<_>>>();
    if ids(first)? != ids(second)? {
        return None;
    }
    let mut folded = Vec::new();
    for old in first {
        let new = second.iter().find(|op| op["update"] == old["update"])?;
        let mut was = old["was"].as_object()?.clone();
        let mut set = old["set"].as_object()?.clone();
        for (key, value) in new["was"].as_object()? {
            was.entry(key.clone()).or_insert_with(|| value.clone());
        }
        for (key, value) in new["set"].as_object()? {
            set.insert(key.clone(), value.clone());
        }
        set.retain(|key, value| was.get(key) != Some(value));
        was.retain(|key, _| set.contains_key(key));
        if !set.is_empty() {
            folded.push(json!({ "update": old["update"], "was": was, "set": set }));
        }
    }
    Some(folded)
}

/// Loads the canvas's document, runs `edit` on it, and saves it with its History entry. The caller
/// holds the write transaction, so two writers never lose each other's nodes.
pub(crate) fn edit(conn: &Connection, canvas: &Canvas, edit: &Edit, actor: &str) -> Result<Applied, CoreError> {
    let mut changed = document(conn, &canvas.id)?;
    let applied = apply(&mut changed, edit)?;
    if applied.ops.is_empty() {
        return Ok(applied);
    }
    save(conn, &canvas.id, &changed)?;
    let kind = if applied.is_move() { "move" } else { "edit" };
    record(conn, &canvas.id, actor, kind, &summary(&applied), applied.ops.clone())?;
    Ok(applied)
}

// MARK: The export file

/// A canvas in the export file: its row, its document as JSON, and its comments. History and images
/// stay out (images as for work items; the file names them, and they show again once added).
#[derive(Debug, Serialize, Deserialize)]
pub(crate) struct Exported {
    pub id: String,
    pub project_id: String,
    #[serde(default)]
    number: i64,
    name: String,
    #[serde(default)]
    document: Document,
    created_at: i64,
    updated_at: i64,
    #[serde(default)]
    created_by: String,
    #[serde(default)]
    archived_at: Option<i64>,
    #[serde(default)]
    comments: Vec<ExportedComment>,
}

#[derive(Debug, Serialize, Deserialize)]
struct ExportedComment {
    #[serde(default)]
    node: String,
    #[serde(default)]
    x: Option<i64>,
    #[serde(default)]
    y: Option<i64>,
    text: String,
    #[serde(default)]
    author: String,
    created_at: i64,
    #[serde(default)]
    resolved_at: Option<i64>,
    #[serde(default)]
    resolved_by: String,
    #[serde(default)]
    reply: String,
}

/// Every canvas, or one project's, for the export file.
pub(crate) fn export(conn: &Connection, only: Option<&str>) -> Result<Vec<Exported>, CoreError> {
    let mut statement = conn.prepare(
        "SELECT id, project_id, number, name, document, created_at, updated_at, created_by, archived_at FROM canvas \
         WHERE ?1 IS NULL OR project_id = ?1 ORDER BY project_id, number",
    )?;
    let mut comments = conn.prepare(
        "SELECT node, x, y, text, author, created_at, resolved_at, resolved_by, reply FROM canvas_comment \
         WHERE canvas_id = ?1 ORDER BY id",
    )?;
    let rows = statement.query_map([only], |row| {
        Ok((
            Exported {
                id: row.get(0)?,
                project_id: row.get(1)?,
                number: row.get(2)?,
                name: row.get(3)?,
                document: Document::default(),
                created_at: row.get(5)?,
                updated_at: row.get(6)?,
                created_by: row.get(7)?,
                archived_at: row.get(8)?,
                comments: Vec::new(),
            },
            row.get::<_, String>(4)?,
        ))
    })?;
    let mut exported = Vec::new();
    for row in rows {
        let (mut canvas, document) = row?;
        canvas.document = serde_json::from_str(&document)
            .map_err(|error| CoreError::Storage { message: format!("Canvas {}: {error}", canvas.id) })?;
        canvas.comments = comments
            .query_map([&canvas.id], |row| {
                Ok(ExportedComment {
                    node: row.get(0)?,
                    x: row.get(1)?,
                    y: row.get(2)?,
                    text: row.get(3)?,
                    author: row.get(4)?,
                    created_at: row.get(5)?,
                    resolved_at: row.get(6)?,
                    resolved_by: row.get(7)?,
                    reply: row.get(8)?,
                })
            })?
            .collect::<Result<_, _>>()?;
        exported.push(canvas);
    }
    Ok(exported)
}

/// Brings a file's canvases in: one with an id the store has is overwritten, comments included. The
/// document is checked like any edit, and a number another canvas of the project holds is replaced
/// by the next free one.
pub(crate) fn import(conn: &Connection, canvases: &[Exported]) -> Result<(), CoreError> {
    for canvas in canvases {
        let refused = |error: CoreError| CoreError::import(format!("Canvas '{}': {error}", canvas.name));
        if !db::project_exists(conn, &canvas.project_id)? {
            return Err(CoreError::import(format!(
                "Canvas '{}' belongs to a project that is not in the file or the store.",
                canvas.name
            )));
        }
        let mut document = canvas.document.clone();
        document.nodes.iter_mut().try_for_each(check_node).map_err(refused)?;
        document.edges.iter_mut().try_for_each(check_edge).map_err(refused)?;
        check(&document).map_err(refused)?;
        let name = crate::model::required_text(&canvas.name, "A canvas's name").map_err(refused)?;
        let taken: Option<String> = conn
            .query_row(
                "SELECT id FROM canvas WHERE project_id = ?1 AND number = ?2 AND id != ?3",
                params![canvas.project_id, canvas.number, canvas.id],
                |row| row.get(0),
            )
            .optional()?;
        let number =
            if canvas.number < 1 || taken.is_some() { next_number(conn, &canvas.project_id)? } else { canvas.number };
        conn.execute(
            "INSERT INTO canvas (id, project_id, number, name, document, node_count, edge_count, search_text, \
             created_at, updated_at, created_by, archived_at) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11, ?12) \
             ON CONFLICT(id) DO UPDATE SET project_id = excluded.project_id, number = excluded.number, \
             name = excluded.name, document = excluded.document, node_count = excluded.node_count, \
             edge_count = excluded.edge_count, search_text = excluded.search_text, created_at = excluded.created_at, \
             updated_at = excluded.updated_at, created_by = excluded.created_by, archived_at = excluded.archived_at",
            params![
                canvas.id,
                canvas.project_id,
                number,
                name,
                compact(&document).map_err(refused)?,
                document.nodes.len() as i64,
                document.edges.len() as i64,
                document.search_text(),
                canvas.created_at,
                canvas.updated_at,
                canvas.created_by,
                canvas.archived_at,
            ],
        )?;
        conn.execute("DELETE FROM canvas_comment WHERE canvas_id = ?1", [&canvas.id])?;
        for comment in &canvas.comments {
            conn.execute(
                "INSERT INTO canvas_comment (canvas_id, node, x, y, text, author, created_at, resolved_at, resolved_by, reply) \
                 VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10)",
                params![
                    canvas.id,
                    comment.node,
                    comment.x,
                    comment.y,
                    comment.text,
                    comment.author,
                    comment.created_at,
                    comment.resolved_at,
                    comment.resolved_by,
                    comment.reply,
                ],
            )?;
        }
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    fn maps(value: Value) -> Vec<Map<String, Value>> {
        value.as_array().unwrap().iter().map(|item| item.as_object().unwrap().clone()).collect()
    }

    fn flow() -> Document {
        let mut document = Document::default();
        let edit = Edit {
            add_nodes: maps(json!([
                { "id": "a", "type": "shape", "text": "Start" },
                { "id": "b", "type": "shape", "text": "Pay", "shape": "diamond" },
                { "id": "c", "type": "shape", "text": "Done" },
            ])),
            add_edges: maps(json!([{ "from": "a", "to": "b" }, { "fromNode": "b", "toNode": "c", "label": "ok" }])),
            ..Edit::default()
        };
        apply(&mut document, &edit).unwrap();
        document
    }

    fn overlap(a: &Node, b: &Node) -> bool {
        a.x < b.x + b.width && b.x < a.x + a.width && a.y < b.y + b.height && b.y < a.y + a.height
    }

    #[test]
    fn nodes_without_a_place_are_laid_out_by_the_arrows_and_never_overlap() {
        let document = flow();
        let [a, b, c] = [&document.nodes[0], &document.nodes[1], &document.nodes[2]];
        assert!(a.x + a.width < b.x && b.x + b.width < c.x, "left to right by the arrows: {document:?}");
        assert!(!overlap(a, b) && !overlap(b, c) && !overlap(a, c));
        assert_eq!((document.edges[0].id.as_str(), document.edges[1].id.as_str()), ("e1", "e2"));
        assert_eq!(document.edges[1].label, "ok");
        // Saved compact, in the JSON Canvas names.
        let saved = compact(&document).unwrap();
        assert!(saved.contains(r#""fromNode":"a","toNode":"b""#) && !saved.contains(' '), "{saved}");
        assert!(saved.contains(r#""type":"shape""#) && !saved.contains("\"color\""), "{saved}");
    }

    #[test]
    fn an_edit_is_refused_whole_with_what_to_fix() {
        let mut document = flow();
        let before = document.clone();
        let refused = |edit: Edit, words: &[&str]| {
            let mut copy = before.clone();
            let error = apply(&mut copy, &edit).unwrap_err().to_string();
            assert!(words.iter().all(|word| error.contains(word)), "{error}");
        };
        refused(
            Edit {
                add_nodes: maps(json!([{ "id": "d", "type": "shape", "text": "New" }])),
                add_edges: maps(json!([{ "from": "d", "to": "nowhere" }])),
                ..Edit::default()
            },
            &["'nowhere'", "not a node"],
        );
        refused(
            Edit { add_nodes: maps(json!([{ "type": "file", "file": "a.md" }])), ..Edit::default() },
            &["unknown field `file`"],
        );
        refused(
            Edit { add_nodes: maps(json!([{ "type": "sticky" }])), ..Edit::default() },
            &["kind 'sticky'", "text, shape, table, image, group, task"],
        );
        refused(
            Edit { add_nodes: maps(json!([{ "id": "a", "type": "text", "text": "again" }])), ..Edit::default() },
            &["'a' is used twice"],
        );
        refused(
            Edit { add_nodes: maps(json!([{ "type": "text", "text": "x", "rows": [["a"]] }])), ..Edit::default() },
            &["no 'rows'", "It takes: text, color, group"],
        );
        refused(
            Edit { add_nodes: maps(json!([{ "type": "text", "text": "x", "x": 5 }])), ..Edit::default() },
            &["one of x and y"],
        );
        refused(
            Edit { add_nodes: maps(json!([{ "type": "shape", "text": "x", "color": "mauve" }])), ..Edit::default() },
            &["color 'mauve'", "indigo"],
        );
        refused(
            Edit { update_nodes: maps(json!([{ "id": "zz", "text": "x" }])), ..Edit::default() },
            &["No node 'zz'"],
        );
        refused(
            Edit { add_nodes: maps(json!([{ "type": "text", "text": "x", "group": "a" }])), ..Edit::default() },
            &["not a group node"],
        );
        let many: Vec<Value> =
            (0..=MAX_NODES).map(|index| json!({ "type": "text", "text": index.to_string() })).collect();
        refused(Edit { add_nodes: maps(json!(many)), ..Edit::default() }, &["5000 nodes", "Split it"]);
        assert_eq!(document, before);
        // The whole edit above changed nothing; a good one after it still works.
        let edit = Edit { remove_nodes: vec!["b".into()], ..Edit::default() };
        let applied = apply(&mut document, &edit).unwrap();
        assert!(document.edges.is_empty(), "a removed node takes its arrows");
        assert_eq!(summary(&applied), "Removed 1 node, removed 2 arrows");
    }

    #[test]
    fn an_update_changes_only_the_fields_given_and_history_gets_what_changed() {
        let mut document = flow();
        let before = document.clone();
        let edit = Edit {
            update_nodes: maps(json!([{ "id": "b", "text": "Pay by card", "color": "4", "shape": null }])),
            ..Edit::default()
        };
        let applied = apply(&mut document, &edit).unwrap();
        assert_eq!((&document.nodes[0], &document.nodes[2]), (&before.nodes[0], &before.nodes[2]));
        let b = &document.nodes[1];
        assert_eq!((b.text.as_str(), b.color.as_str(), b.shape.as_str()), ("Pay by card", "green", ""));
        assert_eq!((b.x, b.y, b.width), (before.nodes[1].x, before.nodes[1].y, before.nodes[1].width));
        assert_eq!(
            applied.ops,
            [json!({ "update": "b",
                "was": { "text": "Pay", "shape": "diamond", "color": null },
                "set": { "text": "Pay by card", "shape": null, "color": "green" } })]
        );
        assert_eq!(summary(&applied), "Changed b (color, shape, text)");
        // Null for the size gives the node the size its content needs.
        let edit =
            Edit { update_nodes: maps(json!([{ "id": "b", "width": null, "height": null }])), ..Edit::default() };
        apply(&mut document, &edit).unwrap();
        assert!(document.nodes[1].width > 100);
        // The same value again is no change.
        let edit = Edit { update_nodes: maps(json!([{ "id": "b", "text": "Pay by card" }])), ..Edit::default() };
        assert!(apply(&mut document, &edit).unwrap().ops.is_empty());
    }

    #[test]
    fn tables_groups_and_arrows_keep_their_one_form() {
        let mut document = Document::default();
        let edit = Edit {
            add_nodes: maps(json!([
                { "id": "g", "type": "group", "text": "Accounts" },
                { "id": "users", "type": "table", "label": "users", "group": "g",
                  "rows": [{ "cells": ["id", "uuid"], "key": true }, ["age", 42], { "cells": ["name", "text"] }] },
                { "id": "orders", "type": "table", "label": "orders", "group": "g", "rows": [["id", "uuid"]] },
            ])),
            add_edges: maps(json!([
                { "from": "users", "to": "orders", "label": "1..n", "toEnd": "arrow", "fromEnd": "none",
                  "line": "straight", "fromSide": "Right" },
            ])),
            ..Edit::default()
        };
        apply(&mut document, &edit).unwrap();
        let [group, users, orders] = [&document.nodes[0], &document.nodes[1], &document.nodes[2]];
        assert_eq!(group.label, "Accounts", "a group's name is its label, whichever word it came by");
        assert!(users.rows[0].is_key() && !users.rows[1].is_key());
        assert_eq!(users.rows[1], Row::Cells(vec!["age".into(), "42".into()]));
        assert_eq!(users.rows[2], Row::Cells(vec!["name".into(), "text".into()]));
        for inside in [users, orders] {
            assert!(group.x < inside.x && inside.x + inside.width < group.x + group.width, "{document:?}");
            assert!(group.y < inside.y && inside.y + inside.height < group.y + group.height, "{document:?}");
        }
        assert!(!overlap(users, orders));
        let edge = &document.edges[0];
        assert_eq!((edge.to_end.as_str(), edge.from_end.as_str(), edge.line.as_str()), ("", "", ""));
        assert_eq!(edge.from_side, "right");
        // Moving the group moves what is in it; removing it leaves them on the canvas.
        let (was_x, was_y) = (users.x, users.y);
        let moved = Edit {
            update_nodes: maps(json!([{ "id": "g", "x": group.x + 100, "y": group.y - 30 }])),
            ..Edit::default()
        };
        let applied = apply(&mut document, &moved).unwrap();
        assert_eq!((document.nodes[1].x, document.nodes[1].y), (was_x + 100, was_y - 30));
        assert!(applied.is_move() && applied.ops.len() == 3);
        apply(&mut document, &Edit { remove_nodes: vec!["g".into()], ..Edit::default() }).unwrap();
        assert!(document.nodes.iter().all(|node| node.group.is_empty()) && document.nodes.len() == 2);
        let nested = Edit { update_nodes: maps(json!([{ "id": "users", "group": "users" }])), ..Edit::default() };
        assert!(apply(&mut document.clone(), &nested).is_err());
    }

    #[test]
    fn moves_of_the_same_nodes_fold_and_a_move_back_leaves_nothing() {
        let first = [json!({ "update": "a", "was": { "x": 0, "y": 0 }, "set": { "x": 10, "y": 5 } })];
        let second = [json!({ "update": "a", "was": { "x": 10, "width": 100 }, "set": { "x": 30, "width": 120 } })];
        let folded = fold(&first, &second).unwrap();
        assert_eq!(
            folded,
            [
                json!({ "update": "a", "was": { "x": 0, "y": 0, "width": 100 }, "set": { "x": 30, "y": 5, "width": 120 } })
            ]
        );
        let back = [json!({ "update": "a", "was": { "x": 10, "y": 5 }, "set": { "x": 0, "y": 0 } })];
        assert_eq!(fold(&first, &back).unwrap(), Vec::<Value>::new());
        let other = [json!({ "update": "b", "was": { "x": 0 }, "set": { "x": 1 } })];
        assert!(fold(&first, &other).is_none());
    }
}
