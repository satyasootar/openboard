//! Sizes and places for nodes that came without them, so an agent that cannot see the board still
//! makes a readable one.
//!
//! Nodes joined by arrows go in layers along the direction (left to right unless the call says
//! down), each layer in the order that keeps arrows short; nodes without arrows go in a grid beside
//! them. A group is laid out by itself first and then placed as one box. New nodes never land on
//! ones that already have a place: they go next to the node an arrow ties them to, or below
//! everything else.

use std::collections::{HashMap, HashSet, VecDeque};

use super::{Document, Node};
use crate::error::CoreError;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub(crate) enum Direction {
    #[default]
    Right,
    Down,
}

impl Direction {
    pub(crate) fn parse(text: &str) -> Result<Self, CoreError> {
        match text.trim().to_lowercase().as_str() {
            "" | "right" | "lr" => Ok(Direction::Right),
            "down" | "td" | "tb" => Ok(Direction::Down),
            other => Err(CoreError::invalid(format!("Direction '{other}' is not one of right, down."))),
        }
    }
}

/// Between two layers, between two nodes of a layer, and between blocks that have nothing to do
/// with each other.
const LAYER_GAP: i64 = 80;
const NODE_GAP: i64 = 40;
const BLOCK_GAP: i64 = 80;
/// Around what a group holds; the top has room for the group's name.
const GROUP_PAD: i64 = 24;
const GROUP_TOP: i64 = 48;

/// Lines and the longest line's characters once `text` wraps at `wrap` characters.
fn wrapped(text: &str, wrap: usize) -> (i64, i64) {
    let mut lines = 0;
    let mut longest = 0;
    for line in text.lines() {
        let characters = line.chars().count();
        lines += characters.div_ceil(wrap).max(1);
        longest = longest.max(characters.min(wrap));
    }
    (lines.max(1) as i64, longest as i64)
}

/// The size a node's content needs, for a node that came without one. The app measures real text;
/// this is the estimate that keeps an agent's board from clipping: 8 px a character, 20 px a line.
pub(crate) fn natural_size(node: &Node) -> (i64, i64) {
    match node.kind.as_str() {
        "shape" => {
            let (lines, longest) = wrapped(&node.text, 28);
            match node.shape.as_str() {
                "diamond" => ((longest * 9 + 90).clamp(150, 340), (lines * 20 + 60).max(90)),
                "ellipse" => ((longest * 8 + 64).clamp(130, 300), (lines * 20 + 40).max(64)),
                _ => ((longest * 8 + 40).clamp(120, 280), (lines * 20 + 28).max(56)),
            }
        }
        "table" => {
            let columns = node.rows.iter().map(|row| row.cells().len()).max().unwrap_or(0);
            let column = |index: usize| {
                let widest = node.rows.iter().filter_map(|row| row.cells().get(index)).map(|cell| cell.chars().count());
                (widest.max().unwrap_or(0) as i64 * 8 + 24).max(64)
            };
            let cells: i64 = (0..columns).map(column).sum();
            let name = node.label.chars().count() as i64 * 8 + 32;
            (cells.max(name).max(160), 36 + node.rows.len().max(1) as i64 * 28)
        }
        "image" => (320, 220),
        "group" => (320, 200),
        "task" => (280, 72),
        _ => {
            let (lines, longest) = wrapped(&node.text, 48);
            ((longest * 8 + 28).clamp(160, 420), (lines * 22 + 20).max(40))
        }
    }
}

#[derive(Clone, Copy)]
struct Rect {
    x: i64,
    y: i64,
    width: i64,
    height: i64,
}

impl Rect {
    fn of(node: &Node) -> Self {
        Rect { x: node.x, y: node.y, width: node.width, height: node.height }
    }

    fn right(&self) -> i64 {
        self.x + self.width
    }

    fn bottom(&self) -> i64 {
        self.y + self.height
    }

    fn touches(&self, other: &Rect) -> bool {
        self.x < other.right() && other.x < self.right() && self.y < other.bottom() && other.y < self.bottom()
    }

    fn around(rects: impl Iterator<Item = Rect>) -> Option<Rect> {
        rects.reduce(|all, rect| {
            let (x, y) = (all.x.min(rect.x), all.y.min(rect.y));
            Rect { x, y, width: all.right().max(rect.right()) - x, height: all.bottom().max(rect.bottom()) - y }
        })
    }
}

/// Gives every node in `unplaced` a place. Groups among them get their size from what they hold.
pub(crate) fn place(document: &mut Document, mut unplaced: HashSet<String>, direction: Direction) {
    if unplaced.is_empty() {
        return;
    }
    let depth = |document: &Document, group: &str| {
        let mut depth = 0;
        let mut at = group;
        while let Some(node) = document.node(at).filter(|_| !at.is_empty() && depth <= document.nodes.len()) {
            depth += 1;
            at = &node.group;
        }
        depth
    };
    // The groups (the canvas itself is "") that hold a node to place, and the groups to place
    // themselves; the deepest first, so a group has its size before the one around it lays it out.
    let mut containers: Vec<(usize, String)> = Vec::new();
    for node in document.nodes.iter().filter(|node| unplaced.contains(&node.id)) {
        let mut wanted = vec![node.group.clone()];
        if node.kind == "group" {
            wanted.push(node.id.clone());
        }
        for container in wanted {
            if !containers.iter().any(|(_, known)| *known == container) {
                containers.push((depth(document, &container), container));
            }
        }
    }
    containers.sort_by_key(|container| std::cmp::Reverse(container.0));
    for (_, container) in containers {
        place_in(document, &container, &mut unplaced, direction);
    }
}

/// The node of `container` that `node` is, or is inside.
fn child_of(document: &Document, node: usize, container: &str) -> Option<usize> {
    let mut at = node;
    for _ in 0..=document.nodes.len() {
        let group = &document.nodes[at].group;
        if group == container {
            return Some(at);
        }
        if group.is_empty() {
            return None;
        }
        at = document.nodes.iter().position(|other| &other.id == group)?;
    }
    None
}

fn shift_inside(document: &mut Document, group: &str, dx: i64, dy: i64) {
    let inside: Vec<usize> =
        (0..document.nodes.len()).filter(|&index| document.is_inside(&document.nodes[index], group)).collect();
    for index in inside {
        document.nodes[index].x += dx;
        document.nodes[index].y += dy;
    }
}

fn place_in(document: &mut Document, container: &str, unplaced: &mut HashSet<String>, direction: Direction) {
    let children: Vec<usize> =
        (0..document.nodes.len()).filter(|&index| document.nodes[index].group == container).collect();
    let (new, placed): (Vec<usize>, Vec<usize>) =
        children.iter().partition(|&&index| unplaced.contains(&document.nodes[index].id));
    let group = document.nodes.iter().position(|node| node.id == container && !container.is_empty());
    let group_is_new = group.is_some_and(|group| unplaced.contains(&document.nodes[group].id));

    if !new.is_empty() {
        // Arrows between the nodes to place decide the layers; one to a node that has its place
        // already says where the block goes.
        let slot: HashMap<usize, usize> = new.iter().enumerate().map(|(slot, &index)| (index, slot)).collect();
        let by_id: HashMap<&str, usize> =
            document.nodes.iter().enumerate().map(|(index, node)| (node.id.as_str(), index)).collect();
        let mut arrows: Vec<(usize, usize)> = Vec::new();
        let mut anchor = None;
        for edge in &document.edges {
            let (Some(&from), Some(&to)) = (by_id.get(edge.from.as_str()), by_id.get(edge.to.as_str())) else {
                continue;
            };
            let (Some(from), Some(to)) = (child_of(document, from, container), child_of(document, to, container))
            else {
                continue;
            };
            match (slot.get(&from), slot.get(&to)) {
                (Some(&a), Some(&b)) if a != b && !arrows.contains(&(a, b)) => arrows.push((a, b)),
                (None, Some(_)) => anchor = anchor.or(Some(from)),
                (Some(_), None) => anchor = anchor.or(Some(to)),
                _ => {}
            }
        }
        let sizes: Vec<(i64, i64)> =
            new.iter().map(|&index| (document.nodes[index].width, document.nodes[index].height)).collect();
        let (places, (width, height)) = layered(&sizes, &arrows, direction);

        let taken: Vec<Rect> = placed.iter().map(|&index| Rect::of(&document.nodes[index])).collect();
        let (mut x, mut y) = match (anchor, Rect::around(taken.iter().copied()), group) {
            (Some(anchor), _, _) => {
                let anchor = Rect::of(&document.nodes[anchor]);
                match direction {
                    Direction::Right => (anchor.right() + LAYER_GAP, anchor.y),
                    Direction::Down => (anchor.x, anchor.bottom() + LAYER_GAP),
                }
            }
            (None, Some(all), _) => match direction {
                Direction::Right => (all.x, all.bottom() + BLOCK_GAP),
                Direction::Down => (all.right() + BLOCK_GAP, all.y),
            },
            (None, None, Some(group)) if !group_is_new => {
                (document.nodes[group].x + GROUP_PAD, document.nodes[group].y + GROUP_TOP)
            }
            (None, None, Some(_)) => (GROUP_PAD, GROUP_TOP),
            (None, None, None) => (0, 0),
        };
        // Beside the node an arrow ties it to, moved along until it is clear of the others. Each
        // step passes one of them, so it ends.
        while let Some(hit) = taken.iter().find(|rect| {
            let margin = NODE_GAP / 2;
            rect.touches(&Rect { x: x - margin, y: y - margin, width: width + 2 * margin, height: height + 2 * margin })
        }) {
            match direction {
                Direction::Right => y = hit.bottom() + NODE_GAP,
                Direction::Down => x = hit.right() + NODE_GAP,
            }
        }
        for (&index, (dx, dy)) in new.iter().zip(places) {
            document.nodes[index].x = x + dx;
            document.nodes[index].y = y + dy;
            unplaced.remove(&document.nodes[index].id);
            if document.nodes[index].kind == "group" {
                // What it holds was laid out from its corner at 0, 0.
                let id = document.nodes[index].id.clone();
                shift_inside(document, &id, x + dx, y + dy);
            }
        }
    }

    let Some(group) = group else { return };
    let Some(held) = Rect::around(children.iter().map(|&index| Rect::of(&document.nodes[index]))) else { return };
    let around = Rect {
        x: held.x - GROUP_PAD,
        y: held.y - GROUP_TOP,
        width: held.width + 2 * GROUP_PAD,
        height: held.height + GROUP_TOP + GROUP_PAD,
    };
    let fitted = if group_is_new && placed.is_empty() {
        // Still to be placed by the group around it: only its size is known, its corner is 0, 0.
        Rect { x: 0, y: 0, width: around.right(), height: around.bottom() }
    } else if group_is_new {
        unplaced.remove(container);
        around
    } else {
        Rect::around([Rect::of(&document.nodes[group]), around].into_iter()).unwrap_or(around)
    };
    let node = &mut document.nodes[group];
    (node.x, node.y, node.width, node.height) = (fitted.x, fitted.y, fitted.width, fitted.height);
}

/// Places for boxes of `sizes` joined by `arrows` (indexes into `sizes`), from 0, 0, and the size of
/// the whole. Longest-path layers along the direction; a loop is cut at its first node; within a
/// layer, boxes follow the middle of the boxes that point at them.
fn layered(sizes: &[(i64, i64)], arrows: &[(usize, usize)], direction: Direction) -> (Vec<(i64, i64)>, (i64, i64)) {
    let count = sizes.len();
    let mut out = vec![Vec::new(); count];
    let mut into = vec![Vec::new(); count];
    for &(from, to) in arrows {
        out[from].push(to);
        into[to].push(from);
    }
    let linked: Vec<bool> = (0..count).map(|index| !out[index].is_empty() || !into[index].is_empty()).collect();
    let mut waiting: Vec<usize> = into.iter().map(Vec::len).collect();
    let mut layer = vec![0usize; count];
    let mut done = vec![false; count];
    let mut queue: VecDeque<usize> = (0..count).filter(|&index| linked[index] && waiting[index] == 0).collect();
    let mut left = linked.iter().filter(|linked| **linked).count();
    while left > 0 {
        let Some(node) = queue.pop_front().or_else(|| (0..count).find(|&index| linked[index] && !done[index])) else {
            break;
        };
        if done[node] {
            continue;
        }
        done[node] = true;
        left -= 1;
        for &next in &out[node] {
            if done[next] {
                continue;
            }
            layer[next] = layer[next].max(layer[node] + 1);
            waiting[next] = waiting[next].saturating_sub(1);
            if waiting[next] == 0 {
                queue.push_back(next);
            }
        }
    }

    let layers = (0..count).filter(|&index| linked[index]).map(|index| layer[index] + 1).max().unwrap_or(0);
    let mut rows: Vec<Vec<usize>> = vec![Vec::new(); layers];
    for index in (0..count).filter(|&index| linked[index]) {
        rows[layer[index]].push(index);
    }
    let mut slot = vec![0.0f64; count];
    for (number, row) in rows.iter_mut().enumerate() {
        if number > 0 {
            let middle = |index: usize| {
                let before: Vec<f64> =
                    into[index].iter().filter(|&&from| layer[from] < number).map(|&from| slot[from]).collect();
                if before.is_empty() { f64::MAX } else { before.iter().sum::<f64>() / before.len() as f64 }
            };
            row.sort_by(|&a, &b| middle(a).total_cmp(&middle(b)));
        }
        for (place, &index) in row.iter().enumerate() {
            slot[index] = place as f64;
        }
    }

    // `along` is the direction's axis, `across` the other.
    let along = |index: usize| if direction == Direction::Right { sizes[index].0 } else { sizes[index].1 };
    let across = |index: usize| if direction == Direction::Right { sizes[index].1 } else { sizes[index].0 };
    let length =
        |row: &[usize]| row.iter().map(|&index| across(index)).sum::<i64>() + NODE_GAP * (row.len() as i64 - 1).max(0);
    let longest = rows.iter().map(|row| length(row)).max().unwrap_or(0);
    let mut places = vec![(0, 0); count];
    let mut start = 0;
    for row in &rows {
        let thick = row.iter().map(|&index| along(index)).max().unwrap_or(0);
        let mut at = (longest - length(row)) / 2;
        for &index in row {
            let on = start + (thick - along(index)) / 2;
            places[index] = if direction == Direction::Right { (on, at) } else { (at, on) };
            at += across(index) + NODE_GAP;
        }
        start += thick + LAYER_GAP;
    }

    // Boxes no arrow touches: a grid, beside the layers.
    let loose: Vec<usize> = (0..count).filter(|&index| !linked[index]).collect();
    if !loose.is_empty() {
        let columns = (loose.len() as f64).sqrt().ceil() as usize;
        let beside = if layers == 0 { 0 } else { longest + BLOCK_GAP };
        let (left, top) = if direction == Direction::Right { (0, beside) } else { (beside, 0) };
        let wide: Vec<i64> = (0..columns)
            .map(|column| loose.iter().skip(column).step_by(columns).map(|&index| sizes[index].0).max().unwrap_or(0))
            .collect();
        let mut y = top;
        for row in loose.chunks(columns) {
            let mut x = left;
            for (column, &index) in row.iter().enumerate() {
                places[index] = (x, y);
                x += wide[column] + NODE_GAP;
            }
            y += row.iter().map(|&index| sizes[index].1).max().unwrap_or(0) + NODE_GAP;
        }
    }
    let width = (0..count).map(|index| places[index].0 + sizes[index].0).max().unwrap_or(0);
    let height = (0..count).map(|index| places[index].1 + sizes[index].1).max().unwrap_or(0);
    (places, (width, height))
}

#[cfg(test)]
mod tests {
    use super::*;

    fn clear(places: &[(i64, i64)], sizes: &[(i64, i64)]) -> bool {
        (0..places.len()).all(|a| {
            (a + 1..places.len()).all(|b| {
                let (first, second) = (
                    Rect { x: places[a].0, y: places[a].1, width: sizes[a].0, height: sizes[a].1 },
                    Rect { x: places[b].0, y: places[b].1, width: sizes[b].0, height: sizes[b].1 },
                );
                !first.touches(&second)
            })
        })
    }

    #[test]
    fn layers_follow_the_arrows_in_either_direction_and_loops_end() {
        let sizes = [(100, 40), (120, 60), (80, 40), (100, 40), (60, 60), (60, 60)];
        // 0 -> 1 -> 3, 0 -> 2 -> 3, 3 -> 0 (a loop); 4 and 5 are loose.
        let arrows = [(0, 1), (1, 3), (0, 2), (2, 3), (3, 0)];
        let (right, (width, height)) = layered(&sizes, &arrows, Direction::Right);
        assert!(right[0].0 + 100 < right[1].0.min(right[2].0) && right[1].0.max(right[2].0) < right[3].0);
        assert!(clear(&right, &sizes), "{right:?}");
        assert!(right[4].1 > right[1].1.max(right[2].1), "loose boxes go below: {right:?}");
        assert!(width > 300 && height > 100);
        let (down, _) = layered(&sizes, &arrows, Direction::Down);
        assert!(down[0].1 + 40 < down[1].1.min(down[2].1) && down[1].1.max(down[2].1) < down[3].1);
        assert!(clear(&down, &sizes), "{down:?}");
        // Nothing joined: a grid.
        let (grid, _) = layered(&sizes, &[], Direction::Right);
        assert!(clear(&grid, &sizes) && grid[0] == (0, 0) && grid[3].1 > 0, "{grid:?}");
        // A long chain and a big loop both end.
        let many: Vec<(i64, i64)> = vec![(50, 50); 3000];
        let chain: Vec<(usize, usize)> = (0..2999).map(|index| (index, index + 1)).chain([(2999, 0)]).collect();
        let (placed, _) = layered(&many, &chain, Direction::Right);
        assert!(placed[2999].0 > placed[1].0);
    }

    #[test]
    fn a_node_added_later_goes_beside_the_node_its_arrow_names_and_never_on_another() {
        let node = |id: &str, x: i64, y: i64| Node {
            id: id.into(),
            kind: "shape".into(),
            x,
            y,
            width: 120,
            height: 60,
            ..Node::default()
        };
        let mut document = Document {
            nodes: vec![node("a", 0, 0), node("b", 200, 0), node("c", 200, 100), node("new", 0, 0), node("far", 0, 0)],
            edges: vec![super::super::Edge {
                id: "e1".into(),
                from: "a".into(),
                to: "new".into(),
                ..Default::default()
            }],
        };
        place(&mut document, HashSet::from(["new".to_string()]), Direction::Right);
        let new = Rect::of(&document.nodes[3]);
        assert_eq!(new.x, 200, "one layer right of a");
        assert!(document.nodes[..3].iter().all(|other| !new.touches(&Rect::of(other))), "{:?}", document.nodes[3]);
        // Without an arrow: below everything that has a place.
        place(&mut document, HashSet::from(["far".to_string()]), Direction::Right);
        let far = Rect::of(&document.nodes[4]);
        assert!(document.nodes[..4].iter().all(|other| far.y >= other.y + other.height), "{:?}", document.nodes[4]);
    }

    #[test]
    fn sizes_come_from_the_content() {
        let shape = |text: &str, shape: &str| Node {
            kind: "shape".into(),
            text: text.into(),
            shape: shape.into(),
            ..Node::default()
        };
        assert_eq!(natural_size(&shape("Start", "")), (120, 56));
        let long = natural_size(&shape("A step with quite a long description that wraps", ""));
        assert!(long.0 <= 280 && long.1 > 56, "{long:?}");
        assert!(natural_size(&shape("Paid?", "diamond")).1 >= 90);
        let table = Node {
            kind: "table".into(),
            label: "users".into(),
            rows: vec![super::super::Row::Cells(vec!["id".into(), "uuid".into()]); 3],
            ..Node::default()
        };
        assert_eq!(natural_size(&table), (160, 36 + 3 * 28));
    }
}
