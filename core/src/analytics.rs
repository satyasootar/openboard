//! The numbers of a project's Analytics panel, counted in one place so every app shows the same.
//!
//! [`analytics`] takes the project's work items (archived ones are left out before it is called),
//! its lanes, labels, and modules, the moment it is, and the clock's offset from UTC, and answers
//! everything the panel shows: the counts, what was created and finished in each of the last
//! twelve weeks and months, and the open and done items by priority, type, label, module, and lane.

use serde::Serialize;

use crate::model::{Lane, Module, Priority, TaskItem, TaskKind, TaskLabel, TaskStatus};

const DAY_MS: i64 = 86_400_000;

/// How many weeks, and months, the two series go back, the current one included.
pub const ANALYTICS_PERIODS: usize = 12;

/// One week or month: its first day as `YYYY-MM-DD`, and the items created and finished in it.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, uniffi::Record)]
pub struct AnalyticsPeriod {
    pub start: String,
    pub created: u32,
    pub done: u32,
}

/// One bar of a breakdown: a priority, a type, a label, a module, or a lane, with its open and done
/// items. `key` is the value's name in the data (`urgent`, `bug`) or the label's, module's, or
/// lane's id, and empty for the items without one ("No label").
#[derive(Debug, Clone, PartialEq, Eq, Serialize, uniffi::Record)]
pub struct AnalyticsSlice {
    pub key: String,
    pub name: String,
    pub open: u32,
    pub done: u32,
}

/// One arc of a module's progress ring: the Done items, or the items of one In Progress lane.
/// `step` numbers the In Progress lanes in board order, 0 first; the apps color by it.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, uniffi::Record)]
pub struct AnalyticsProgressPart {
    pub name: String,
    pub status: TaskStatus,
    pub count: u32,
    pub step: u32,
}

/// A module's progress, counted like its ring in the sidebar: `parts` clockwise from the top (Done,
/// then the In Progress lanes with the one nearest Done first; parts without items are left out),
/// and what hasn't started is the rest of `total`.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, uniffi::Record)]
pub struct AnalyticsModule {
    pub id: String,
    pub name: String,
    pub total: u32,
    pub done: u32,
    pub parts: Vec<AnalyticsProgressPart>,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, uniffi::Record)]
pub struct Analytics {
    pub total: u32,
    pub backlog: u32,
    pub todo: u32,
    pub doing: u32,
    pub done: u32,
    /// Items that aren't done and whose due date is before today.
    pub overdue: u32,
    /// The last twelve weeks, oldest first; a week starts on Monday.
    pub weekly: Vec<AnalyticsPeriod>,
    /// The last twelve months, oldest first.
    pub monthly: Vec<AnalyticsPeriod>,
    /// Urgent, High, Medium, Low, No priority: always all five.
    pub by_priority: Vec<AnalyticsSlice>,
    /// Task, Bug, Feature, Improvement: always all four.
    pub by_type: Vec<AnalyticsSlice>,
    /// Every label in the project's order, then "No label" when an item has none. An item with two
    /// labels counts under both, so these can add up to more than the total.
    pub by_label: Vec<AnalyticsSlice>,
    /// Every module in the project's order, then "No module" when an item has none.
    pub by_module: Vec<AnalyticsSlice>,
    /// Every lane in board order.
    pub by_lane: Vec<AnalyticsSlice>,
    /// Every module that isn't archived, in the project's order, with its progress ring.
    pub modules: Vec<AnalyticsModule>,
}

/// Days since 1970-01-01 to a year, month, and day (Howard Hinnant's `civil_from_days`).
fn civil(days: i64) -> (i64, i64, i64) {
    let z = days + 719_468;
    let era = z.div_euclid(146_097);
    let doe = z.rem_euclid(146_097);
    let yoe = (doe - doe / 1_460 + doe / 36_524 - doe / 146_096) / 365;
    let doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    let mp = (5 * doy + 2) / 153;
    let day = doy - (153 * mp + 2) / 5 + 1;
    let month = if mp < 10 { mp + 3 } else { mp - 9 };
    (yoe + era * 400 + i64::from(month <= 2), month, day)
}

fn date(year: i64, month: i64, day: i64) -> String {
    format!("{year:04}-{month:02}-{day:02}")
}

/// The Monday-based week a day is in, counted from the week of 1970-01-01 (a Thursday).
fn week_of(day: i64) -> i64 {
    (day + 3).div_euclid(7)
}

fn month_of(day: i64) -> i64 {
    let (year, month, _) = civil(day);
    year * 12 + month - 1
}

fn slice(key: &str, name: &str, tasks: &[&TaskItem]) -> AnalyticsSlice {
    let done = tasks.iter().filter(|task| task.status == TaskStatus::Done).count();
    AnalyticsSlice { key: key.into(), name: name.into(), open: (tasks.len() - done) as u32, done: done as u32 }
}

/// Counts `tasks` for the Analytics panel. `now` is in milliseconds since 1970 (UTC), and
/// `utc_offset_minutes` is the local clock's offset from UTC, so days, weeks, and months are the
/// user's own. Archived items in `tasks` are not counted.
// ponytail: one offset for the whole range, so around a daylight saving change an item made within
// an hour of midnight can fall in the neighboring day; a time zone table if that ever matters.
pub fn analytics(
    tasks: &[TaskItem],
    lanes: &[Lane],
    labels: &[TaskLabel],
    modules: &[Module],
    now: i64,
    utc_offset_minutes: i32,
) -> Analytics {
    let tasks: Vec<&TaskItem> = tasks.iter().filter(|task| task.archived_at.is_none()).collect();
    let offset = i64::from(utc_offset_minutes) * 60_000;
    let day_of = |at: i64| (at + offset).div_euclid(DAY_MS);
    let today = day_of(now);
    let (year, month, day) = civil(today);
    let today_text = date(year, month, day);
    let count = |status: TaskStatus| tasks.iter().filter(|task| task.status == status).count() as u32;
    let overdue = tasks
        .iter()
        .filter(|task| {
            task.status != TaskStatus::Done && task.due_date.as_deref().is_some_and(|due| due < today_text.as_str())
        })
        .count() as u32;

    // What was created and finished in each period. A finished item counts in the period it was
    // finished in; one that was reopened has no `completed_at` and counts as created only.
    let series = |period_of: &dyn Fn(i64) -> i64, start_of: &dyn Fn(i64) -> String| {
        let first = period_of(today) - (ANALYTICS_PERIODS as i64 - 1);
        let mut periods: Vec<AnalyticsPeriod> = (0..ANALYTICS_PERIODS as i64)
            .map(|index| AnalyticsPeriod { start: start_of(first + index), created: 0, done: 0 })
            .collect();
        for task in &tasks {
            if let Ok(index) = usize::try_from(period_of(day_of(task.created_at)) - first)
                && let Some(period) = periods.get_mut(index)
            {
                period.created += 1;
            }
            if task.status == TaskStatus::Done
                && let Some(completed) = task.completed_at
                && let Ok(index) = usize::try_from(period_of(day_of(completed)) - first)
                && let Some(period) = periods.get_mut(index)
            {
                period.done += 1;
            }
        }
        periods
    };
    let weekly = series(&week_of, &|week| {
        let (year, month, day) = civil(week * 7 - 3);
        date(year, month, day)
    });
    let monthly = series(&month_of, &|month| date(month.div_euclid(12), month.rem_euclid(12) + 1, 1));

    let with = |keep: &dyn Fn(&TaskItem) -> bool| tasks.iter().copied().filter(|task| keep(task)).collect::<Vec<_>>();
    let by_priority = [
        (Priority::Urgent, "urgent", "Urgent"),
        (Priority::High, "high", "High"),
        (Priority::Medium, "medium", "Medium"),
        (Priority::Low, "low", "Low"),
        (Priority::NoPriority, "none", "No priority"),
    ]
    .iter()
    .map(|(priority, key, name)| slice(key, name, &with(&|task| task.priority == *priority)))
    .collect();
    let by_type = [
        (TaskKind::Task, "task", "Task"),
        (TaskKind::Bug, "bug", "Bug"),
        (TaskKind::Feature, "feature", "Feature"),
        (TaskKind::Improvement, "improvement", "Improvement"),
    ]
    .iter()
    .map(|(kind, key, name)| slice(key, name, &with(&|task| task.kind == *kind)))
    .collect();

    let mut by_label: Vec<AnalyticsSlice> = labels
        .iter()
        .map(|label| slice(&label.id, &label.name, &with(&|task| task.label_ids.contains(&label.id))))
        .collect();
    // A label id the project no longer has counts as no label, so nothing goes missing.
    let unlabeled = with(&|task| !task.label_ids.iter().any(|id| labels.iter().any(|label| &label.id == id)));
    if !unlabeled.is_empty() {
        by_label.push(slice("", "No label", &unlabeled));
    }
    let mut by_module: Vec<AnalyticsSlice> = modules
        .iter()
        .map(|module| slice(&module.id, &module.name, &with(&|task| task.module_id.as_ref() == Some(&module.id))))
        .collect();
    let without_module =
        with(&|task| !task.module_id.as_ref().is_some_and(|id| modules.iter().any(|module| &module.id == id)));
    if !without_module.is_empty() {
        by_module.push(slice("", "No module", &without_module));
    }
    let by_lane =
        lanes.iter().map(|lane| slice(&lane.id, &lane.name, &with(&|task| task.lane_id == lane.id))).collect();

    let mut doing: Vec<&Lane> = lanes.iter().filter(|lane| lane.status == TaskStatus::Doing).collect();
    doing.sort_by_key(|lane| lane.sort_order);
    let module_progress = modules
        .iter()
        .filter(|module| !module.archived)
        .map(|module| {
            let own = with(&|task| task.module_id.as_ref() == Some(&module.id));
            let in_status = |status: TaskStatus| own.iter().filter(|task| task.status == status).count() as u32;
            let done = in_status(TaskStatus::Done);
            let mut parts = Vec::new();
            if done > 0 {
                parts.push(AnalyticsProgressPart {
                    name: "Done".into(),
                    status: TaskStatus::Done,
                    count: done,
                    step: 0,
                });
            }
            let mut placed = 0;
            for (step, lane) in doing.iter().enumerate().rev() {
                let count =
                    own.iter().filter(|task| task.status == TaskStatus::Doing && task.lane_id == lane.id).count()
                        as u32;
                placed += count;
                if count > 0 {
                    parts.push(AnalyticsProgressPart {
                        name: lane.name.clone(),
                        status: TaskStatus::Doing,
                        count,
                        step: step as u32,
                    });
                }
            }
            // A lane list that is behind the tasks still counts them.
            let unplaced = in_status(TaskStatus::Doing) - placed;
            if unplaced > 0 {
                parts.push(AnalyticsProgressPart {
                    name: "In Progress".into(),
                    status: TaskStatus::Doing,
                    count: unplaced,
                    step: 0,
                });
            }
            AnalyticsModule { id: module.id.clone(), name: module.name.clone(), total: own.len() as u32, done, parts }
        })
        .collect();

    Analytics {
        total: tasks.len() as u32,
        backlog: count(TaskStatus::Backlog),
        todo: count(TaskStatus::Todo),
        doing: count(TaskStatus::Doing),
        done: count(TaskStatus::Done),
        overdue,
        weekly,
        monthly,
        by_priority,
        by_type,
        by_label,
        by_module,
        by_lane,
        modules: module_progress,
    }
}

#[cfg(test)]
mod tests {
    use serde_json::json;

    use super::*;

    /// Milliseconds at noon UTC of a day given as (year, month, day), by counting days the slow way.
    fn noon(year: i64, month: i64, day: i64) -> i64 {
        let days = (0..).find(|days| civil(*days) == (year, month, day)).unwrap();
        days * DAY_MS + DAY_MS / 2
    }

    fn task(id: &str, status: &str, extra: serde_json::Value) -> TaskItem {
        let mut value = json!({
            "id": id, "project_id": "p", "lane_id": status, "title": id, "status": status, "priority": "none",
            "sort_order": 0, "created_at": noon(2026, 12, 23),
        });
        for (key, field) in extra.as_object().unwrap() {
            value[key] = field.clone();
        }
        serde_json::from_value(value).unwrap()
    }

    fn lanes() -> Vec<Lane> {
        ["backlog", "todo", "doing", "done"]
            .iter()
            .enumerate()
            .map(|(index, status)| {
                serde_json::from_value(json!({
                    "id": status, "project_id": "p", "name": status.to_uppercase(), "status": status, "sort_order": index,
                }))
                .unwrap()
            })
            .collect()
    }

    fn label(id: &str) -> TaskLabel {
        serde_json::from_value(json!({"id": id, "project_id": "p", "name": id, "color": "blue", "sort_order": 0}))
            .unwrap()
    }

    fn module(id: &str) -> Module {
        serde_json::from_value(json!({"id": id, "project_id": "p", "name": id, "sort_order": 0})).unwrap()
    }

    #[test]
    fn civil_dates_and_weeks() {
        assert_eq!(civil(0), (1970, 1, 1));
        assert_eq!(civil(-1), (1969, 12, 31));
        assert_eq!(civil(noon(2024, 2, 29) / DAY_MS), (2024, 2, 29));
        assert_eq!(civil(noon(2026, 12, 31) / DAY_MS + 1), (2027, 1, 1));
        // 2026-12-21 is a Monday: it starts a week, and the Sunday before is in the week before.
        let monday = noon(2026, 12, 21) / DAY_MS;
        assert_eq!(week_of(monday), week_of(monday + 6));
        assert_eq!(week_of(monday - 1) + 1, week_of(monday));
        assert_eq!(civil(week_of(monday + 3) * 7 - 3), (2026, 12, 21));
    }

    #[test]
    fn counts_by_status_and_overdue_without_archived_items() {
        let now = noon(2026, 12, 23);
        let tasks = vec![
            task("b", "backlog", json!({})),
            task("t1", "todo", json!({"due_date": "2026-12-22"})),
            task("t2", "todo", json!({"due_date": "2026-12-23"})),
            task("d", "doing", json!({"due_date": "2026-01-01"})),
            task("done", "done", json!({"due_date": "2026-01-01", "completed_at": now})),
            task("gone", "todo", json!({"due_date": "2026-01-01", "archived_at": now})),
        ];
        let answer = analytics(&tasks, &lanes(), &[], &[], now, 0);
        assert_eq!(
            (answer.total, answer.backlog, answer.todo, answer.doing, answer.done, answer.overdue),
            (5, 1, 2, 1, 1, 2)
        );
        // Due today is not overdue; a done item never is.
        assert_eq!(analytics(&[], &lanes(), &[], &[], now, 0).total, 0);
    }

    #[test]
    fn today_follows_the_local_clock() {
        // 23:30 UTC on the 22nd is already the 23rd at +05:30: an item due on the 22nd is overdue there.
        let now = noon(2026, 12, 22) + 11 * 3_600_000 + 30 * 60_000;
        let tasks = vec![task("t", "todo", json!({"due_date": "2026-12-22"}))];
        assert_eq!(analytics(&tasks, &lanes(), &[], &[], now, 0).overdue, 0);
        assert_eq!(analytics(&tasks, &lanes(), &[], &[], now, 330).overdue, 1);
        // And the week: late on Sunday the 20th in UTC is Monday the 21st at +05:30.
        let sunday_night = noon(2026, 12, 20) + 11 * 3_600_000;
        let made = vec![task("m", "todo", json!({"created_at": sunday_night}))];
        let here = analytics(&made, &lanes(), &[], &[], now, 330);
        assert_eq!(here.weekly.last().unwrap().created, 1);
        let utc = analytics(&made, &lanes(), &[], &[], now, 0);
        assert_eq!((utc.weekly[10].created, utc.weekly[11].created), (1, 0));
    }

    #[test]
    fn created_and_done_by_week_and_month() {
        let now = noon(2026, 12, 23);
        let tasks = vec![
            task("this-week", "todo", json!({"created_at": noon(2026, 12, 21)})),
            task("last-week", "done", json!({"created_at": noon(2026, 12, 14), "completed_at": noon(2026, 12, 22)})),
            // Three weeks ago; nothing was made two weeks ago.
            task("older", "done", json!({"created_at": noon(2026, 11, 30), "completed_at": noon(2026, 12, 4)})),
            // Finished once and moved back: no completion counts.
            task("reopened", "doing", json!({"created_at": noon(2026, 12, 1), "completed_at": null})),
            // Before the twelve weeks, inside the twelve months.
            task("spring", "done", json!({"created_at": noon(2026, 3, 10), "completed_at": noon(2026, 3, 31)})),
            // Before both.
            task("ancient", "done", json!({"created_at": noon(2025, 6, 1), "completed_at": noon(2025, 6, 2)})),
            task(
                "archived",
                "done",
                json!({"created_at": noon(2026, 12, 21), "completed_at": now, "archived_at": now}),
            ),
        ];
        let answer = analytics(&tasks, &lanes(), &[], &[], now, 0);
        assert_eq!(answer.weekly.len(), ANALYTICS_PERIODS);
        let weeks: Vec<(&str, u32, u32)> =
            answer.weekly.iter().rev().take(5).map(|week| (week.start.as_str(), week.created, week.done)).collect();
        assert_eq!(
            weeks,
            vec![
                ("2026-12-21", 1, 1),
                ("2026-12-14", 1, 0),
                ("2026-12-07", 0, 0),
                ("2026-11-30", 2, 1),
                ("2026-11-23", 0, 0),
            ]
        );
        assert_eq!(answer.weekly[0].start, "2026-10-05");
        assert_eq!(answer.weekly.iter().map(|week| week.created).sum::<u32>(), 4);

        assert_eq!(answer.monthly.len(), ANALYTICS_PERIODS);
        assert_eq!(answer.monthly[0].start, "2026-01-01");
        let months: Vec<(&str, u32, u32)> = answer
            .monthly
            .iter()
            .filter(|month| month.created + month.done > 0)
            .map(|month| (month.start.as_str(), month.created, month.done))
            .collect();
        assert_eq!(months, vec![("2026-03-01", 1, 1), ("2026-11-01", 1, 0), ("2026-12-01", 3, 2)]);
    }

    #[test]
    fn the_twelve_months_cross_a_year() {
        let answer = analytics(&[], &lanes(), &[], &[], noon(2027, 2, 10), 0);
        assert_eq!(answer.monthly[0].start, "2026-03-01");
        assert_eq!(answer.monthly[9].start, "2026-12-01");
        assert_eq!(answer.monthly[11].start, "2027-02-01");
        assert_eq!(answer.weekly[11].start, "2027-02-08");
    }

    #[test]
    fn breakdowns_add_up() {
        let now = noon(2026, 12, 23);
        let tasks = vec![
            task("a", "todo", json!({"priority": "urgent", "kind": "bug", "label_ids": ["x", "y"], "module_id": "m"})),
            task("b", "done", json!({"priority": "urgent", "label_ids": ["x"], "completed_at": now})),
            task("c", "doing", json!({"priority": "low", "kind": "feature", "module_id": "deleted"})),
            task("d", "backlog", json!({"label_ids": ["deleted"]})),
        ];
        let answer = analytics(&tasks, &lanes(), &[label("x"), label("y"), label("unused")], &[module("m")], now, 0);
        let rows = |slices: &[AnalyticsSlice]| -> Vec<(String, u32, u32)> {
            slices.iter().map(|slice| (slice.name.clone(), slice.open, slice.done)).collect()
        };
        let row = |name: &str, open, done| (name.to_string(), open, done);
        assert_eq!(
            rows(&answer.by_priority),
            vec![
                row("Urgent", 1, 1),
                row("High", 0, 0),
                row("Medium", 0, 0),
                row("Low", 1, 0),
                row("No priority", 1, 0)
            ]
        );
        assert_eq!(
            rows(&answer.by_type),
            vec![row("Task", 1, 1), row("Bug", 1, 0), row("Feature", 1, 0), row("Improvement", 0, 0)]
        );
        // "a" has two labels and counts under both; "c" has none and "d" only one that is gone.
        assert_eq!(
            rows(&answer.by_label),
            vec![row("x", 1, 1), row("y", 1, 0), row("unused", 0, 0), row("No label", 2, 0)]
        );
        assert_eq!(rows(&answer.by_module), vec![row("m", 1, 0), row("No module", 2, 1)]);
        assert_eq!(
            rows(&answer.by_lane),
            vec![row("BACKLOG", 1, 0), row("TODO", 1, 0), row("DOING", 1, 0), row("DONE", 0, 1)]
        );
        for slices in [&answer.by_priority, &answer.by_type, &answer.by_module, &answer.by_lane] {
            assert_eq!(slices.iter().map(|slice| slice.open + slice.done).sum::<u32>(), answer.total);
        }
        assert_eq!(answer.by_label[3].key, "");
        assert_eq!(answer.by_priority[0].key, "urgent");
    }

    #[test]
    fn module_progress_counts_like_the_ring() {
        let now = noon(2026, 12, 23);
        let mut lanes = lanes();
        // A second In Progress lane after the first: Testing, nearer to Done.
        lanes.insert(
            3,
            serde_json::from_value(json!({
                "id": "testing", "project_id": "p", "name": "Testing", "status": "doing", "sort_order": 9,
            }))
            .unwrap(),
        );
        let tasks = vec![
            task("a", "done", json!({"module_id": "m", "completed_at": now})),
            task("b", "doing", json!({"module_id": "m"})),
            task("c", "doing", json!({"module_id": "m", "lane_id": "testing"})),
            task("d", "doing", json!({"module_id": "m", "lane_id": "testing"})),
            task("e", "doing", json!({"module_id": "m", "lane_id": "gone"})),
            task("f", "todo", json!({"module_id": "m"})),
            task("g", "backlog", json!({"module_id": "m"})),
            task("h", "done", json!({"module_id": "m", "completed_at": now, "archived_at": now})),
            task("i", "todo", json!({})),
        ];
        let mut hidden = module("old");
        hidden.archived = true;
        let answer = analytics(&tasks, &lanes, &[], &[module("m"), module("empty"), hidden], now, 0);
        assert_eq!(answer.modules.len(), 2);
        let ring = &answer.modules[0];
        assert_eq!((ring.name.as_str(), ring.total, ring.done), ("m", 7, 1));
        let parts: Vec<(&str, u32, u32)> =
            ring.parts.iter().map(|part| (part.name.as_str(), part.count, part.step)).collect();
        assert_eq!(parts, vec![("Done", 1, 0), ("Testing", 2, 1), ("DOING", 1, 0), ("In Progress", 1, 0)]);
        assert_eq!((answer.modules[1].total, answer.modules[1].parts.len()), (0, 0));
    }

    #[test]
    fn counts_four_thousand_items() {
        let now = noon(2026, 12, 23);
        let labels: Vec<TaskLabel> = (0..12).map(|index| label(&format!("l{index}"))).collect();
        let modules: Vec<Module> = (0..12).map(|index| module(&format!("m{index}"))).collect();
        let statuses = ["backlog", "todo", "doing", "done"];
        let tasks: Vec<TaskItem> = (0..4_000i64)
            .map(|index| {
                let status = statuses[index as usize % 4];
                task(
                    &format!("t{index}"),
                    status,
                    json!({
                        "created_at": now - index * 3_600_000,
                        "completed_at": if status == "done" { json!(now - index * 1_800_000) } else { json!(null) },
                        "label_ids": [format!("l{}", index % 12), format!("l{}", (index + 5) % 12)],
                        "module_id": format!("m{}", index % 12),
                    }),
                )
            })
            .collect();
        let started = std::time::Instant::now();
        let answer = analytics(&tasks, &lanes(), &labels, &modules, now, 330);
        println!("analytics of 4,000 items: {:?}", started.elapsed());
        assert_eq!((answer.total, answer.done), (4_000, 1_000));
        assert_eq!(answer.by_label.iter().map(|slice| slice.open + slice.done).sum::<u32>(), 8_000);
        assert_eq!(answer.modules.iter().map(|module| module.total).sum::<u32>(), 4_000);
        // 4,000 hours is 167 days: the twelve weeks hold 84 days of them at most.
        assert!(answer.weekly.iter().map(|week| week.created).sum::<u32>() < 4_000);
        assert_eq!(answer.monthly.iter().map(|month| month.created).sum::<u32>(), 4_000);
    }

    #[test]
    fn a_project_without_items_has_zeroes_and_no_empty_slices() {
        let answer = analytics(&[], &lanes(), &[], &[], noon(2026, 12, 23), 0);
        assert_eq!((answer.total, answer.overdue), (0, 0));
        assert!(answer.weekly.iter().chain(&answer.monthly).all(|period| period.created == 0 && period.done == 0));
        assert!(answer.by_label.is_empty() && answer.by_module.is_empty());
        assert_eq!(answer.by_lane.len(), 4);
    }
}
