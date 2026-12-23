//! Hand off: one canvas as text a coding agent can build from. Its outline, the tables as
//! Markdown tables with their relations, everything else as a Mermaid flowchart, the open
//! comments, and the work items on it. Written from the canvas as it is now; a group made from
//! Mermaid text also gives that text back, which may be older than the canvas.

use std::fmt::Write as _;

use rusqlite::Connection;
use serde_json::{Value, json};

use super::tools::{Args, canvas_key, find, node_json, required};
use super::{Document, Node, comments};
use crate::error::CoreError;
use crate::store::ProjectStore;

/// A node's words on one line.
fn line(text: &str) -> String {
    text.split_whitespace().collect::<Vec<_>>().join(" ")
}

/// What a node says, for a list: a work item by its id and title.
fn says(conn: &Connection, node: &Node) -> String {
    match node.kind.as_str() {
        "text" | "shape" => line(&node.text),
        "task" => {
            let shown = node_json(conn, node);
            line(&format!("{} {}", shown["task"].as_str().unwrap_or("?"), shown["title"].as_str().unwrap_or("")))
        }
        _ => line(&node.label),
    }
}

/// An id Mermaid takes: letters, digits, and `_`, and not its word `end`.
fn mermaid_id(id: &str) -> String {
    let id: String = id.chars().map(|c| if c.is_ascii_alphanumeric() || c == '_' { c } else { '_' }).collect();
    if id.eq_ignore_ascii_case("end") { format!("n_{id}") } else { id }
}

fn quoted(text: &str) -> String {
    format!("\"{}\"", text.trim().replace('"', "#quot;").replace('\n', "<br/>"))
}

fn outline(conn: &Connection, document: &Document, group: &str, depth: usize, text: &mut String) {
    let here = |node: &&Node| node.group == group || (group.is_empty() && document.node(&node.group).is_none());
    for node in document.nodes.iter().filter(here) {
        let extra = if node.kind == "table" { format!(" ({} rows)", node.rows.len()) } else { String::new() };
        let _ = writeln!(text, "{}- `{}` {}: {}{extra}", "  ".repeat(depth), node.id, node.kind, says(conn, node));
        if node.kind == "group" && depth < 32 {
            outline(conn, document, &node.id, depth + 1, text);
        }
    }
}

/// The nodes that aren't tables, as a Mermaid flowchart: groups as subgraphs.
fn flow(conn: &Connection, document: &Document, group: &str, depth: usize, text: &mut String) {
    let pad = "  ".repeat(depth + 1);
    let here = |node: &&Node| node.group == group || (group.is_empty() && document.node(&node.group).is_none());
    for node in document.nodes.iter().filter(here) {
        let id = mermaid_id(&node.id);
        match node.kind.as_str() {
            "table" => {}
            "group" => {
                // A group of tables only has nothing for a flowchart.
                let holds = |inside: &Node| {
                    inside.kind != "table" && inside.kind != "group" && document.is_inside(inside, &node.id)
                };
                if !document.nodes.iter().any(holds) {
                    continue;
                }
                let _ = writeln!(text, "{pad}subgraph {id}[{}]", quoted(&node.label));
                if depth < 32 {
                    flow(conn, document, &node.id, depth + 1, text);
                }
                let _ = writeln!(text, "{pad}end");
            }
            _ => {
                let words = match node.kind.as_str() {
                    "shape" => quoted(&node.text),
                    "image" => quoted(&format!("image: {}", node.label)),
                    _ => quoted(&says(conn, node)),
                };
                let (open, close) = match node.shape.as_str() {
                    "rounded" => ("(", ")"),
                    "ellipse" => ("((", "))"),
                    "diamond" => ("{", "}"),
                    _ => ("[", "]"),
                };
                let _ = writeln!(text, "{pad}{id}{open}{words}{close}");
            }
        }
    }
}

pub(super) fn handoff(store: &ProjectStore, args: &Args) -> Result<Value, CoreError> {
    // The open comments first: that read takes the connection itself.
    let open = comments::list(store, args)?;
    let conn = store.connection();
    let (canvas, project) = find(&conn, &required(args, "canvas")?)?;
    let key = canvas_key(&project, &canvas);
    let document = super::document(&conn, &canvas.id)?;
    let is_table = |id: &str| document.node(id).is_some_and(|node| node.kind == "table");
    let mut text = format!("# {} ({key})\n", canvas.name);

    if !document.nodes.is_empty() {
        text.push_str("\n## Outline\n\n");
        outline(&conn, &document, "", 0, &mut text);
    }

    let tables: Vec<&Node> = document.nodes.iter().filter(|node| node.kind == "table").collect();
    if !tables.is_empty() {
        text.push_str("\n## Tables\n");
        for table in &tables {
            let _ = write!(text, "\n### {} (`{}`)\n\n", line(&table.label), table.id);
            let width = table.rows.iter().map(|row| row.cells().len()).max().unwrap_or(0).max(2);
            let names: Vec<String> = (0..width)
                .map(|at| ["column", "type", "note"].get(at).map_or((at + 1).to_string(), |name| name.to_string()))
                .collect();
            let _ = writeln!(text, "| {} | key |", names.join(" | "));
            let _ = writeln!(text, "|{}", "---|".repeat(width + 1));
            for row in &table.rows {
                let mut cells: Vec<String> = row.cells().iter().map(|cell| line(cell).replace('|', "\\|")).collect();
                cells.resize(width, String::new());
                let _ = writeln!(text, "| {} | {} |", cells.join(" | "), if row.is_key() { "yes" } else { "" });
            }
        }
        let relations: Vec<_> =
            document.edges.iter().filter(|edge| is_table(&edge.from) || is_table(&edge.to)).collect();
        if !relations.is_empty() {
            text.push_str("\n### Relations\n\n");
            let name = |id: &str| document.node(id).map(|node| says(&conn, node)).unwrap_or_else(|| id.to_string());
            for edge in relations {
                let label = if edge.label.is_empty() { String::new() } else { format!(": {}", line(&edge.label)) };
                let _ = writeln!(text, "- {} -> {}{label}", name(&edge.from), name(&edge.to));
            }
        }
    }

    if document.nodes.iter().any(|node| node.kind != "table" && node.kind != "group") {
        // Wider than tall reads left to right.
        let (width, height) = document
            .nodes
            .iter()
            .fold((0, 0), |(width, height), node| (width.max(node.x + node.width), height.max(node.y + node.height)));
        let _ = write!(text, "\n## Flows\n\n```mermaid\nflowchart {}\n", if width >= height { "LR" } else { "TD" });
        flow(&conn, &document, "", 0, &mut text);
        for edge in document.edges.iter().filter(|edge| !is_table(&edge.from) && !is_table(&edge.to)) {
            let link = match (edge.from_end == "arrow", edge.to_end != "none") {
                (true, _) => "<-->",
                (false, true) => "-->",
                (false, false) => "---",
            };
            let label = if edge.label.is_empty() { String::new() } else { format!("|{}|", quoted(&edge.label)) };
            let _ = writeln!(text, "  {} {link}{label} {}", mermaid_id(&edge.from), mermaid_id(&edge.to));
        }
        text.push_str("```\n");
    }

    for group in document.nodes.iter().filter(|node| !node.mermaid.is_empty()) {
        let _ = write!(
            text,
            "\n## Mermaid `{}` was made from\n\nThe canvas may have changed since.\n\n```mermaid\n{}\n```\n",
            group.id, group.mermaid
        );
    }

    let comments = open["comments"].as_array().cloned().unwrap_or_default();
    if !comments.is_empty() {
        text.push_str("\n## Open comments\n\n");
        for comment in &comments {
            let on = match comment.get("on").and_then(Value::as_str) {
                Some(id) if comment.get("gone").is_some() => format!(" on `{id}` (removed since)"),
                Some(id) => match document.node(id) {
                    Some(node) => format!(" on `{id}` ({})", says(&conn, node)),
                    None => format!(" on arrow `{id}`"),
                },
                None if comment.get("x").is_some() => format!(" at {}, {}", comment["x"], comment["y"]),
                None => String::new(),
            };
            let author = match comment["author"].as_str().unwrap_or("") {
                "" => "the owner",
                author => author,
            };
            let _ = writeln!(
                text,
                "- #{}{on}, by {author}: {}",
                comment["id"],
                line(comment["text"].as_str().unwrap_or(""))
            );
        }
    }

    let tasks: Vec<Value> =
        document.nodes.iter().filter(|node| node.kind == "task").map(|node| node_json(&conn, node)).collect();
    if !tasks.is_empty() {
        text.push_str("\n## Work items\n\n");
        for task in &tasks {
            let _ = match task.get("missing") {
                Some(_) => writeln!(text, "- {} (deleted since)", task["task"].as_str().unwrap_or("?")),
                None => writeln!(
                    text,
                    "- {} {} ({})",
                    task["task"].as_str().unwrap_or("?"),
                    line(task["title"].as_str().unwrap_or("")),
                    task["status"].as_str().unwrap_or("")
                ),
            };
        }
    }
    Ok(json!({ "canvas": key, "name": canvas.name, "handoff": text }))
}
