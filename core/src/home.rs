//! Home: where everything stands across all projects, in one read. The apps' first page shows what
//! this returns and decides nothing itself, so they show the same thing.
//!
//! The store has no time zone: the app says which day it is (`today`, `YYYY-MM-DD`) and when that
//! day began (`today_started`, Unix milliseconds). Weeks run Monday to Sunday.

use std::collections::HashMap;

use rusqlite::OptionalExtension;
use serde::Serialize;

use crate::db;
use crate::error::CoreError;
use crate::model::{Priority, TaskChange, TaskItem, TaskStatus};
use crate::store::ProjectStore;

/// How many rows the two "recent" lists hold.
const RECENT: usize = 10;
/// How far ahead Deadlines looks, in days.
const HORIZON: i64 = 30;
const DAY_MILLIS: i64 = 86_400_000;

#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
pub struct Home {
    pub counts: HomeCounts,
    /// Open items with a due date up to 30 days ahead, by date; overdue ones first.
    pub deadlines: Vec<HomeDeadline>,
    /// Items in an In Progress lane, by project, lane, and position.
    pub in_progress: Vec<HomeInProgress>,
    /// The 10 items created or changed last, newest first, with their latest History entry.
    pub recent: Vec<HomeRecent>,
    /// The 10 items finished last, newest first.
    pub done: Vec<TaskItem>,
    /// One per project that isn't archived, in the projects' order.
    pub projects: Vec<HomeProject>,
}

/// Numbers across all projects. Archived projects and items count nowhere.
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
pub struct HomeCounts {
    /// Not done: backlog, to do, and in progress.
    pub open: i64,
    pub in_progress: i64,
    /// Open and due today, tomorrow, or later this week: the Today, Tomorrow, and This week groups.
    pub due_this_week: i64,
    pub overdue: i64,
    /// Finished since Monday.
    pub done_this_week: i64,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize)]
#[serde(rename_all = "snake_case")]
pub enum DeadlineGroup {
    Overdue,
    Today,
    Tomorrow,
    /// After tomorrow, up to this week's Sunday.
    ThisWeek,
    /// Next week's Monday to Sunday.
    NextWeek,
    /// After next week, up to 30 days from today.
    Later,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct HomeDeadline {
    pub group: DeadlineGroup,
    pub task: TaskItem,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct HomeInProgress {
    pub task: TaskItem,
    /// Its lane's name: a project may have several In Progress lanes (Testing, Review).
    pub lane: String,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct HomeRecent {
    pub task: TaskItem,
    /// What its latest History entry did, in words: "created", "moved to Testing", "notes edited".
    pub change: String,
    pub at: i64,
    /// Who did it, as History has it (`claude-code`, `cli`, or empty for the app).
    pub actor: String,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct HomeProject {
    pub project_id: String,
    pub backlog: i64,
    pub todo: i64,
    pub doing: i64,
    pub done: i64,
    /// The earliest due date of an open item, overdue ones included.
    pub next_due: Option<String>,
    /// When one of its items last changed (History); the project's creation when it has none.
    pub changed_at: i64,
    /// What `openboard next` gives for the project: the top To Do item.
    pub up_next: Option<TaskItem>,
}

/// Orders To Do items for "what next": priority (urgent first), then the earliest due date (none
/// last), then board position. The smallest key is the next item.
pub(crate) fn next_key(task: &TaskItem) -> (u8, u8, String, i64, i64) {
    let priority = match task.priority {
        Priority::Urgent => 0,
        Priority::High => 1,
        Priority::Medium => 2,
        Priority::Low => 3,
        _ => 4,
    };
    (
        priority,
        u8::from(task.due_date.is_none()),
        task.due_date.clone().unwrap_or_default(),
        task.sort_order,
        task.created_at,
    )
}

/// Days since 1970-01-01 for a `YYYY-MM-DD` date; `None` for anything else.
fn day_number(date: &str) -> Option<i64> {
    let mut parts = date.splitn(3, '-').map(|part| part.parse::<i64>().ok());
    let (year, month, day) = (parts.next()??, parts.next()??, parts.next()??);
    if date.len() != 10 || !(1..=12).contains(&month) || !(1..=31).contains(&day) {
        return None;
    }
    // Howard Hinnant's days_from_civil: years start in March, so a leap day is a year's last day.
    let year = if month <= 2 { year - 1 } else { year };
    let era = year.div_euclid(400);
    let year_of_era = year.rem_euclid(400);
    let day_of_year = (153 * ((month + 9) % 12) + 2) / 5 + day - 1;
    let day_of_era = year_of_era * 365 + year_of_era / 4 - year_of_era / 100 + day_of_year;
    Some(era * 146_097 + day_of_era - 719_468)
}

/// 0 for Monday to 6 for Sunday. 1970-01-01 was a Thursday.
fn weekday(day: i64) -> i64 {
    (day + 3).rem_euclid(7)
}

/// Where a due date falls from `today` (both as day numbers); `None` past the 30 days Home shows.
fn deadline_group(due: i64, today: i64) -> Option<DeadlineGroup> {
    let sunday = today + 6 - weekday(today);
    Some(match due {
        due if due < today => DeadlineGroup::Overdue,
        due if due == today => DeadlineGroup::Today,
        due if due == today + 1 => DeadlineGroup::Tomorrow,
        due if due <= sunday => DeadlineGroup::ThisWeek,
        due if due <= sunday + 7 => DeadlineGroup::NextWeek,
        due if due <= today + HORIZON => DeadlineGroup::Later,
        _ => return None,
    })
}

/// A History entry in a few words, for the Recent list.
fn describe(change: &TaskChange) -> String {
    let (old, new) = (change.old_value.as_str(), change.new_value.as_str());
    let set = |what: &str| if new.is_empty() { format!("{what} removed") } else { format!("{what} set to {new}") };
    match change.field.as_str() {
        "created" | "archived" | "restored" => change.field.clone(),
        "status" => format!("moved to {new}"),
        "title" => "renamed".into(),
        "notes" => "notes edited".into(),
        "how to test" => "how to test edited".into(),
        "type" | "priority" | "module" | "cycle" => set(&change.field),
        "due date" if new.is_empty() => "due date removed".into(),
        "due date" => format!("due {new}"),
        "start date" if new.is_empty() => "start date removed".into(),
        "start date" => format!("starts {new}"),
        "labels" => "labels changed".into(),
        "agent" if new.is_empty() => format!("released by {}", old.split(" · ").next().unwrap_or(old)),
        "agent" => new.to_string(),
        "attachment" if new.is_empty() => "image removed".into(),
        "attachment" => "image attached".into(),
        "links" | "outside link" if new.is_empty() => "link removed".into(),
        "links" | "outside link" => "linked".into(),
        "commit ID" if new.is_empty() => "commit unlinked".into(),
        "commit ID" | "commit date" => "commit linked".into(),
        field => format!("{field} changed"),
    }
}

impl ProjectStore {
    /// Home's numbers and lists. `today` is the app's date (`YYYY-MM-DD`) and `today_started` the
    /// moment that day began there, in Unix milliseconds.
    // Not exported to Swift yet: the Mac and Linux Home pages follow in their own tickets.
    pub fn home(&self, today: String, today_started: i64) -> Result<Home, CoreError> {
        let today_number =
            day_number(&today).ok_or_else(|| CoreError::invalid("today must be a date like 2026-12-01."))?;
        // ponytail: a week with a clock change is an hour off at its Monday; pass the week's start
        // from the app if "Done this week" ever needs to be exact there.
        let week_started = today_started - weekday(today_number) * DAY_MILLIS;
        let connection = self.connection();
        let mut home = Home::default();
        let mut live: HashMap<String, TaskItem> = HashMap::new();
        let mut changed: HashMap<String, i64> = HashMap::new();

        for project in db::projects(&connection, false)? {
            let lanes: HashMap<String, (i64, String)> = db::lanes(&connection, &project.id)?
                .into_iter()
                .map(|lane| (lane.id, (lane.sort_order, lane.name)))
                .collect();
            let mut numbers = HomeProject {
                project_id: project.id.clone(),
                backlog: 0,
                todo: 0,
                doing: 0,
                done: 0,
                next_due: None,
                changed_at: project.created_at,
                up_next: None,
            };
            let mut in_progress = Vec::new();
            for task in db::tasks_in_project(&connection, &project.id)? {
                match task.status {
                    TaskStatus::Backlog => numbers.backlog += 1,
                    TaskStatus::Todo => numbers.todo += 1,
                    TaskStatus::Doing => numbers.doing += 1,
                    TaskStatus::Done => numbers.done += 1,
                }
                let open = task.status != TaskStatus::Done;
                if !open && task.completed_at.is_some_and(|at| at >= week_started) {
                    home.counts.done_this_week += 1;
                }
                if open && let Some(due) = &task.due_date {
                    if numbers.next_due.as_ref().is_none_or(|next| due < next) {
                        numbers.next_due = Some(due.clone());
                    }
                    if let Some(group) = day_number(due).and_then(|due| deadline_group(due, today_number)) {
                        match group {
                            DeadlineGroup::Overdue => home.counts.overdue += 1,
                            DeadlineGroup::Today | DeadlineGroup::Tomorrow | DeadlineGroup::ThisWeek => {
                                home.counts.due_this_week += 1;
                            }
                            _ => {}
                        }
                        home.deadlines.push(HomeDeadline { group, task: task.clone() });
                    }
                }
                if task.status == TaskStatus::Todo
                    && numbers.up_next.as_ref().is_none_or(|top| next_key(&task) < next_key(top))
                {
                    numbers.up_next = Some(task.clone());
                }
                if task.status == TaskStatus::Doing {
                    let (order, name) = lanes.get(&task.lane_id).cloned().unwrap_or_default();
                    in_progress.push((order, HomeInProgress { task: task.clone(), lane: name }));
                }
                if !open && task.completed_at.is_some() {
                    home.done.push(task.clone());
                }
                live.insert(task.id.clone(), task);
            }
            home.counts.open += numbers.backlog + numbers.todo + numbers.doing;
            home.counts.in_progress += numbers.doing;
            // Tasks come ordered within their lane; a stable sort by lane keeps that.
            in_progress.sort_by_key(|(order, _)| *order);
            home.in_progress.extend(in_progress.into_iter().map(|(_, item)| item));
            home.projects.push(numbers);
        }

        // By date, then by what matters most; a stable sort keeps the projects' order after that.
        home.deadlines
            .sort_by(|a, b| (&a.task.due_date, next_key(&a.task).0).cmp(&(&b.task.due_date, next_key(&b.task).0)));
        home.done.sort_by_key(|task| std::cmp::Reverse(task.completed_at));
        home.done.truncate(RECENT);

        // When each item last changed, newest first, from History's (task, time) index alone: the
        // entries' text (whole notes) stays unread. It also says when each project last changed.
        let mut newest = Vec::new();
        let mut statement = connection.prepare_cached(
            "SELECT task_id, max(at) AS at, max(seq) AS seq FROM task_change GROUP BY task_id ORDER BY at DESC, seq DESC",
        )?;
        let mut rows = statement.query([])?;
        while let Some(row) = rows.next()? {
            let Some(task) = live.get(&row.get::<_, String>(0)?) else { continue };
            let at = changed.entry(task.project_id.clone()).or_default();
            *at = (*at).max(row.get(1)?);
            if newest.len() < RECENT {
                newest.push(task);
            }
        }
        // Then what the last change that took effect was, for those few.
        let mut statement = connection.prepare_cached(
            "SELECT at, field, old_value, new_value, actor FROM task_change
             WHERE task_id = ?1 AND outcome NOT IN ('older', 'refused') ORDER BY at DESC, seq DESC LIMIT 1",
        )?;
        for task in newest {
            let change = statement
                .query_row([&task.id], |row| {
                    Ok(TaskChange {
                        task_id: task.id.clone(),
                        at: row.get(0)?,
                        field: row.get(1)?,
                        old_value: row.get(2)?,
                        new_value: row.get(3)?,
                        actor: row.get(4)?,
                        outcome: String::new(),
                        seq: 0,
                    })
                })
                .optional()?;
            if let Some(change) = change {
                home.recent.push(HomeRecent {
                    task: task.clone(),
                    change: describe(&change),
                    at: change.at,
                    actor: change.actor,
                });
            }
        }
        for project in &mut home.projects {
            project.changed_at = project.changed_at.max(changed.get(&project.project_id).copied().unwrap_or_default());
        }
        Ok(home)
    }
}

#[cfg(test)]
mod tests {
    use std::sync::Arc;

    use serde_json::{Value, json};

    use super::*;
    use crate::model::Project;
    use crate::store::IN_MEMORY;

    const DAY_STARTED: i64 = 1_800_000_000_000;

    fn store() -> Arc<ProjectStore> {
        let store = ProjectStore::open(IN_MEMORY.into()).unwrap();
        project(&store, "Website", "WEB");
        store
    }

    fn project(store: &Arc<ProjectStore>, name: &str, key: &str) -> Project {
        let project = store.create_project(name.into()).unwrap();
        store.update_project(Project { key: key.into(), ..project }).unwrap()
    }

    fn run(store: &Arc<ProjectStore>, tool: &str, args: Value) -> Value {
        crate::agent::call(store, tool, &args).unwrap()
    }

    fn add(store: &Arc<ProjectStore>, title: &str, extra: Value) -> String {
        let mut args = json!({ "project": "WEB", "title": title });
        args.as_object_mut().unwrap().extend(extra.as_object().unwrap().clone());
        run(store, "create_task", args)["id"].as_str().unwrap().to_string()
    }

    /// The deadline list as (title, group) pairs.
    fn deadlines(home: &Home) -> Vec<(&str, DeadlineGroup)> {
        home.deadlines.iter().map(|deadline| (deadline.task.title.as_str(), deadline.group)).collect()
    }

    #[test]
    fn dates_count_days_and_weeks_start_on_monday() {
        assert_eq!(day_number("1970-01-01"), Some(0));
        assert_eq!(day_number("2000-03-01"), Some(11_017));
        assert_eq!(day_number("2026-12-31").unwrap() + 1, day_number("2027-01-01").unwrap());
        assert_eq!(day_number("2028-02-29").unwrap() + 1, day_number("2028-03-01").unwrap());
        // 2026-12-23 is a Wednesday, 2026-12-28 a Monday, 2027-01-03 a Sunday.
        assert_eq!(["2026-12-23", "2026-12-28", "2027-01-03"].map(|day| weekday(day_number(day).unwrap())), [2, 0, 6]);
        for wrong in ["", "tomorrow", "2026-13-01", "2026-12", "2026-1-1", "2026-12-32"] {
            assert_eq!(day_number(wrong), None, "{wrong}");
        }
    }

    #[test]
    fn deadlines_group_around_midnight_and_across_a_week_end() {
        use DeadlineGroup::*;
        let store = store();
        for due in [
            "2026-12-25",
            "2026-12-26",
            "2026-12-27",
            "2026-12-28",
            "2027-01-03",
            "2027-01-04",
            "2027-01-25",
            "2027-01-26",
        ] {
            add(&store, due, json!({ "due": due }));
        }
        add(&store, "no date", json!({}));
        add(&store, "done", json!({ "due": "2026-12-26", "status": "done" }));
        let archived = add(&store, "archived", json!({ "due": "2026-12-26" }));
        run(&store, "archive_task", json!({ "id": archived }));
        let other = project(&store, "Archived project", "OLD");
        run(&store, "create_task", json!({ "project": "OLD", "title": "in an archived project", "due": "2026-12-26" }));
        store.set_project_archived(other.id, true).unwrap();

        // Saturday. The week ends tomorrow; Monday is already next week.
        let saturday = store.home("2026-12-26".into(), DAY_STARTED).unwrap();
        assert_eq!(
            deadlines(&saturday),
            [
                ("2026-12-25", Overdue),
                ("2026-12-26", Today),
                ("2026-12-27", Tomorrow),
                ("2026-12-28", NextWeek),
                ("2027-01-03", NextWeek),
                ("2027-01-04", Later),
                ("2027-01-25", Later),
            ]
        );
        assert_eq!((saturday.counts.overdue, saturday.counts.due_this_week), (1, 2));

        // A minute later it is Sunday: yesterday's item is overdue, and tomorrow is a Monday, which
        // stays "Tomorrow" though it is next week.
        let sunday = store.home("2026-12-27".into(), DAY_STARTED + DAY_MILLIS).unwrap();
        assert_eq!(
            deadlines(&sunday),
            [
                ("2026-12-25", Overdue),
                ("2026-12-26", Overdue),
                ("2026-12-27", Today),
                ("2026-12-28", Tomorrow),
                ("2027-01-03", NextWeek),
                ("2027-01-04", Later),
                ("2027-01-25", Later),
                ("2027-01-26", Later),
            ]
        );
        assert_eq!((sunday.counts.overdue, sunday.counts.due_this_week), (2, 2));

        // Monday: a new week, so Sunday the 3rd is "This week" and the 4th "Next week".
        let monday = store.home("2026-12-28".into(), DAY_STARTED + 2 * DAY_MILLIS).unwrap();
        assert_eq!(
            deadlines(&monday)[3..],
            [
                ("2026-12-28", Today),
                ("2027-01-03", ThisWeek),
                ("2027-01-04", NextWeek),
                ("2027-01-25", Later),
                ("2027-01-26", Later)
            ]
        );
        assert_eq!(serde_json::to_value(&monday.deadlines[4]).unwrap()["group"], "this_week");
        assert!(store.home("today".into(), 0).is_err());
    }

    #[test]
    fn home_counts_and_lists_every_project() {
        let store = store();
        let web = store.projects(false).unwrap().remove(0);
        store.create_lane(web.id.clone(), "Testing".into(), TaskStatus::Doing).unwrap();
        project(&store, "Mobile App", "APP");
        project(&store, "Empty", "NIL");

        let low = add(&store, "Low", json!({ "priority": "low", "due": "2026-12-20" }));
        add(&store, "Urgent later", json!({ "priority": "urgent", "due": "2027-03-01" }));
        add(&store, "Urgent sooner", json!({ "priority": "urgent", "due": "2026-12-30" }));
        add(&store, "Backlog", json!({ "status": "backlog" }));
        let testing = add(&store, "In testing", json!({ "status": "Testing" }));
        let doing = add(&store, "Being built", json!({ "status": "doing" }));
        let shipped = add(&store, "Shipped", json!({ "status": "done" }));
        run(&store, "create_task", json!({ "project": "APP", "title": "App item", "status": "doing" }));
        let claim = run(&store, "claim_task", json!({ "id": doing, "agent": "claude" }))["claim"].clone();
        run(
            &store,
            "update_task",
            json!({ "id": doing, "agent_session": "blocked", "agent": "claude", "claim": claim }),
        );

        let home = store.home("2026-12-23".into(), crate::db::now_millis() - 1000).unwrap();
        assert_eq!(
            home.counts,
            HomeCounts { open: 7, in_progress: 3, due_this_week: 0, overdue: 1, done_this_week: 1 }
        );
        // By project, then lane (In Progress before Testing), with the lane's name and who holds it.
        let in_progress: Vec<_> = home
            .in_progress
            .iter()
            .map(|item| {
                (item.task.title.as_str(), item.lane.as_str(), item.task.agent.as_str(), item.task.agent_session)
            })
            .collect();
        assert_eq!(
            in_progress,
            [
                ("Being built", "In Progress", "claude", crate::model::AgentSession::Blocked),
                ("In testing", "Testing", "", crate::model::AgentSession::None),
                ("App item", "In Progress", "", crate::model::AgentSession::None),
            ]
        );
        assert_eq!(home.done.iter().map(|task| task.title.as_str()).collect::<Vec<_>>(), ["Shipped"]);

        // One entry per project, archived or not at all; an empty project is all zeros.
        let web_numbers = &home.projects[0];
        assert_eq!((web_numbers.backlog, web_numbers.todo, web_numbers.doing, web_numbers.done), (1, 3, 2, 1));
        assert_eq!(web_numbers.next_due.as_deref(), Some("2026-12-20"));
        // Up next is what `next_task` gives: urgent before low, the sooner date first.
        assert_eq!(web_numbers.up_next.as_ref().unwrap().title, "Urgent sooner");
        assert_eq!(run(&store, "next_task", json!({ "project": "WEB" }))["title"], "Urgent sooner");
        assert_eq!(home.projects[1].up_next, None);
        let empty = &home.projects[2];
        assert_eq!((empty.backlog + empty.todo + empty.doing + empty.done, &empty.next_due), (0, &None));
        assert!(empty.changed_at > 0 && web_numbers.changed_at >= empty.changed_at);

        // Recent: the item changed last is on top, with what its last change was.
        run(&store, "update_task", json!({ "id": low, "append_notes": "More." }));
        run(&store, "update_task", json!({ "id": testing, "status": "done" }));
        let home = store.home("2026-12-23".into(), crate::db::now_millis() - 1000).unwrap();
        let recent: Vec<_> = home.recent.iter().map(|item| (item.task.title.as_str(), item.change.as_str())).collect();
        assert_eq!(
            recent[..3],
            [("In testing", "moved to Done"), ("Low", "notes edited"), ("Being built", "claude · Blocked")]
        );
        assert_eq!(recent.iter().find(|(title, _)| *title == "Backlog").unwrap().1, "created");
        assert_eq!(home.done[0].title, "In testing");
        assert_eq!(home.counts.done_this_week, 2);
        // Finished before this week began: still in Recently done, not in the week's number.
        let next_week = store.home("2026-12-30".into(), crate::db::now_millis() + 7 * DAY_MILLIS).unwrap();
        assert_eq!((next_week.counts.done_this_week, next_week.done.len()), (0, 2));

        // Only 10 in each recent list, and an archived item leaves them.
        for index in 0..12 {
            add(&store, &format!("Extra {index}"), json!({ "status": "done" }));
        }
        run(&store, "archive_task", json!({ "id": shipped }));
        let home = store.home("2026-12-23".into(), 0).unwrap();
        assert_eq!((home.recent.len(), home.done.len()), (10, 10));
        assert_eq!(home.recent[0].task.title, "Extra 11");
        assert!(home.done.iter().all(|task| task.title != "Shipped"));
    }

    #[test]
    fn history_entries_read_as_a_few_words() {
        let change = |field: &str, old: &str, new: &str| {
            describe(&TaskChange {
                task_id: String::new(),
                at: 0,
                field: field.into(),
                old_value: old.into(),
                new_value: new.into(),
                actor: String::new(),
                outcome: String::new(),
                seq: 0,
            })
        };
        assert_eq!(change("status", "To Do", "Testing"), "moved to Testing");
        assert_eq!(change("priority", "Low", "High"), "priority set to High");
        assert_eq!(change("module", "Launch", ""), "module removed");
        assert_eq!(change("due date", "", "2026-12-01"), "due 2026-12-01");
        assert_eq!(change("agent", "claude · Working", ""), "released by claude");
        assert_eq!(change("attachment", "", "a.png"), "image attached");
        assert_eq!(change("something new", "", "x"), "something new changed");
    }
}
