//! Mermaid in: flowchart and erDiagram text becomes nodes and arrows, without positions (the
//! layout places them) and inside one group that keeps the source. Nothing is drawn by Mermaid
//! itself: the result is a canvas like any other, which a person can move and an agent can change.
//! Other kinds of Mermaid are refused with the list of those read.

use std::collections::{HashMap, HashSet};

use serde_json::{Map, Value, json};

use super::layout::Direction;
use crate::error::CoreError;

/// What Mermaid text turns into: `add_nodes` and `add_edges` for an edit, the group first.
pub(crate) struct Diagram {
    pub nodes: Vec<Map<String, Value>>,
    pub edges: Vec<Map<String, Value>>,
    pub direction: Direction,
}

const READ: &str = "flowchart (or graph) and erDiagram";

/// Whether text is Mermaid this reads, by its first line: what a paste in the app asks.
pub(crate) fn is_read(text: &str) -> bool {
    matches!(kind(text), Some(("flowchart" | "graph" | "erDiagram", _)))
}

// The diagram's kind and the rest of its first line.
fn kind(text: &str) -> Option<(&str, &str)> {
    let first = lines(text).next()?;
    let word = first.split_whitespace().next()?;
    Some((word, first[word.len()..].trim()))
}

// The lines that say something: no blanks, no `%%` comments, and not the fence of a Markdown block.
fn lines(text: &str) -> impl Iterator<Item = &str> {
    text.lines().map(str::trim).filter(|line| !line.is_empty() && !line.starts_with("%%") && !line.starts_with("```"))
}

/// Reads Mermaid text. `taken` is the ids the canvas already has: a Mermaid id that is one of them,
/// or isn't an id a canvas takes, gets another.
pub(crate) fn read(text: &str, taken: &HashSet<String>) -> Result<Diagram, CoreError> {
    let Some((word, rest)) = kind(text) else {
        return Err(CoreError::invalid(format!("The Mermaid text is empty. Kinds read: {READ}.")));
    };
    let mut ids = Ids { taken: taken.clone(), given: HashMap::new() };
    let group = ids.free("m");
    let (label, mut diagram) = match word {
        "flowchart" | "graph" => ("Flowchart", flowchart(text, rest, &mut ids, &group)?),
        "erDiagram" => ("ER diagram", er(text, &mut ids, &group)?),
        other => {
            return Err(CoreError::invalid(format!("Mermaid '{other}' is not read. Kinds read: {READ}.")));
        }
    };
    if diagram.nodes.is_empty() {
        return Err(CoreError::invalid("The Mermaid text has no nodes."));
    }
    let source = lines(text).collect::<Vec<_>>().join("\n");
    let holder = json!({ "id": group, "type": "group", "label": label, "mermaid": source });
    diagram.nodes.insert(0, holder.as_object().cloned().unwrap_or_default());
    Ok(diagram)
}

/// Mermaid ids to canvas ids: the same where it can be.
struct Ids {
    taken: HashSet<String>,
    given: HashMap<String, String>,
}

impl Ids {
    fn of(&mut self, mermaid: &str) -> String {
        if let Some(id) = self.given.get(mermaid) {
            return id.clone();
        }
        let mut base: String =
            mermaid.chars().map(|c| if c.is_ascii_alphanumeric() || c == '_' || c == '-' { c } else { '_' }).collect();
        base.truncate(48);
        if base.is_empty() {
            base.push('n');
        }
        let id = if self.taken.contains(&base) { self.free(&format!("{base}_")) } else { base };
        self.taken.insert(id.clone());
        self.given.insert(mermaid.to_string(), id.clone());
        id
    }

    fn free(&mut self, prefix: &str) -> String {
        let id =
            (1..).map(|number| format!("{prefix}{number}")).find(|id| !self.taken.contains(id)).unwrap_or_default();
        self.taken.insert(id.clone());
        id
    }
}

// Text as Mermaid writes it: quotes around it, `<br>` for a new line, `#quot;` for a quote.
fn words(text: &str) -> String {
    let text = text.trim();
    let text = text.strip_prefix('"').and_then(|text| text.strip_suffix('"')).unwrap_or(text);
    text.replace("<br/>", "\n").replace("<br>", "\n").replace("<br />", "\n").replace("#quot;", "\"").trim().to_string()
}

// MARK: Flowchart

struct Flow<'a> {
    ids: &'a mut Ids,
    nodes: Vec<Map<String, Value>>,
    at: HashMap<String, usize>,
    edges: Vec<Map<String, Value>>,
    /// The open subgraphs, the innermost last; under them all, the diagram's own group.
    groups: Vec<String>,
}

impl Flow<'_> {
    /// A node named in a statement: made the first time, in the subgraph it is named in; a later
    /// mention with a shape or text sets them.
    fn node(&mut self, mermaid: &str, shape: Option<(&'static str, String)>) -> String {
        let id = self.ids.of(mermaid);
        let index = match self.at.get(&id) {
            Some(index) => *index,
            None => {
                let group = self.groups.last().cloned().unwrap_or_default();
                let node = json!({ "id": id, "type": "shape", "text": mermaid, "group": group });
                self.nodes.push(node.as_object().cloned().unwrap_or_default());
                self.at.insert(id.clone(), self.nodes.len() - 1);
                self.nodes.len() - 1
            }
        };
        if let Some((shape, text)) = shape {
            self.nodes[index].insert("text".into(), json!(text));
            if shape.is_empty() {
                self.nodes[index].remove("shape");
            } else {
                self.nodes[index].insert("shape".into(), json!(shape));
            }
        }
        id
    }
}

/// The brackets around a node's text, and the shape they stand for here. The longer ones first.
const SHAPES: &[(&str, &str, &str)] = &[
    ("(((", ")))", "ellipse"),
    ("((", "))", "ellipse"),
    ("([", "])", "rounded"),
    ("[[", "]]", ""),
    ("[(", ")]", ""),
    ("[/", "/]", ""),
    ("[/", "\\]", ""),
    ("[\\", "\\]", ""),
    ("[\\", "/]", ""),
    ("{{", "}}", "diamond"),
    ("[", "]", ""),
    ("(", ")", "rounded"),
    ("{", "}", "diamond"),
    (">", "]", ""),
];

fn flowchart(text: &str, heading: &str, ids: &mut Ids, group: &str) -> Result<Diagram, CoreError> {
    let direction = match heading.split_whitespace().next().unwrap_or("").trim_end_matches(';') {
        "LR" | "RL" => Direction::Right,
        _ => Direction::Down,
    };
    let mut flow =
        Flow { ids, nodes: Vec::new(), at: HashMap::new(), edges: Vec::new(), groups: vec![group.to_string()] };
    for line in lines(text).skip(1) {
        for statement in statements(line) {
            let word = statement.split_whitespace().next().unwrap_or("");
            match word {
                "subgraph" => {
                    let rest = statement["subgraph".len()..].trim();
                    // `subgraph id [Title]`, or `subgraph Title`, whose title is its id too.
                    let (name, title) = match rest.find('[') {
                        Some(open) if rest.ends_with(']') => {
                            (rest[..open].trim(), words(&rest[open + 1..rest.len() - 1]))
                        }
                        _ => (rest, words(rest)),
                    };
                    let id = flow.ids.of(if name.is_empty() { "subgraph" } else { name });
                    let parent = flow.groups.last().cloned().unwrap_or_default();
                    let node = json!({ "id": id, "type": "group", "label": title, "group": parent });
                    flow.nodes.push(node.as_object().cloned().unwrap_or_default());
                    flow.at.insert(id.clone(), flow.nodes.len() - 1);
                    flow.groups.push(id);
                }
                "end" => {
                    if flow.groups.len() > 1 {
                        flow.groups.pop();
                    }
                }
                // How it looks and what a click does: not what a canvas keeps.
                "direction" | "style" | "classDef" | "class" | "click" | "linkStyle" | "accTitle" | "accDescr" => {}
                _ => statement_of(&mut flow, statement)?,
            }
        }
    }
    Ok(Diagram { nodes: flow.nodes, edges: flow.edges, direction })
}

/// The statements of a line, which `;` parts: not one inside quotes, where `#quot;` has it.
fn statements(line: &str) -> Vec<&str> {
    let mut parts = Vec::new();
    let (mut start, mut quoted) = (0, false);
    for (at, c) in line.char_indices() {
        match c {
            '"' => quoted = !quoted,
            ';' if !quoted => {
                parts.push(line[start..at].trim());
                start = at + 1;
            }
            _ => {}
        }
    }
    parts.push(line[start..].trim());
    parts.retain(|part| !part.is_empty());
    parts
}

/// One statement: nodes, and the links between them (`A --> B & C -->|yes| D`).
fn statement_of(flow: &mut Flow, statement: &str) -> Result<(), CoreError> {
    let wrong = |what: &str| CoreError::invalid(format!("Mermaid line '{statement}': {what}."));
    let mut rest = statement;
    let mut before: Vec<String> = Vec::new();
    let mut link: Option<Link> = None;
    loop {
        // The nodes on this side of a link: one, or several joined by `&`.
        let mut here = Vec::new();
        loop {
            let (id, after) = node_of(flow, rest).ok_or_else(|| wrong("a node is expected"))?;
            here.push(id);
            rest = after.trim_start();
            match rest.strip_prefix('&') {
                Some(after) => rest = after.trim_start(),
                None => break,
            }
        }
        if let Some(link) = link.take() {
            for from in &before {
                for to in &here {
                    let mut edge = Map::new();
                    edge.insert("fromNode".into(), json!(from));
                    edge.insert("toNode".into(), json!(to));
                    if !link.label.is_empty() {
                        edge.insert("label".into(), json!(link.label));
                    }
                    if link.back {
                        edge.insert("fromEnd".into(), json!("arrow"));
                    }
                    if !link.head {
                        edge.insert("toEnd".into(), json!("none"));
                    }
                    flow.edges.push(edge);
                }
            }
        }
        if rest.is_empty() {
            return Ok(());
        }
        let (found, after) = link_of(rest).ok_or_else(|| wrong("an arrow such as --> is expected"))?;
        link = Some(found);
        rest = after.trim_start();
        before = here;
    }
}

/// A node at the start of text: its id, and its text in brackets if it has one.
fn node_of<'a>(flow: &mut Flow, text: &'a str) -> Option<(String, &'a str)> {
    let end = text.find(|c: char| !(c.is_alphanumeric() || c == '_')).unwrap_or(text.len());
    if end == 0 {
        return None;
    }
    let (name, mut rest) = text.split_at(end);
    let mut shape = None;
    for (open, close, kind) in SHAPES {
        let Some(inside) = rest.strip_prefix(open) else { continue };
        // Quoted text may hold the closing bracket itself.
        let quoted = inside.trim_start().starts_with('"');
        let skip = if quoted {
            inside.trim_start()[1..].find('"').map(|at| at + 2 + inside.len() - inside.trim_start().len())
        } else {
            Some(0)
        };
        let Some(at) = skip.and_then(|skip| inside[skip..].find(close).map(|at| at + skip)) else { continue };
        shape = Some((*kind, words(&inside[..at])));
        rest = &inside[at + close.len()..];
        break;
    }
    // `:::name` gives it a class, which is looks.
    if let Some(class) = rest.strip_prefix(":::") {
        let end = class.find(|c: char| !(c.is_alphanumeric() || c == '_' || c == '-')).unwrap_or(class.len());
        rest = &class[end..];
    }
    Some((flow.node(name, shape), rest))
}

struct Link {
    label: String,
    /// An arrowhead at the end, and one at the start.
    head: bool,
    back: bool,
}

// The run of characters a link is made of, at the start of text.
fn run(text: &str) -> &str {
    let end = text.find(|c: char| !matches!(c, '-' | '=' | '.' | '<' | '>')).unwrap_or(text.len());
    // `--o` and `--x` end in a circle or a cross: an end like an arrowhead here.
    let marked = text[end..].starts_with(['o', 'x'])
        && end >= 2
        && !text[..end].ends_with('>')
        && text[end + 1..].starts_with([' ', '|', '\t']);
    &text[..if marked { end + 1 } else { end }]
}

/// A link at the start of text: `-->`, `---`, `-.->`, `==>`, `<-->`, with its text either in the
/// middle (`-- yes -->`) or after it between bars (`-->|yes|`).
fn link_of(text: &str) -> Option<(Link, &str)> {
    let first = run(text);
    if first.len() < 2 {
        return None;
    }
    let mut rest = &text[first.len()..];
    let mut label = String::new();
    let mut last = first;
    // `--`, `==`, and `-.` open a link with its text in the middle.
    let whole = first.ends_with(['>', 'o', 'x']) || (first.len() >= 3 && !first.ends_with('.'));
    if !whole {
        // `-- text -->`: the text runs to the next run of link characters.
        let at = ["--", "==", ".-", "-."].iter().filter_map(|mark| rest.find(mark)).min()?;
        label = words(&rest[..at]);
        last = run(&rest[at..]);
        rest = &rest[at + last.len()..];
    }
    if let Some(inside) = rest.trim_start().strip_prefix('|') {
        let at = inside.find('|')?;
        label = words(&inside[..at]);
        rest = &inside[at + 1..];
    }
    Some((Link { label, head: last.ends_with(['>', 'o', 'x']), back: first.starts_with('<') }, rest))
}

// MARK: erDiagram

/// How many of an entity a relation's end takes, as people write it.
fn cardinality(mark: &str) -> &'static str {
    match mark {
        "||" => "1",
        "|o" | "o|" => "0..1",
        "}|" | "|{" => "1..n",
        "}o" | "o{" => "0..n",
        _ => "",
    }
}

fn er(text: &str, ids: &mut Ids, group: &str) -> Result<Diagram, CoreError> {
    let mut nodes: Vec<Map<String, Value>> = Vec::new();
    let mut at: HashMap<String, usize> = HashMap::new();
    let mut edges = Vec::new();
    let mut table = |ids: &mut Ids, nodes: &mut Vec<Map<String, Value>>, name: &str| -> usize {
        let id = ids.of(name);
        *at.entry(id.clone()).or_insert_with(|| {
            let node = json!({ "id": id, "type": "table", "label": name, "rows": [], "group": group });
            nodes.push(node.as_object().cloned().unwrap_or_default());
            nodes.len() - 1
        })
    };
    let mut open: Option<usize> = None;
    for line in lines(text).skip(1) {
        if let Some(index) = open {
            if line.starts_with('}') {
                open = None;
                continue;
            }
            // `type name PK, FK "comment"`: the name first, as a table shows it.
            let line = line.split('"').next().unwrap_or(line);
            let mut parts = line.split_whitespace();
            let (Some(kind), Some(name)) = (parts.next(), parts.next()) else {
                return Err(CoreError::invalid(format!("Mermaid line '{line}': a column is 'type name'.")));
            };
            let keys: Vec<&str> = parts.flat_map(|part| part.split(',')).filter(|part| !part.is_empty()).collect();
            let mut cells = vec![json!(name), json!(kind)];
            let others: Vec<&str> = keys.iter().copied().filter(|key| *key != "PK").collect();
            if !others.is_empty() {
                cells.push(json!(others.join(", ")));
            }
            let row = if keys.contains(&"PK") { json!({ "cells": cells, "key": true }) } else { json!(cells) };
            if let Some(Value::Array(rows)) = nodes[index].get_mut("rows") {
                rows.push(row);
            }
            continue;
        }
        if let Some(name) = line.strip_suffix('{') {
            open = Some(table(ids, &mut nodes, name.trim()));
            continue;
        }
        // `CUSTOMER ||--o{ ORDER : places`
        let (ends, label) = line.split_once(':').unwrap_or((line, ""));
        let parts: Vec<&str> = ends.split_whitespace().collect();
        match parts.as_slice() {
            [name] => {
                table(ids, &mut nodes, name);
            }
            [from, relation, to] => {
                let Some((left, right)) = relation.split_once("--").or_else(|| relation.split_once("..")) else {
                    return Err(CoreError::invalid(format!(
                        "Mermaid line '{line}': a relation is like 'A ||--o{{ B : places'."
                    )));
                };
                let from = table(ids, &mut nodes, from);
                let to = table(ids, &mut nodes, to);
                let (from, to) = (nodes[from]["id"].clone(), nodes[to]["id"].clone());
                // "1 places 0..n": how many on each side, around what the relation is called.
                let name = words(label);
                let says: Vec<&str> = [cardinality(left), name.as_str(), cardinality(right)]
                    .into_iter()
                    .filter(|part| !part.is_empty())
                    .collect();
                let edge = json!({ "fromNode": from, "toNode": to, "label": says.join(" "), "toEnd": "none" });
                edges.push(edge.as_object().cloned().unwrap_or_default());
            }
            _ => {
                return Err(CoreError::invalid(format!(
                    "Mermaid line '{line}': an entity is 'NAME {{', a relation 'A ||--o{{ B : places'."
                )));
            }
        }
    }
    Ok(Diagram { nodes, edges, direction: Direction::Right })
}

#[cfg(test)]
mod tests {
    use super::*;

    fn text(value: &Value) -> &str {
        value.as_str().unwrap_or("")
    }

    #[test]
    fn a_flowchart_becomes_shapes_a_group_and_labeled_arrows() {
        let source = "```mermaid\nflowchart LR\n  %% the happy path\n  A[Cart] --> B{Paid?}\n  B -->|yes| C((Done))\n  B -- no --> D(\"Ask [again]\")\n  subgraph ship [Shipping]\n    E([Pack]) -.-> F[/Send/]\n  end\n  C --> E; D --- A\n  X & Y ==> Z:::big\n  F <--> A\n  style A fill:#f9f\n```";
        assert!(is_read(source));
        let diagram = read(source, &HashSet::new()).unwrap();
        assert!(matches!(diagram.direction, Direction::Right));
        let by_id: HashMap<&str, &Map<String, Value>> =
            diagram.nodes.iter().map(|node| (text(&node["id"]), node)).collect();
        // One group holds it all and keeps the source, without the fence and the comment.
        let holder = by_id["m1"];
        assert_eq!((text(&holder["type"]), text(&holder["label"])), ("group", "Flowchart"));
        assert!(text(&holder["mermaid"]).starts_with("flowchart LR\nA[Cart] --> B{Paid?}"));
        let shape = |id: &str| by_id[id].get("shape").map(text).unwrap_or("");
        assert_eq!((text(&by_id["A"]["text"]), shape("A"), text(&by_id["A"]["group"])), ("Cart", "", "m1"));
        assert_eq!((text(&by_id["B"]["text"]), shape("B")), ("Paid?", "diamond"));
        assert_eq!((text(&by_id["C"]["text"]), shape("C")), ("Done", "ellipse"));
        assert_eq!((text(&by_id["D"]["text"]), shape("D")), ("Ask [again]", "rounded"));
        assert_eq!(
            (text(&by_id["ship"]["type"]), text(&by_id["ship"]["label"]), text(&by_id["ship"]["group"])),
            ("group", "Shipping", "m1")
        );
        assert_eq!((text(&by_id["E"]["group"]), shape("E"), text(&by_id["F"]["text"])), ("ship", "rounded", "Send"));
        // A node without text shows its id.
        assert_eq!(text(&by_id["X"]["text"]), "X");
        let arrows: Vec<String> = diagram
            .edges
            .iter()
            .map(|edge| {
                let label = edge.get("label").map(text).unwrap_or("");
                let ends = format!(
                    "{}{}",
                    edge.get("fromEnd").map(text).unwrap_or(""),
                    edge.get("toEnd").map(text).unwrap_or("")
                );
                format!("{}>{} {label} {ends}", text(&edge["fromNode"]), text(&edge["toNode"])).trim_end().to_string()
            })
            .collect();
        assert_eq!(arrows, ["A>B", "B>C yes", "B>D no", "E>F", "C>E", "D>A  none", "X>Z", "Y>Z", "F>A  arrow"]);
    }

    #[test]
    fn an_er_diagram_becomes_tables_with_columns_and_relation_labels() {
        let source = "erDiagram\n  CUSTOMER ||--o{ ORDER : places\n  ORDER ||--|{ LINE-ITEM : \"is made of\"\n  CUSTOMER {\n    uuid id PK\n    string email UK \"unique\"\n  }\n  ORDER {\n    uuid id PK\n    uuid customer_id FK\n  }\n  ADDRESS\n";
        let diagram = read(source, &HashSet::new()).unwrap();
        let tables: Vec<(&str, String)> = diagram.nodes[1..]
            .iter()
            .map(|node| (text(&node["label"]), serde_json::to_string(&node["rows"]).unwrap()))
            .collect();
        assert_eq!(
            tables,
            [
                ("CUSTOMER", r#"[{"cells":["id","uuid"],"key":true},["email","string","UK"]]"#.to_string()),
                ("ORDER", r#"[{"cells":["id","uuid"],"key":true},["customer_id","uuid","FK"]]"#.to_string()),
                ("LINE-ITEM", "[]".to_string()),
                ("ADDRESS", "[]".to_string()),
            ]
        );
        assert_eq!(text(&diagram.nodes[0]["label"]), "ER diagram");
        let relations: Vec<(&str, &str, &str, &str)> = diagram
            .edges
            .iter()
            .map(|edge| (text(&edge["fromNode"]), text(&edge["toNode"]), text(&edge["label"]), text(&edge["toEnd"])))
            .collect();
        assert_eq!(
            relations,
            [("CUSTOMER", "ORDER", "1 places 0..n", "none"), ("ORDER", "LINE-ITEM", "1 is made of 1..n", "none")]
        );
    }

    #[test]
    fn other_kinds_are_refused_with_those_read_and_taken_ids_get_another() {
        for (source, says) in [
            (
                "sequenceDiagram\n  A->>B: hi",
                "Mermaid 'sequenceDiagram' is not read. Kinds read: flowchart (or graph) and erDiagram.",
            ),
            ("  \n%% nothing\n", "The Mermaid text is empty"),
            ("flowchart TD\n", "has no nodes"),
            ("graph TD\n  A --> ", "a node is expected"),
            ("graph TD\n  A B", "an arrow such as --> is expected"),
            ("erDiagram\n  A likes B", "a relation is like"),
        ] {
            let error = read(source, &HashSet::new()).err().map(|error| error.to_string()).unwrap_or_default();
            assert!(error.contains(says), "{source}: {error}");
        }
        assert!(!is_read("sequenceDiagram\n  A->>B: hi") && !is_read("Just a note") && is_read("graph TD\nA-->B"));
        let taken: HashSet<String> = ["A", "m1", "A_1"].into_iter().map(String::from).collect();
        let diagram = read("graph TD\n  A --> B", &taken).unwrap();
        let ids: Vec<&str> = diagram.nodes.iter().map(|node| text(&node["id"])).collect();
        assert_eq!(ids, ["m2", "A_2", "B"]);
        assert!(matches!(diagram.direction, Direction::Down));
        assert_eq!(text(&diagram.edges[0]["fromNode"]), "A_2");
    }
}
