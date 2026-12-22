//! What a module's progress ring shows; `ui::ring` draws it.

use openboard_core::{Lane, TaskItem, TaskStatus};

/// One part of a ring: the work items in one lane (all the Done lanes count as one part).
pub struct Part {
    pub name: String,
    pub done: bool,
    pub count: usize,
    /// The place of an In Progress lane among them in board order, 0 first; it picks the color.
    pub step: usize,
}

/// The parts in ring order, clockwise from the top, and how many items there are in all: Done, then
/// the In Progress lanes with the one nearest Done first (Testing before In Progress). To Do and
/// Backlog items are the rest of the total: the empty track. Parts without items are left out.
pub fn parts(tasks: &[&TaskItem], lanes: &[Lane]) -> (Vec<Part>, usize) {
    let count = |wanted: &dyn Fn(&TaskItem) -> bool| tasks.iter().filter(|task| wanted(task)).count();
    let done = count(&|task| task.status == TaskStatus::Done);
    let mut parts = vec![Part { name: "Done".into(), done: true, count: done, step: 0 }];
    let mut doing: Vec<&Lane> = lanes.iter().filter(|lane| lane.status == TaskStatus::Doing).collect();
    doing.sort_by_key(|lane| lane.sort_order);
    for (step, lane) in doing.iter().enumerate().rev() {
        let held = count(&|task| task.status == TaskStatus::Doing && task.lane_id == lane.id);
        parts.push(Part { name: lane.name.clone(), done: false, count: held, step });
    }
    // A lane list that is behind the tasks (a failed read) still counts them.
    let unplaced = count(&|task| task.status == TaskStatus::Doing && doing.iter().all(|lane| lane.id != task.lane_id));
    parts.push(Part { name: "In Progress".into(), done: false, count: unplaced, step: 0 });
    parts.retain(|part| part.count > 0);
    (parts, tasks.len())
}

/// "4 Done · 1 Testing · 2 In Progress · 3 not started", for the ring's tooltip.
pub fn summary(parts: &[Part], total: usize) -> String {
    if total == 0 {
        return "No work items".into();
    }
    let mut words: Vec<String> = parts.iter().map(|part| format!("{} {}", part.count, part.name)).collect();
    let rest = total - parts.iter().map(|part| part.count).sum::<usize>();
    if rest > 0 {
        words.push(format!("{rest} not started"));
    }
    words.join(" · ")
}

#[cfg(test)]
mod tests {
    use super::*;
    use openboard_core::ProjectStore;

    #[test]
    fn parts_run_from_done_back_to_the_first_lane_in_progress() {
        let store = ProjectStore::open(":memory:".into()).unwrap();
        let project = store.create_project("Web".into()).unwrap();
        let testing = store.create_lane(project.id.clone(), "Testing".into(), TaskStatus::Doing).unwrap();
        let lanes = store.lanes(project.id.clone()).unwrap();
        let lane =
            |status: TaskStatus| lanes.iter().find(|lane| lane.status == status && lane.id != testing.id).unwrap();
        // The new lane must come after the project's own In Progress lane for the order below.
        assert!(lane(TaskStatus::Doing).sort_order < lanes.iter().find(|l| l.id == testing.id).unwrap().sort_order);
        let mut tasks = Vec::new();
        for (lane_id, count) in [
            (&lane(TaskStatus::Done).id, 4),
            (&testing.id, 1),
            (&lane(TaskStatus::Doing).id, 2),
            (&lane(TaskStatus::Todo).id, 2),
            (&lane(TaskStatus::Backlog).id, 1),
        ] {
            for number in 0..count {
                tasks.push(store.create_task(lane_id.clone(), format!("Item {number}"), false).unwrap());
            }
        }
        let all: Vec<&TaskItem> = tasks.iter().collect();
        let (shown, total) = parts(&all, &lanes);
        let brief: Vec<(&str, bool, usize, usize)> =
            shown.iter().map(|part| (part.name.as_str(), part.done, part.count, part.step)).collect();
        let doing = lane(TaskStatus::Doing).name.as_str();
        assert_eq!(brief, [("Done", true, 4, 0), ("Testing", false, 1, 1), (doing, false, 2, 0)]);
        assert_eq!(total, 10);
        assert_eq!(summary(&shown, total), format!("4 Done · 1 Testing · 2 {doing} · 3 not started"));

        // Items in progress whose lane isn't in the list are still counted.
        let (unplaced, total) = parts(&all, &[]);
        assert_eq!(
            unplaced.iter().map(|part| (part.name.as_str(), part.count)).collect::<Vec<_>>(),
            [("Done", 4), ("In Progress", 3)]
        );
        assert_eq!(summary(&unplaced, total), "4 Done · 3 In Progress · 3 not started");
        assert_eq!(summary(&[], 0), "No work items");
        assert_eq!(summary(&[], 2), "2 not started");
    }
}
