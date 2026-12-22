//! What the Gantt layout shows: the days it spans, a bar per dated work item by module, and the
//! items without a date. Days are counted from 1970-01-01, so the plan needs no clock or calendar
//! library; `pages::gantt` only draws it.

use openboard_core::{Module, TaskItem};

/// One work item on the timeline, from its first to its last day, both included.
pub struct Bar<'a> {
    pub task: &'a TaskItem,
    pub start: i64,
    pub end: i64,
}

/// A module's dated work items; `module` is `None` for the items without one.
pub struct Group<'a> {
    pub module: Option<&'a Module>,
    pub bars: Vec<Bar<'a>>,
}

pub struct Chart<'a> {
    /// The first and the last day of the timeline.
    pub from: i64,
    pub to: i64,
    pub groups: Vec<Group<'a>>,
    pub unscheduled: Vec<&'a TaskItem>,
}

impl Chart<'_> {
    pub fn days(&self) -> i64 {
        self.to - self.from + 1
    }
}

/// The day number of a `YYYY-MM-DD` date; `None` for anything else, a day like June 31 included.
pub fn day_number(text: &str) -> Option<i64> {
    let mut parts = text.split('-').map(|part| part.parse::<i64>().ok());
    let (year, month, day) = (parts.next()??, parts.next()??, parts.next()??);
    if parts.next().is_some() || !(1..=12).contains(&month) {
        return None;
    }
    // Years start in March here, so a leap day is the last day of its year.
    let y = if month <= 2 { year - 1 } else { year };
    let in_era = y.rem_euclid(400);
    let in_year = (153 * ((month + 9) % 12) + 2) / 5 + day - 1;
    let number = y.div_euclid(400) * 146_097 + in_era * 365 + in_era / 4 - in_era / 100 + in_year - 719_468;
    (civil(number) == (year, month, day)).then_some(number)
}

/// The year, month (1 to 12), and day of the month of a day number.
pub fn civil(day: i64) -> (i64, i64, i64) {
    let z = day + 719_468;
    let in_era = z.rem_euclid(146_097);
    let year_in_era = (in_era - in_era / 1460 + in_era / 36_524 - in_era / 146_096) / 365;
    let in_year = in_era - (365 * year_in_era + year_in_era / 4 - year_in_era / 100);
    let shifted = (5 * in_year + 2) / 153;
    let month = if shifted < 10 { shifted + 3 } else { shifted - 9 };
    let year = year_in_era + z.div_euclid(146_097) * 400 + i64::from(month <= 2);
    (year, month, in_year - (153 * shifted + 2) / 5 + 1)
}

/// 0 for Monday to 6 for Sunday.
pub fn weekday(day: i64) -> i64 {
    (day + 3).rem_euclid(7)
}

/// Lays out `tasks` (in board order, already filtered) on a timeline. A bar runs from the start
/// date to the due date; an item with one of the two is a one-day mark on it; an item with neither
/// is unscheduled. The timeline starts on a Monday at least a week before the first bar and today,
/// and ends three weeks after the last.
pub fn plan<'a>(tasks: &[&'a TaskItem], modules: &'a [Module], today: i64) -> Chart<'a> {
    let mut groups: Vec<Group> =
        modules.iter().map(|module| Group { module: Some(module), bars: Vec::new() }).collect();
    groups.push(Group { module: None, bars: Vec::new() });
    let mut unscheduled = Vec::new();
    let (mut first_day, mut last_day) = (today, today);
    for &task in tasks {
        let start = task.start_date.as_deref().and_then(day_number);
        let due = task.due_date.as_deref().and_then(day_number);
        let Some(first) = start.or(due) else {
            unscheduled.push(task);
            continue;
        };
        let end = due.unwrap_or(first);
        // The store refuses a start after the due date, but edits from another device arrive one
        // field at a time; such an item shows on the day it is due.
        let start = first.min(end);
        first_day = first_day.min(start);
        last_day = last_day.max(end);
        let at = modules.iter().position(|m| Some(&m.id) == task.module_id.as_ref()).unwrap_or(modules.len());
        groups[at].bars.push(Bar { task, start, end });
    }
    groups.retain(|group| !group.bars.is_empty());
    let from = first_day - 7;
    Chart { from: from - weekday(from), to: last_day + 21, groups, unscheduled }
}

#[cfg(test)]
mod tests {
    use super::*;
    use openboard_core::ProjectStore;

    #[test]
    fn days_convert_both_ways() {
        assert_eq!(day_number("1970-01-01"), Some(0));
        assert_eq!(day_number("2000-03-01"), Some(11_017));
        assert_eq!(day_number("2026-12-23"), Some(20_810));
        assert_eq!(civil(20_810), (2026, 12, 23));
        // 1970-01-01 was a Thursday, 2026-12-21 a Monday.
        assert_eq!(weekday(0), 3);
        assert_eq!(weekday(20_808), 0);
        for text in ["1969-12-31", "2024-02-29", "2100-02-28", "2026-01-01"] {
            let (y, m, d) = civil(day_number(text).unwrap());
            assert_eq!(format!("{y:04}-{m:02}-{d:02}"), text);
        }
        assert_eq!(day_number("2024-02-29").unwrap() + 1, day_number("2024-03-01").unwrap());
        for text in ["", "soon", "2026-13-01", "2026-06-31", "2025-02-29", "2026-12", "2026-12-01-02"] {
            assert_eq!(day_number(text), None, "{text}");
        }
    }

    #[test]
    fn bars_groups_and_the_span() {
        let store = ProjectStore::open(":memory:".into()).unwrap();
        let project = store.create_project("Web".into()).unwrap();
        let lane = store.lanes(project.id.clone()).unwrap().remove(0);
        let launch = store.create_module(project.id.clone(), "Launch".into(), String::new()).unwrap();
        let empty = store.create_module(project.id.clone(), "Empty".into(), String::new()).unwrap();
        let add = |title: &str, start: Option<&str>, due: Option<&str>, module: Option<&Module>| {
            let mut task = store.create_task(lane.id.clone(), title.into(), false).unwrap();
            task.start_date = start.map(str::to_string);
            task.due_date = due.map(str::to_string);
            task.module_id = module.map(|m| m.id.clone());
            task
        };
        let tasks = [
            add("both", Some("2026-12-10"), Some("2026-12-18"), Some(&launch)),
            add("due only", None, Some("2026-12-30"), None),
            add("start only", Some("2026-12-02"), None, Some(&launch)),
            add("neither", None, None, Some(&launch)),
            add("start after due", Some("2026-12-20"), Some("2026-12-15"), None),
            add("not a date", Some("soon"), None, None),
        ];
        let modules = [launch, empty];
        let today = day_number("2026-12-23").unwrap();
        let chart = plan(&tasks.iter().collect::<Vec<_>>(), &modules, today);

        let day = |text: &str| day_number(text).unwrap();
        // Module, title, first day, last day: the modules in their order, then the items without one.
        let mut rows = Vec::new();
        for group in &chart.groups {
            for bar in &group.bars {
                rows.push((group.module.map(|m| m.name.as_str()), bar.task.title.as_str(), bar.start, bar.end));
            }
        }
        assert_eq!(
            rows,
            [
                (Some("Launch"), "both", day("2026-12-10"), day("2026-12-18")),
                (Some("Launch"), "start only", day("2026-12-02"), day("2026-12-02")),
                (None, "due only", day("2026-12-30"), day("2026-12-30")),
                (None, "start after due", day("2026-12-15"), day("2026-12-15")),
            ]
        );
        assert_eq!(chart.groups.len(), 2);
        let unscheduled: Vec<&str> = chart.unscheduled.iter().map(|task| task.title.as_str()).collect();
        assert_eq!(unscheduled, ["neither", "not a date"]);
        // A week before the first bar (December 2) is November 25, a Wednesday: back to Monday the 23rd.
        assert_eq!(chart.from, day("2026-11-23"));
        assert_eq!(weekday(chart.from), 0);
        assert_eq!(chart.to, day("2027-01-20"));
        assert_eq!(chart.days(), 59);

        // Without bars the timeline is around today.
        let none = plan(&[], &modules, today);
        assert!(none.groups.is_empty() && none.unscheduled.is_empty());
        assert_eq!((none.from, none.to), (day("2026-12-14"), day("2027-01-13")));
    }
}
