//! The page beside the sidebar: Home, and a project's Overview, Work items (Kanban, List, or
//! Gantt), Modules, Labels, and archived items.

use std::cell::Cell;
use std::rc::Rc;

use gtk::prelude::*;
use gtk::{cairo, gdk, glib, pango};
use gtk4 as gtk;
use openboard_core::{AgentSession, Lane, Module, PinKind, Priority, Project, TaskItem, TaskStatus};

use crate::ui::{self, Glyph, Item, Rgb};
use crate::{A, Filter, Layout, State, View, dialogs, gantt, panel, progress};

pub fn build(app: &A) {
    // While the Overview's description is being typed in, the page stays as it is: a new field
    // would take the caret away. Leaving the field redraws.
    let typing = {
        let s = app.st.borrow();
        s.view == View::Overview
            && app.overview.borrow().as_ref().is_some_and(|(pid, field)| *pid == s.pid && field.has_focus())
    };
    if typing {
        return;
    }
    app.overview.replace(None);
    ui::clear(&app.page);
    let s = app.st.borrow();
    let page = ui::vbox(0);
    page.add_css_class("ob-page");
    if !s.sidebar_shown() {
        page.add_css_class("ob-full");
    }
    page.set_vexpand(true);
    let project = s.projects.iter().find(|p| p.id == s.pid);
    match (s.view, project) {
        (View::Home, _) => page.append(&home(app, &s)),
        (_, None) => page.append(&welcome(app)),
        (View::Overview, Some(p)) => shell(&page, app, p, "grid", "Overview", None, overview(app, &s, p)),
        (View::Items, Some(p)) => {
            let body = match s.layout {
                Layout::Kanban => board(app, &s, p),
                Layout::List => list(app, &s, p),
                Layout::Gantt => gantt(app, &s, p),
            };
            shell(&page, app, p, "layers", "Work items", Some(items_bar(app, &s)), body)
        }
        (View::Modules, Some(p)) => {
            let a = app.clone();
            let add = ui::text_button("New module", "pill primary", move || {
                let b = a.clone();
                dialogs::prompt(&a, "New module", "", move |name| {
                    let pid = b.st.borrow().pid.clone();
                    b.act(b.store.create_module(pid, name, String::new()));
                });
            });
            let mut trailing = Vec::new();
            for (list, icon, title) in [(false, "grid", "Cards"), (true, "list", "List")] {
                let a = app.clone();
                trailing.push(choice(icon, title, s.modules_list == list, s.compact, move || a.set_modules_list(list)));
            }
            trailing.push(add.upcast());
            let bar = bar("cube", "Modules", s.modules.len(), trailing);
            shell(&page, app, p, "cube", "Modules", Some(bar), modules(app, &s))
        }
        (View::Labels, Some(p)) => {
            let a = app.clone();
            let add = ui::text_button("New label", "pill primary", move || {
                let b = a.clone();
                dialogs::prompt(&a, "New label", "", move |name| {
                    let (pid, count) = {
                        let s = b.st.borrow();
                        (s.pid.clone(), s.labels.len())
                    };
                    b.act(b.store.create_label(pid, name, ui::TOKENS[count % ui::TOKENS.len()].into()));
                });
            });
            let bar = bar("tag", "Labels", s.labels.len(), vec![add.upcast()]);
            shell(&page, app, p, "tag", "Labels", Some(bar), labels(app, &s))
        }
        (View::Archived, Some(p)) => shell(&page, app, p, "archive", "Archived", None, archived(app, p)),
    }
    app.page.append(&page);
}

/// The page header (project, then the tab), an optional toolbar, and the body.
fn shell(
    page: &gtk::Box,
    app: &A,
    project: &Project,
    icon: &'static str,
    title: &str,
    toolbar: Option<gtk::Box>,
    body: gtk::Widget,
) {
    let head = ui::hbox(10);
    head.add_css_class("ob-page-head");
    // The icon opens the icon picker, as on the Mac.
    let tile = gtk::Button::new();
    tile.set_child(Some(&ui::project_tile(project, 24)));
    tile.add_css_class("ob-bare");
    tile.set_tooltip_text(Some("Change Icon…"));
    let (a, p) = (app.clone(), project.clone());
    tile.connect_clicked(move |tile| dialogs::change_icon(&a, tile, gtk::PositionType::Bottom, &p));
    head.append(&tile);
    head.append(&ui::lbl(&project.name, "title"));
    let chevron = ui::icon("chevron");
    chevron.add_css_class("ob-dim");
    head.append(&chevron);
    head.append(&ui::icon(icon));
    head.append(&ui::lbl(title, "dim"));
    head.append(&ui::spacer());
    head.append(&ui::menu_button(&ui::icon("dots"), "Project", dialogs::project_items(app, project)));
    page.append(&head);
    if let Some(toolbar) = toolbar {
        page.append(&toolbar);
    }
    body.set_vexpand(true);
    page.append(&body);
}

fn bar(icon: &'static str, title: &str, count: usize, trailing: Vec<gtk::Widget>) -> gtk::Box {
    let bar = ui::hbox(10);
    bar.add_css_class("ob-page-head");
    bar.append(&ui::icon(icon));
    bar.append(&ui::lbl(title, "strong"));
    bar.append(&ui::lbl(&count.to_string(), "count"));
    bar.append(&ui::spacer());
    for widget in trailing {
        bar.append(&widget);
    }
    bar
}

/// One of a toolbar's choices, like Kanban or List: its icon, and its title where there is room.
fn choice(icon: &'static str, title: &str, on: bool, compact: bool, f: impl Fn() + 'static) -> gtk::Widget {
    let row = ui::hbox(6);
    row.append(&ui::icon(icon));
    if !compact {
        row.append(&ui::lbl(title, ""));
    }
    ui::button(&row, if on { "pill on" } else { "pill" }, title, f).upcast()
}

fn scrolled(app: &A, name: &str, child: &impl IsA<gtk::Widget>) -> gtk::Widget {
    gtk::ScrolledWindow::builder()
        .hscrollbar_policy(gtk::PolicyType::Never)
        .vadjustment(&app.adjustment(name))
        .child(child)
        .build()
        .upcast()
}

fn progress(done: usize, total: usize) -> gtk::ProgressBar {
    let bar = gtk::ProgressBar::new();
    bar.set_fraction(if total == 0 { 0.0 } else { done as f64 / total as f64 });
    bar.set_valign(gtk::Align::Center);
    bar
}

fn percent(done: usize, total: usize) -> String {
    format!("{}%", done * 100 / total.max(1))
}

/// The lane's work items that pass the filters; a Done lane also leaves out items finished before
/// the Display menu's window.
fn shown<'a>(s: &'a State, lane: &Lane) -> Vec<&'a TaskItem> {
    let cutoff = (lane.status == TaskStatus::Done && s.done_days > 0)
        .then(|| glib::real_time() / 1000 - s.done_days * 24 * 60 * 60 * 1000);
    s.tasks
        .iter()
        .filter(|t| t.lane_id == lane.id && s.filter.matches(t))
        .filter(|t| cutoff.is_none_or(|cutoff| t.completed_at.is_none_or(|at| at >= cutoff)))
        .collect()
}

fn is_overdue(task: &TaskItem, today: &str) -> bool {
    task.status != TaskStatus::Done && task.due_date.as_deref().is_some_and(|due| due < today)
}

/// Priority, labels, module, and due date as chips. Labels and modules are looked up in the current
/// project, so Home (every project) shows only priority and date.
fn chips(s: &State, task: &TaskItem) -> Vec<(gtk::Box, i32)> {
    let mut chips = Vec::new();
    if s.show[1] && task.priority != Priority::NoPriority {
        let (chip, width) = ui::chip(Some(ui::glyph(Glyph::Prio(task.priority), 14)), "", "");
        chip.set_tooltip_text(Some(ui::prio_title(task.priority)));
        chips.push((chip, width));
    }
    if task.project_id == s.pid {
        for label in s.labels.iter().filter(|l| s.show[3] && task.label_ids.contains(&l.id)) {
            chips.push(ui::chip(Some(ui::glyph(Glyph::Dot(Rgb::token(&label.color)), 10)), &label.name, ""));
        }
        if let Some(module) = s.modules.iter().find(|m| s.show[4] && Some(&m.id) == task.module_id.as_ref()) {
            chips.push(ui::chip(Some(ui::glyph(Glyph::Icon("cube"), 12)), &module.name, ""));
        }
    }
    if let Some(due) = task.due_date.as_ref().filter(|_| s.show[2]) {
        let class = if is_overdue(task, &ui::today()) { "overdue" } else { "" };
        chips.push(ui::chip(Some(ui::glyph(Glyph::Icon("calendar"), 12)), &ui::due_text(due), class));
    }
    if task.agent_session.holds() {
        let blocked = task.agent_session == AgentSession::Blocked;
        let icon = if blocked { "alert" } else { "spark" };
        let (chip, width) =
            ui::chip(Some(ui::glyph(Glyph::Icon(icon), 12)), &task.agent, if blocked { "blocked" } else { "" });
        chip.set_tooltip_text(Some(&format!("Held by {}{}", task.agent, if blocked { ", blocked" } else { "" })));
        chips.push((chip, width));
    }
    chips
}

/// The right-click menu of a work item, built when asked for.
fn task_items(app: &A, task: &TaskItem) -> Vec<Item> {
    let s = app.st.borrow();
    let mut items = Vec::new();
    for lane in s.lanes.iter().filter(|l| l.id != task.lane_id) {
        let (a, id, lane_id) = (app.clone(), task.id.clone(), lane.id.clone());
        let end = s.tasks.iter().filter(|t| t.lane_id == lane.id).count() as u32;
        items.push(ui::item(&format!("Move to {}", lane.name), move || {
            a.act(a.store.move_task(id.clone(), lane_id.clone(), end));
        }));
    }
    let pinned = s.pins.iter().any(|p| p.kind == PinKind::Task && p.item_id == task.id);
    let (a, id) = (app.clone(), task.id.clone());
    items.push(ui::item(if pinned { "Unpin" } else { "Pin to sidebar" }, move || {
        a.toggle_pin(PinKind::Task, &id, pinned)
    }));
    if task.agent_session.holds() {
        let (a, id, agent) = (app.clone(), task.id.clone(), task.agent.clone());
        items.push(ui::item(&format!("Release from {}", task.agent), move || {
            // Only the claim shown here: if another agent took it over since, nothing changes.
            a.act(a.store.release_task(id.clone(), Some(agent.clone()), None));
        }));
    }
    let (a, id) = (app.clone(), task.id.clone());
    items.push(ui::item("Archive", move || {
        a.act(a.store.archive_task(id.clone()));
    }));
    let (a, id, title) = (app.clone(), task.id.clone(), task.title.clone());
    items.push(ui::item("Delete…", move || {
        let (b, id) = (a.clone(), id.clone());
        dialogs::confirm(
            &a,
            &format!("Delete “{title}”?"),
            "This can't be undone. Archive keeps it instead.",
            "Delete",
            move || {
                b.act(b.store.delete_task(id.clone()));
            },
        );
    }));
    items
}

fn task_id(key: &str, task: &TaskItem) -> String {
    format!("{key}-{}", task.number)
}

fn card(app: &A, s: &State, key: &str, task: &TaskItem) -> gtk::Box {
    let card = ui::tab_stop(gtk::Orientation::Vertical, 7);
    card.add_css_class("ob-card");
    if s.selected.as_ref() == Some(&task.id) {
        card.add_css_class("ob-sel");
    }
    if task.status == TaskStatus::Done {
        card.add_css_class("ob-done");
    }
    let top = ui::hbox(8);
    top.append(&ui::glyph(Glyph::Kind(task.kind), 16));
    if s.show[0] {
        top.append(&ui::lbl(&task_id(key, task), "dim small"));
    }
    card.append(&top);
    card.append(&ui::wrapped(&task.title, "card-title", 30));
    let chips = chips(s, task);
    if !chips.is_empty() {
        card.append(&ui::flow(chips, 264));
    }

    let (a, id) = (app.clone(), task.id.clone());
    ui::on_click(&card, move || a.select(Some(id.clone())));
    let (a, t, target) = (app.clone(), task.clone(), card.clone());
    ui::on_right_click(&card, move |x, y| ui::context_menu(&target, x, y, task_items(&a, &t)));

    let drag = gtk::DragSource::new();
    drag.set_actions(gdk::DragAction::MOVE);
    drag.set_content(Some(&gdk::ContentProvider::for_value(&task.id.to_value())));
    let source = card.clone();
    drag.connect_drag_begin(move |drag, _| {
        drag.set_icon(Some(&gtk::WidgetPaintable::new(Some(&source))), 20, 20);
    });
    card.add_controller(drag);
    card
}

fn lane_items(app: &A, s: &State, lane: &Lane) -> Vec<Item> {
    let mut items = Vec::new();
    let (a, id, name) = (app.clone(), lane.id.clone(), lane.name.clone());
    items.push(ui::item("Rename…", move || {
        let (b, id) = (a.clone(), id.clone());
        dialogs::prompt(&a, "Rename lane", &name, move |name| {
            b.act(b.store.rename_lane(id.clone(), name));
        });
    }));
    // The backlog keeps its type and its place as the first column.
    if lane.status != TaskStatus::Backlog {
        for (status, title) in
            [(TaskStatus::Todo, "To Do"), (TaskStatus::Doing, "In Progress"), (TaskStatus::Done, "Done")]
        {
            if status != lane.status {
                let (a, id) = (app.clone(), lane.id.clone());
                items.push(ui::item(&format!("Type: {title}"), move || {
                    a.act(a.store.set_lane_status(id.clone(), status));
                }));
            }
        }
        let at = s.lanes.iter().position(|l| l.id == lane.id).unwrap_or(0);
        for (title, to) in [("Move left", at.wrapping_sub(1)), ("Move right", at + 1)] {
            if (1..s.lanes.len()).contains(&to) {
                let (a, id) = (app.clone(), lane.id.clone());
                items.push(ui::item(title, move || {
                    a.act(a.store.move_lane(id.clone(), to as u32));
                }));
            }
        }
    }
    let a = app.clone();
    items.push(ui::item("New lane…", move || {
        let b = a.clone();
        dialogs::prompt(&a, "New lane", "", move |name| {
            let pid = b.st.borrow().pid.clone();
            b.act(b.store.create_lane(pid, name, TaskStatus::Todo));
        });
    }));
    if lane.status != TaskStatus::Backlog {
        let (a, id, name) = (app.clone(), lane.id.clone(), lane.name.clone());
        let backlog = s.lanes.iter().find(|l| l.status == TaskStatus::Backlog).map(|l| l.id.clone());
        items.push(ui::item("Delete…", move || {
            let (b, id, backlog) = (a.clone(), id.clone(), backlog.clone());
            dialogs::confirm(
                &a,
                &format!("Delete the lane “{name}”?"),
                "Its work items move to the backlog.",
                "Delete",
                move || {
                    if let Some(backlog) = &backlog {
                        b.act(b.store.delete_lane(id.clone(), backlog.clone()));
                    }
                },
            );
        }));
    }
    items
}

fn column(app: &A, s: &State, key: &str, lane: &Lane) -> gtk::Box {
    let column = ui::vbox(8);
    column.add_css_class("ob-lane");
    column.set_size_request(304, -1);
    let visible = shown(s, lane);

    let cards = ui::vbox(8);
    let widgets: Rc<Vec<(String, gtk::Box)>> =
        Rc::new(visible.iter().map(|task| (task.id.clone(), card(app, s, key, task))).collect());
    for (_, widget) in widgets.iter() {
        cards.append(widget);
    }

    // "New task" turns into a field in place; Return adds the item, leaving the field puts the row back.
    let at_top = Rc::new(Cell::new(false));
    let stack = gtk::Stack::new();
    let entry = gtk::Entry::new();
    entry.set_placeholder_text(Some("Task title"));
    let add_row = ui::hbox(8);
    add_row.append(&ui::icon("plus"));
    add_row.append(&ui::lbl("New task", ""));
    let start = {
        let (stack, entry, at_top) = (stack.clone(), entry.clone(), at_top.clone());
        Rc::new(move |top: bool| {
            at_top.set(top);
            stack.set_visible_child_name("entry");
            entry.grab_focus();
        })
    };
    let begin = start.clone();
    let add = ui::button(&add_row, "bare dim", "", move || begin(false));
    add.set_halign(gtk::Align::Start);
    stack.add_named(&add, Some("add"));
    stack.add_named(&entry, Some("entry"));
    let (a, lane_id, top) = (app.clone(), lane.id.clone(), at_top.clone());
    entry.connect_activate(move |entry| {
        let title = entry.text().to_string();
        if !title.trim().is_empty() {
            a.act(a.store.create_task(lane_id.clone(), title, top.get()));
        }
    });
    let focus = gtk::EventControllerFocus::new();
    let back = stack.clone();
    focus.connect_leave(move |_| back.set_visible_child_name("add"));
    entry.add_controller(focus);
    cards.append(&stack);

    let head = ui::hbox(8);
    head.set_margin_start(6);
    head.append(&ui::glyph(Glyph::Status(lane.status), 16));
    head.append(&ui::lbl(&lane.name, "strong"));
    head.append(&ui::lbl(&visible.len().to_string(), "count"));
    head.append(&ui::spacer());
    head.append(&ui::button(&ui::icon("plus"), "bare", "New task at the top", move || start(true)));
    head.append(&ui::menu_button(&ui::icon("dots"), "Lane", lane_items(app, s, lane)));
    column.append(&head);
    let scroller = gtk::ScrolledWindow::builder()
        .hscrollbar_policy(gtk::PolicyType::Never)
        .vadjustment(&app.adjustment(&format!("lane:{}", lane.id)))
        .vexpand(true)
        .child(&cards)
        .build();
    column.append(&scroller);

    // A card dropped on the lane lands before the first card whose middle is below the pointer.
    let drop = gtk::DropTarget::new(glib::types::Type::STRING, gdk::DragAction::MOVE);
    let (a, lane_id, target) = (app.clone(), lane.id.clone(), column.clone());
    drop.connect_drop(move |_, value, _, y| {
        let Ok(id) = value.get::<String>() else { return false };
        let others: Vec<&(String, gtk::Box)> = widgets.iter().filter(|(other, _)| *other != id).collect();
        let above = others
            .iter()
            .take_while(|(_, widget)| {
                widget.compute_bounds(&target).is_some_and(|b| ((b.y() + b.height() / 2.0) as f64) < y)
            })
            .count();
        // With a filter on, the cards shown are only some of the lane: count in the whole lane.
        let index = {
            let s = a.st.borrow();
            let whole: Vec<&String> =
                s.tasks.iter().filter(|t| t.lane_id == lane_id && t.id != id).map(|t| &t.id).collect();
            match others.get(above) {
                Some((next, _)) => whole.iter().position(|other| *other == next).unwrap_or(whole.len()),
                None => whole.len(),
            }
        };
        a.act(a.store.move_task(id, lane_id.clone(), index as u32));
        true
    });
    let enter = column.clone();
    drop.connect_enter(move |_, _, _| {
        enter.add_css_class("ob-drop");
        gdk::DragAction::MOVE
    });
    let leave = column.clone();
    drop.connect_leave(move |_| leave.remove_css_class("ob-drop"));
    column.add_controller(drop);
    column
}

fn check(list: &gtk::Box, text: &str, on: bool) -> gtk::CheckButton {
    let check = gtk::CheckButton::with_label(text);
    check.set_active(on);
    list.append(&check);
    check
}

fn picker(list: &gtk::Box, options: &[&str], selected: usize) -> gtk::DropDown {
    let menu = gtk::DropDown::from_strings(options);
    menu.set_selected(selected as u32);
    list.append(&menu);
    menu
}

/// A toolbar button that opens `list`; `apply` runs when it closes, so several ticks are one redraw.
fn menu_of(icon: &'static str, tip: &str, on: bool, list: &gtk::Box, apply: impl Fn() + 'static) -> gtk::MenuButton {
    let pop = gtk::Popover::new();
    pop.set_child(Some(list));
    pop.connect_closed(move |_| apply());
    let button = gtk::MenuButton::new();
    button.set_child(Some(&ui::icon(icon)));
    button.add_css_class("ob-bare");
    if on {
        button.add_css_class("ob-on");
    }
    button.set_tooltip_text(Some(tip));
    button.set_valign(gtk::Align::Center);
    button.set_popover(Some(&pop));
    button
}

/// Filters: type, priority, labels, module.
fn filter_menu(app: &A, s: &State) -> gtk::MenuButton {
    let list = ui::vbox(2);
    list.append(&ui::lbl("Type", "section"));
    let kinds: Vec<_> =
        ui::KINDS.iter().map(|k| (*k, check(&list, ui::kind_title(*k), s.filter.kinds.contains(k)))).collect();
    list.append(&ui::lbl("Priority", "section"));
    let priorities: Vec<_> =
        ui::PRIOS.iter().map(|p| (*p, check(&list, ui::prio_title(*p), s.filter.priorities.contains(p)))).collect();
    if !s.labels.is_empty() {
        list.append(&ui::lbl("Labels", "section"));
    }
    let labels: Vec<_> =
        s.labels.iter().map(|l| (l.id.clone(), check(&list, &l.name, s.filter.labels.contains(&l.id)))).collect();
    list.append(&ui::lbl("Module", "section"));
    let mut names = vec!["Any"];
    names.extend(s.modules.iter().map(|m| m.name.as_str()));
    let at = s.modules.iter().position(|m| Some(&m.id) == s.filter.module.as_ref()).map(|i| i + 1).unwrap_or(0);
    let module = picker(&list, &names, at);
    let ids: Vec<String> = s.modules.iter().map(|m| m.id.clone()).collect();

    // Clear unticks everything; closing the menu then applies an empty filter like any other.
    let boxes: Vec<gtk::CheckButton> = kinds
        .iter()
        .map(|(_, c)| c.clone())
        .chain(priorities.iter().map(|(_, c)| c.clone()))
        .chain(labels.iter().map(|(_, c)| c.clone()))
        .collect();
    let any = module.clone();
    let clear = ui::text_button("Clear filters", "pill", move || {
        boxes.iter().for_each(|c| c.set_active(false));
        any.set_selected(0);
    });
    clear.set_margin_top(8);
    list.append(&clear);

    let a = app.clone();
    menu_of("filter", "Filters", s.filter.active(), &list, move || {
        let filter = Filter {
            kinds: kinds.iter().filter(|(_, c)| c.is_active()).map(|(k, _)| *k).collect(),
            priorities: priorities.iter().filter(|(_, c)| c.is_active()).map(|(p, _)| *p).collect(),
            labels: labels.iter().filter(|(_, c)| c.is_active()).map(|(id, _)| id.clone()).collect(),
            module: (module.selected() as usize).checked_sub(1).and_then(|i| ids.get(i)).cloned(),
        };
        if a.st.borrow().filter != filter {
            a.st.borrow_mut().filter = filter;
            a.refresh();
        }
    })
}

/// Display: what cards show, the backlog column, density, and how far back Done lanes go.
fn display_menu(app: &A, s: &State) -> gtk::MenuButton {
    let list = ui::vbox(2);
    list.append(&ui::lbl("Show on cards", "section"));
    let show: Vec<gtk::CheckButton> = ["ID", "Priority", "Due date", "Labels", "Module"]
        .iter()
        .zip(s.show)
        .map(|(title, on)| check(&list, title, on))
        .collect();
    let backlog = check(&list, "Backlog column", s.backlog_column);
    backlog.set_margin_top(8);
    list.append(&ui::lbl("Cards", "section"));
    let cards = picker(&list, &["Liquid Glass", "Solid"], s.solid as usize);
    list.append(&ui::lbl("Density", "section"));
    let density = picker(&list, &["Comfortable", "Compact"], s.dense as usize);
    list.append(&ui::lbl("Done lanes show", "section"));
    const DAYS: [i64; 3] = [7, 30, 0];
    let done = picker(
        &list,
        &["Last 7 days", "Last 30 days", "All work items"],
        DAYS.iter().position(|d| *d == s.done_days).unwrap_or(1),
    );
    let a = app.clone();
    menu_of("sliders", "Display options", false, &list, move || {
        let mut flags = [true; 5];
        show.iter().zip(flags.iter_mut()).for_each(|(c, on)| *on = c.is_active());
        let new = (
            flags,
            backlog.is_active(),
            density.selected() == 1,
            cards.selected() == 1,
            DAYS[(done.selected() as usize).min(2)],
        );
        let old = {
            let s = a.st.borrow();
            (s.show, s.backlog_column, s.dense, s.solid, s.done_days)
        };
        if new != old {
            {
                let mut s = a.st.borrow_mut();
                (s.show, s.backlog_column, s.dense, s.solid, s.done_days) = new;
            }
            a.save_settings();
            a.refresh();
        }
    })
}

fn items_bar(app: &A, s: &State) -> gtk::Box {
    let mut trailing: Vec<gtk::Widget> = Vec::new();
    // One module's items, opened from the sidebar or the Modules page: its name, and a way back.
    if let Some(module) = s.modules.iter().find(|m| Some(&m.id) == s.filter.module.as_ref()) {
        let a = app.clone();
        let row = ui::hbox(6);
        row.append(&ui::lbl(&module.name, ""));
        row.append(&ui::glyph(Glyph::Icon("close"), 12));
        trailing.push(ui::button(&row, "pill on", "Show every work item", move || a.go(View::Items)).upcast());
    }
    for (layout, icon, title) in Layout::ALL {
        let a = app.clone();
        trailing.push(choice(icon, title, s.layout == layout, s.compact, move || a.set_layout(layout)));
    }
    trailing.push(filter_menu(app, s).upcast());
    trailing.push(display_menu(app, s).upcast());
    let a = app.clone();
    trailing.push(ui::text_button("Add work item", "pill primary", move || dialogs::new_task(&a, None)).upcast());
    let hidden = |l: &&Lane| s.layout == Layout::Kanban && !s.backlog_column && l.status == TaskStatus::Backlog;
    let count = s.lanes.iter().filter(|l| !hidden(l)).map(|lane| shown(s, lane).len()).sum();
    bar("layers", "Work items", count, trailing)
}

fn board(app: &A, s: &State, project: &Project) -> gtk::Widget {
    let lanes = ui::hbox(14);
    lanes.set_margin_top(14);
    lanes.set_margin_bottom(14);
    lanes.set_margin_start(14);
    lanes.set_margin_end(14);
    for lane in s.lanes.iter().filter(|l| s.backlog_column || l.status != TaskStatus::Backlog) {
        lanes.append(&column(app, s, &project.key, lane));
    }
    gtk::ScrolledWindow::builder()
        .vscrollbar_policy(gtk::PolicyType::Never)
        .hadjustment(&app.adjustment("board"))
        .child(&lanes)
        .build()
        .upcast()
}

/// One work item as a line: type, id, title, then its chips.
fn line(app: &A, s: &State, key: &str, task: &TaskItem, extra: Option<&gtk::Widget>) -> gtk::Box {
    let row = ui::tab_stop(gtk::Orientation::Horizontal, 10);
    row.add_css_class("ob-lrow");
    if s.selected.as_ref() == Some(&task.id) {
        row.add_css_class("ob-sel");
    }
    row.append(&ui::glyph(Glyph::Kind(task.kind), 16));
    let id = ui::lbl(&task_id(key, task), "dim");
    id.set_width_chars(8);
    row.append(&id);
    let title = ui::lbl(&task.title, if task.status == TaskStatus::Done { "dim" } else { "" });
    title.set_hexpand(true);
    row.append(&title);
    for (chip, _) in chips(s, task) {
        row.append(&chip);
    }
    if let Some(extra) = extra {
        row.append(extra);
    }
    let (a, t) = (app.clone(), task.clone());
    ui::on_click(&row, move || a.open_task(&t));
    row
}

fn list(app: &A, s: &State, project: &Project) -> gtk::Widget {
    let body = ui::vbox(0);
    body.set_margin_start(18);
    body.set_margin_end(18);
    for lane in &s.lanes {
        let tasks = shown(s, lane);
        let head = ui::hbox(8);
        head.add_css_class("ob-sep");
        head.set_margin_top(14);
        head.append(&ui::glyph(Glyph::Status(lane.status), 16));
        head.append(&ui::lbl(&lane.name, "strong"));
        head.append(&ui::lbl(&tasks.len().to_string(), "dim small"));
        head.append(&ui::spacer());
        let (a, lane_id) = (app.clone(), lane.id.clone());
        head.append(&ui::button(&ui::icon("plus"), "bare", "New work item here", move || {
            dialogs::new_task(&a, Some(lane_id.clone()))
        }));
        body.append(&head);
        for task in tasks {
            let row = line(app, s, &project.key, task, None);
            let (a, t, target) = (app.clone(), task.clone(), row.clone());
            ui::on_right_click(&row, move |x, y| ui::context_menu(&target, x, y, task_items(&a, &t)));
            body.append(&row);
        }
    }
    scrolled(app, "list", &body)
}

const GANTT_ROW: i32 = 34;
const GANTT_HEAD: i32 = 46;
const GANTT_NAMES: i32 = 280;
/// The width of a day: the Weeks scale of the other apps. There is no zoom here.
const GANTT_DAY: f64 = 12.0;
const MONTHS: [&str; 12] = [
    "January",
    "February",
    "March",
    "April",
    "May",
    "June",
    "July",
    "August",
    "September",
    "October",
    "November",
    "December",
];

/// A work item's bar on the timeline, in the drawing's own coordinates.
struct GanttBar {
    id: String,
    x: f64,
    width: f64,
    /// `None` draws it in the text color: not started, and not late.
    color: Option<Rgb>,
    done: bool,
    tip: String,
}

/// The bar of the timeline row at `y`; a module's heading has none.
fn gantt_bar_at(rows: &[Option<GanttBar>], y: f64) -> Option<&GanttBar> {
    let at = (y - GANTT_HEAD as f64) / GANTT_ROW as f64;
    if at < 0.0 {
        return None;
    }
    rows.get(at as usize)?.as_ref()
}

fn gantt_dates(task: &TaskItem) -> String {
    match (task.start_date.as_deref(), task.due_date.as_deref()) {
        (Some(start), Some(due)) => format!("{} – {}", ui::due_text(start), ui::due_text(due)),
        (Some(start), None) => format!("Starts {}", ui::due_text(start)),
        (None, Some(due)) => format!("Due {}", ui::due_text(due)),
        (None, None) => String::new(),
    }
}

/// The names on the left and the timeline beside them, which scrolls sideways under its own scale.
/// Every row is `GANTT_ROW` tall on both sides, so a name and its bar line up.
fn timeline(app: &A, s: &State, project: &Project, chart: &gantt::Chart, today: i64) -> gtk::Box {
    let (accent, day_text) = (app.accent(), ui::today());
    let names = ui::vbox(0);
    names.add_css_class("ob-gnames");
    names.set_size_request(GANTT_NAMES, -1);
    names.set_valign(gtk::Align::Start);
    let corner = ui::hbox(0);
    corner.set_size_request(-1, GANTT_HEAD);
    names.append(&corner);
    let mut rows: Vec<Option<GanttBar>> = Vec::new();
    for group in &chart.groups {
        let heading = ui::hbox(8);
        heading.add_css_class("ob-dim");
        heading.set_size_request(-1, GANTT_ROW);
        heading.set_margin_start(10);
        heading.append(&ui::glyph(Glyph::Icon("cube"), 12));
        let module = ui::lbl(group.module.map_or("No module", |m| m.name.as_str()), "strong small");
        module.set_max_width_chars(30);
        heading.append(&module);
        names.append(&heading);
        rows.push(None);
        for bar in &group.bars {
            let task = bar.task;
            let done = task.status == TaskStatus::Done;
            let id = task_id(&project.key, task);
            let name = ui::tab_stop(gtk::Orientation::Horizontal, 8);
            name.add_css_class("ob-grow");
            name.set_size_request(-1, GANTT_ROW);
            if s.selected.as_ref() == Some(&task.id) {
                name.add_css_class("ob-sel");
            }
            name.append(&ui::glyph(Glyph::Kind(task.kind), 14));
            name.append(&ui::lbl(&id, "dim small"));
            // The column keeps its width: a long title is cut, it doesn't push the timeline away.
            let title = ui::lbl(&task.title, if done { "dim" } else { "" });
            title.set_max_width_chars(18);
            title.set_hexpand(true);
            name.append(&title);
            let (a, tid) = (app.clone(), task.id.clone());
            ui::on_click(&name, move || a.select(Some(tid.clone())));
            let (a, t, target) = (app.clone(), task.clone(), name.clone());
            ui::on_right_click(&name, move |x, y| ui::context_menu(&target, x, y, task_items(&a, &t)));
            names.append(&name);

            let color = if done {
                Some(Rgb::token("green"))
            } else if is_overdue(task, &day_text) {
                Some(Rgb::token("red"))
            } else {
                (task.status == TaskStatus::Doing).then_some(accent)
            };
            rows.push(Some(GanttBar {
                id: task.id.clone(),
                x: (bar.start - chart.from) as f64 * GANTT_DAY + 2.0,
                width: ((bar.end - bar.start + 1) as f64 * GANTT_DAY - 4.0).max(8.0),
                color,
                done,
                tip: format!("{id} {}\n{}", task.title, gantt_dates(task)),
            }));
        }
    }

    let rows = Rc::new(rows);
    let width = chart.days() as f64 * GANTT_DAY;
    let area = gtk::DrawingArea::new();
    area.set_content_width(width as i32);
    area.set_content_height(GANTT_HEAD + rows.len() as i32 * GANTT_ROW);
    let (from, drawn) = (chart.from, rows.clone());
    area.set_draw_func(move |area, cr, w, h| {
        let fg = area.color();
        let ink = |alpha: f64| {
            cr.set_source_rgba(fg.red() as f64, fg.green() as f64, fg.blue() as f64, fg.alpha() as f64 * alpha)
        };
        let fill = |x: f64, y: f64, w: f64, h: f64| {
            cr.rectangle(x, y, w, h);
            let _ = cr.fill();
        };
        let (w, h, head, row) = (w as f64, h as f64, GANTT_HEAD as f64, GANTT_ROW as f64);
        cr.select_font_face("Inter Variable", cairo::FontSlant::Normal, cairo::FontWeight::Normal);
        ink(0.05);
        for (at, bar) in drawn.iter().enumerate() {
            if bar.is_none() {
                fill(0.0, head + at as f64 * row, w, row);
            }
        }
        // The scale: months above, the day of each Monday below; weekends shaded. A window wider
        // than the plan gets more days, not an empty strip.
        for at in 0..(w / GANTT_DAY).ceil() as i64 {
            let (day, x) = (from + at, at as f64 * GANTT_DAY);
            let (year, month, of_month) = gantt::civil(day);
            if gantt::weekday(day) == 5 {
                ink(0.05);
                fill(x, head, 2.0 * GANTT_DAY, h - head);
            }
            // The first month is named at the left edge, unless the next one starts too near.
            if of_month == 1 || (at == 0 && of_month <= 20) {
                if at > 0 {
                    ink(0.12);
                    fill(x, 0.0, 1.0, h);
                }
                ink(0.7);
                cr.set_font_size(12.0);
                cr.move_to(x + 6.0, 18.0);
                let _ = cr.show_text(&format!("{} {year}", MONTHS[(month - 1) as usize]));
            }
            if gantt::weekday(day) == 0 {
                ink(0.1);
                fill(x, head - 6.0, 1.0, h - head + 6.0);
                ink(0.5);
                cr.set_font_size(11.0);
                cr.move_to(x + 4.0, 36.0);
                let _ = cr.show_text(&of_month.to_string());
            }
        }
        ink(0.12);
        fill(0.0, head - 1.0, w, 1.0);
        for (at, bar) in drawn.iter().enumerate() {
            let Some(bar) = bar else { continue };
            match bar.color {
                Some(color) => cr.set_source_rgba(color.0, color.1, color.2, if bar.done { 0.6 } else { 1.0 }),
                None => ink(0.45),
            }
            ui::rrect(cr, bar.x, head + at as f64 * row + (row - 18.0) / 2.0, bar.width, 18.0, 4.0);
            let _ = cr.fill();
        }
        // Today, over the rows.
        cr.set_source_rgba(accent.0, accent.1, accent.2, 1.0);
        fill((today - from) as f64 * GANTT_DAY + GANTT_DAY / 2.0 - 1.0, head - 4.0, 2.0, h - head + 4.0);
    });

    // A click anywhere on a row opens its item; a bar says what it is and when.
    let click = gtk::GestureClick::new();
    let (a, hit) = (app.clone(), rows.clone());
    click.connect_released(move |_, _, _, y| {
        if let Some(bar) = gantt_bar_at(&hit, y) {
            a.select(Some(bar.id.clone()));
        }
    });
    area.add_controller(click);
    area.set_has_tooltip(true);
    area.connect_query_tooltip(move |_, x, y, _, tip| {
        let x = x as f64;
        match gantt_bar_at(&rows, y as f64).filter(|bar| x >= bar.x && x <= bar.x + bar.width) {
            Some(bar) => {
                tip.set_text(Some(&bar.tip));
                true
            }
            None => false,
        }
    });

    // Each project's timeline keeps its place; one not scrolled yet opens with today three days in
    // from the left.
    let across = app.adjustment(&format!("gantt:{}", project.id));
    let start = ((today - chart.from - 3) as f64 * GANTT_DAY).max(0.0);
    if across.upper() == 0.0 {
        across.set_upper(width);
        across.set_value(start);
    }
    let jump = across.clone();
    let go_today = ui::text_button("Today", "pill", move || jump.set_value(start));
    go_today.set_margin_start(10);
    corner.append(&go_today);
    let scroller = gtk::ScrolledWindow::builder()
        .vscrollbar_policy(gtk::PolicyType::Never)
        .hadjustment(&across)
        .hexpand(true)
        .valign(gtk::Align::Start)
        .child(&area)
        .build();

    let card = ui::hbox(0);
    card.add_css_class("ob-block");
    card.set_valign(gtk::Align::Start);
    card.append(&names);
    card.append(&scroller);
    card
}

/// The Gantt layout: one row per dated work item, a bar from its start date to its due date, by
/// module. `gantt::plan` decides what goes where. Read-only: dates change in the task panel.
fn gantt(app: &A, s: &State, project: &Project) -> gtk::Widget {
    let today = gantt::day_number(&ui::today()).unwrap_or(0);
    let tasks: Vec<&TaskItem> = s.lanes.iter().flat_map(|lane| shown(s, lane)).collect();
    let chart = gantt::plan(&tasks, &s.modules, today);
    let body = padded();
    if chart.groups.is_empty() {
        let empty = ui::vbox(6);
        empty.set_halign(gtk::Align::Center);
        empty.set_margin_top(40);
        empty.set_margin_bottom(20);
        let title = ui::lbl("No dates yet", "title");
        title.set_halign(gtk::Align::Center);
        empty.append(&title);
        empty.append(&ui::lbl(
            "Give a work item a start date and a due date in its panel to see it on the timeline.",
            "dim",
        ));
        body.append(&empty);
    } else {
        body.append(&timeline(app, s, project, &chart, today));
    }
    if !chart.unscheduled.is_empty() {
        const LIMIT: usize = 30;
        let rest = block("calendar", &format!("Without dates · {}", chart.unscheduled.len()));
        for task in chart.unscheduled.iter().take(LIMIT) {
            rest.append(&line(app, s, &project.key, task, None));
        }
        if chart.unscheduled.len() > LIMIT {
            rest.append(&ui::lbl(&format!("+{} more on the board", chart.unscheduled.len() - LIMIT), "dim small"));
        }
        body.append(&rest);
    }
    scrolled(app, "gantt", &body)
}

fn block(icon: &'static str, title: &str) -> gtk::Box {
    let block = ui::vbox(4);
    block.add_css_class("ob-block");
    block.set_hexpand(true);
    block.set_valign(gtk::Align::Start);
    let head = ui::hbox(8);
    head.set_margin_bottom(6);
    head.append(&ui::icon(icon));
    head.append(&ui::lbl(title, "strong"));
    block.append(&head);
    block
}

fn home(app: &A, s: &State) -> gtk::Widget {
    let body = ui::vbox(20);
    body.set_margin_top(36);
    body.set_margin_bottom(36);
    body.set_margin_start(if s.compact { 20 } else { 48 });
    body.set_margin_end(if s.compact { 20 } else { 48 });
    let now = glib::DateTime::now_local().ok();
    let greeting = match now.as_ref().map(|n| n.hour()).unwrap_or(12) {
        5..12 => "Good morning",
        12..18 => "Good afternoon",
        _ => "Good evening",
    };
    let title = ui::vbox(2);
    title.append(&ui::lbl(greeting, "h1"));
    let date = now.and_then(|n| n.format("%A, %B %-d, %Y").ok()).map(|d| d.to_string()).unwrap_or_default();
    title.append(&ui::lbl(&date, "dim"));
    body.append(&title);

    let (today, week) = (ui::today(), ui::day_from_today(7));
    let all: Vec<(Project, Vec<TaskItem>)> =
        s.projects.iter().map(|p| (p.clone(), app.store.tasks(p.id.clone()).unwrap_or_default())).collect();
    let (overdue, due_week, doing) =
        (block("alert", "Overdue"), block("calendar", "Due this week"), block("half", "In progress"));
    let mut counts = [0, 0, 0];
    for (project, tasks) in &all {
        for task in tasks {
            let due = task.due_date.as_deref();
            let open = task.status != TaskStatus::Done;
            let lists = [
                (is_overdue(task, &today), &overdue),
                (open && due.is_some_and(|d| d >= today.as_str() && d <= week.as_str()), &due_week),
                (task.status == TaskStatus::Doing, &doing),
            ];
            for (index, (wanted, target)) in lists.into_iter().enumerate() {
                if wanted {
                    let tile: gtk::Widget = ui::project_tile(project, 18).upcast();
                    tile.set_tooltip_text(Some(&project.name));
                    target.append(&line(app, s, &project.key, task, Some(&tile)));
                    counts[index] += 1;
                }
            }
        }
    }
    for (count, target) in counts.into_iter().zip([&overdue, &due_week, &doing]) {
        if count == 0 {
            target.append(&ui::lbl("Nothing here.", "dim"));
        }
    }
    let top = gtk::Box::new(if s.compact { gtk::Orientation::Vertical } else { gtk::Orientation::Horizontal }, 20);
    top.set_homogeneous(!s.compact);
    top.append(&overdue);
    top.append(&due_week);
    body.append(&top);
    body.append(&doing);

    let projects = block("layers", "Projects");
    // Three tiles a row, each a third of the block however wide the window is.
    let mut row = ui::hbox(14);
    row.set_homogeneous(true);
    for (index, (project, tasks)) in all.iter().enumerate() {
        if index > 0 && index % 3 == 0 {
            projects.append(&row);
            row = ui::hbox(14);
            row.set_homogeneous(true);
            row.set_margin_top(10);
        }
        let done = tasks.iter().filter(|t| t.status == TaskStatus::Done).count();
        let tile = ui::tab_stop(gtk::Orientation::Vertical, 10);
        tile.add_css_class("ob-inner");
        tile.set_size_request(260, -1);
        tile.set_hexpand(true);
        let name = ui::hbox(10);
        name.append(&ui::project_tile(project, 26));
        let label = ui::lbl(&project.name, "strong");
        label.set_hexpand(true);
        name.append(&label);
        name.append(&ui::lbl(&project.key, "dim small"));
        tile.append(&name);
        tile.append(&progress(done, tasks.len()));
        let numbers = ui::hbox(0);
        numbers.append(&ui::lbl(&format!("{} open", tasks.len() - done), "dim small"));
        numbers.append(&ui::spacer());
        numbers.append(&ui::lbl(&percent(done, tasks.len()), "dim small"));
        tile.append(&numbers);
        let (a, pid) = (app.clone(), project.id.clone());
        ui::on_click(&tile, move || a.open_project(&pid));
        row.append(&tile);
    }
    // Empty cells keep the tiles of a last row as wide as the others.
    for _ in 0..(3 - all.len() % 3) % 3 {
        row.append(&ui::spacer());
    }
    projects.append(&row);
    if all.is_empty() {
        let a = app.clone();
        let create = ui::text_button("New project", "pill primary", move || dialogs::edit_project(&a, None));
        create.set_halign(gtk::Align::Start);
        projects.append(&create);
    }
    body.append(&projects);
    let page = scrolled(app, "home", &body);
    page.set_vexpand(true);
    page
}

fn welcome(app: &A) -> gtk::Box {
    let body = ui::vbox(12);
    body.set_valign(gtk::Align::Center);
    body.set_halign(gtk::Align::Center);
    body.set_vexpand(true);
    body.append(&ui::lbl("No projects yet", "h1"));
    body.append(&ui::lbl("A project holds a board, its modules, and its labels.", "dim"));
    let a = app.clone();
    let create = ui::text_button("New project", "pill primary", move || dialogs::edit_project(&a, None));
    create.set_halign(gtk::Align::Center);
    body.append(&create);
    body
}

fn padded() -> gtk::Box {
    let body = ui::vbox(14);
    body.set_margin_top(18);
    body.set_margin_bottom(18);
    body.set_margin_start(18);
    body.set_margin_end(18);
    body
}

/// The project's notes as a card to type in, saved on leaving the field like a work item's notes.
fn description(app: &A, project: &Project) -> gtk::Box {
    let card = block("compose", "Description");
    let field = gtk::TextView::new();
    field.buffer().set_text(&project.notes);
    crate::markdown::attach(&field);
    field.set_wrap_mode(gtk::WrapMode::WordChar);
    field.add_css_class("ob-plain");
    field.add_css_class("ob-notes");
    let focus = gtk::EventControllerFocus::new();
    let (a, pid, view) = (app.clone(), project.id.clone(), field.clone());
    focus.connect_leave(move |_| {
        let text = panel::notes_text(&view);
        // The project as it is now: its name or theme may have changed since the page was built.
        let stored = a.st.borrow().projects.iter().find(|p| p.id == pid).cloned();
        match stored {
            Some(stored) if stored.notes != text => {
                a.act(a.store.update_project(Project { notes: text, ..stored }));
            }
            // The page wasn't redrawn while the field had focus, so it may be behind.
            _ => a.refresh(),
        }
    });
    field.add_controller(focus);
    // As tall as its text up to a point, then it scrolls inside the card.
    let scroller = gtk::ScrolledWindow::builder()
        .hscrollbar_policy(gtk::PolicyType::Never)
        .propagate_natural_height(true)
        .min_content_height(64)
        .max_content_height(320)
        .child(&field)
        .build();
    // A text view has no placeholder of its own: a label over it while it is empty.
    let hint = ui::lbl("Add a description…", "dim");
    hint.set_halign(gtk::Align::Start);
    hint.set_valign(gtk::Align::Start);
    hint.set_margin_start(6);
    hint.set_margin_top(8);
    hint.set_can_target(false);
    hint.set_visible(project.notes.is_empty());
    let shown = hint.clone();
    field.buffer().connect_changed(move |buffer| shown.set_visible(buffer.char_count() == 0));
    let over = gtk::Overlay::new();
    over.set_child(Some(&scroller));
    over.add_overlay(&hint);
    card.append(&over);
    app.overview.replace(Some((project.id.clone(), field)));
    card
}

fn overview(app: &A, s: &State, project: &Project) -> gtk::Widget {
    let body = padded();
    body.append(&description(app, project));
    let done = s.tasks.iter().filter(|t| t.status == TaskStatus::Done).count();
    let today = ui::today();
    let summary = block("grid", "Progress");
    let numbers = ui::hbox(10);
    let bar = progress(done, s.tasks.len());
    bar.set_hexpand(true);
    numbers.append(&bar);
    numbers.append(&ui::lbl(&percent(done, s.tasks.len()), "strong"));
    summary.append(&numbers);
    summary.append(&ui::lbl(
        &format!(
            "{} open, {} done, {} overdue",
            s.tasks.len() - done,
            done,
            s.tasks.iter().filter(|t| is_overdue(t, &today)).count()
        ),
        "dim",
    ));
    body.append(&summary);

    let lanes = block("kanban", "Lanes");
    for lane in &s.lanes {
        let count = s.tasks.iter().filter(|t| t.lane_id == lane.id).count();
        let row = ui::hbox(10);
        row.set_margin_top(4);
        row.append(&ui::glyph(Glyph::Status(lane.status), 16));
        let name = ui::lbl(&lane.name, "");
        name.set_width_chars(16);
        row.append(&name);
        let bar = progress(count, s.tasks.len());
        bar.set_hexpand(true);
        row.append(&bar);
        let number = ui::lbl(&count.to_string(), "dim");
        number.set_width_chars(4);
        number.set_xalign(1.0);
        row.append(&number);
        lanes.append(&row);
    }
    body.append(&lanes);
    scrolled(app, "overview", &body)
}

/// A module's menu, for its card and its row.
fn module_items(app: &A, s: &State, module: &Module) -> Vec<Item> {
    let pinned = s.pins.iter().any(|p| p.kind == PinKind::Module && p.item_id == module.id);
    let mut items = Vec::new();
    let (a, id) = (app.clone(), module.id.clone());
    items.push(ui::item("Show work items", move || a.show_items(Filter::module(&id))));
    let (a, id) = (app.clone(), module.id.clone());
    items.push(ui::item(if pinned { "Unpin" } else { "Pin to sidebar" }, move || {
        a.toggle_pin(PinKind::Module, &id, pinned)
    }));
    for (title, describe) in [("Rename…", false), ("Description…", true)] {
        let (a, m) = (app.clone(), module.clone());
        items.push(ui::item(title, move || {
            let (b, m) = (a.clone(), m.clone());
            let current = if describe { m.description.clone() } else { m.name.clone() };
            dialogs::prompt(&a, title.trim_end_matches('…'), &current, move |text| {
                let mut edited = m.clone();
                if describe {
                    edited.description = text
                } else {
                    edited.name = text
                }
                b.act(b.store.update_module(edited));
            });
        }));
    }
    let (a, id, name) = (app.clone(), module.id.clone(), module.name.clone());
    items.push(ui::item("Delete…", move || {
        let (b, id) = (a.clone(), id.clone());
        dialogs::confirm(
            &a,
            &format!("Delete the module “{name}”?"),
            "Its work items stay.",
            "Delete",
            move || {
                b.act(b.store.delete_module(id.clone()));
            },
        );
    }));
    items
}

/// What both module views end with: "2 of 5 done", the percent, and View on Board.
fn module_numbers(app: &A, module: &Module, tasks: &[&TaskItem]) -> (gtk::Label, gtk::Label, gtk::Button) {
    let done = tasks.iter().filter(|t| t.status == TaskStatus::Done).count();
    let (a, id) = (app.clone(), module.id.clone());
    (
        ui::lbl(&format!("{done} of {} done", tasks.len()), "dim small"),
        ui::lbl(&percent(done, tasks.len()), "strong small"),
        ui::text_button("View on Board", "pill", move || a.show_items(Filter::module(&id))),
    )
}

/// The modules as cards in equal columns that fill the page.
fn module_cards(app: &A, s: &State) -> gtk::FlowBox {
    let grid = gtk::FlowBox::new();
    grid.add_css_class("ob-cards");
    grid.set_homogeneous(true);
    grid.set_selection_mode(gtk::SelectionMode::None);
    grid.set_column_spacing(14);
    grid.set_row_spacing(14);
    grid.set_valign(gtk::Align::Start);
    // Never more columns than cards, so a few modules still take the whole width.
    grid.set_max_children_per_line(s.modules.len().clamp(1, 4) as u32);
    for module in &s.modules {
        let tasks = s.module_tasks(&module.id);
        let done = tasks.iter().filter(|t| t.status == TaskStatus::Done).count();
        let card = ui::vbox(10);
        card.add_css_class("ob-block");
        card.set_size_request(280, -1);
        let head = ui::hbox(10);
        head.append(&ui::icon("cube"));
        let name = ui::lbl(&module.name, "strong");
        name.set_hexpand(true);
        head.append(&name);
        head.append(&ui::menu_button(&ui::icon("dots"), "Module", module_items(app, s, module)));
        card.append(&head);
        // A card is as tall as what it holds: no line kept free for a description that isn't there.
        if !module.description.is_empty() {
            let about = ui::wrapped(&module.description, "dim", 36);
            about.set_lines(3);
            about.set_ellipsize(pango::EllipsizeMode::End);
            card.append(&about);
        }
        card.append(&progress(done, tasks.len()));
        let (count, share, view) = module_numbers(app, module, &tasks);
        let numbers = ui::hbox(0);
        numbers.append(&count);
        numbers.append(&ui::spacer());
        numbers.append(&share);
        card.append(&numbers);
        card.append(&view);
        grid.insert(&card, -1);
        // The cell the grid wraps a card in is no Tab stop: the card's buttons are.
        if let Some(cell) = card.parent() {
            cell.set_focusable(false);
        }
    }
    grid
}

/// The modules one to a row: the progress ring the sidebar shows, name, description, counts.
fn module_list(app: &A, s: &State) -> gtk::Box {
    let rows = ui::vbox(0);
    rows.add_css_class("ob-block");
    let accent = app.accent();
    for module in &s.modules {
        let tasks = s.module_tasks(&module.id);
        let (parts, total) = progress::parts(&tasks, &s.lanes);
        let row = ui::hbox(12);
        row.add_css_class("ob-lrow");
        row.set_tooltip_text(Some(&progress::summary(&parts, total)));
        row.append(&ui::ring(&parts, total, accent));
        let name = ui::lbl(&module.name, "strong");
        name.set_width_chars(22);
        name.set_max_width_chars(22);
        row.append(&name);
        let about = ui::lbl(&module.description.replace('\n', " "), "dim");
        about.set_hexpand(true);
        row.append(&about);
        let (count, share, view) = module_numbers(app, module, &tasks);
        row.append(&count);
        share.set_width_chars(5);
        share.set_xalign(1.0);
        row.append(&share);
        row.append(&view);
        row.append(&ui::menu_button(&ui::icon("dots"), "Module", module_items(app, s, module)));
        rows.append(&row);
    }
    rows
}

fn modules(app: &A, s: &State) -> gtk::Widget {
    let body = padded();
    if s.modules.is_empty() {
        body.append(&ui::lbl("A module groups work items into a larger piece of work.", "dim"));
    } else if s.modules_list {
        body.append(&module_list(app, s));
    } else {
        body.append(&module_cards(app, s));
    }
    scrolled(app, "modules", &body)
}

fn labels(app: &A, s: &State) -> gtk::Widget {
    let body = padded();
    if s.labels.is_empty() {
        body.append(&ui::lbl("Labels mark work items across the board.", "dim"));
    }
    for label in &s.labels {
        let count = s.tasks.iter().filter(|t| t.label_ids.contains(&label.id)).count();
        let row = ui::hbox(10);
        row.add_css_class("ob-block");
        row.append(&ui::glyph(Glyph::Dot(Rgb::token(&label.color)), 14));
        row.append(&ui::lbl(&label.name, "strong"));
        row.append(&ui::spacer());
        row.append(&ui::lbl(&format!("{count} work items"), "dim small"));
        let mut items = Vec::new();
        let (a, l) = (app.clone(), label.clone());
        items.push(ui::item("Rename…", move || {
            let (b, l) = (a.clone(), l.clone());
            dialogs::prompt(&a, "Rename label", &l.name.clone(), move |name| {
                b.act(b.store.update_label(openboard_core::TaskLabel { name, ..l.clone() }));
            });
        }));
        for token in ui::TOKENS.iter().filter(|token| **token != label.color) {
            let (a, l) = (app.clone(), label.clone());
            let mut title = token.to_string();
            title[..1].make_ascii_uppercase();
            items.push(ui::item(&title, move || {
                a.act(a.store.update_label(openboard_core::TaskLabel { color: token.to_string(), ..l.clone() }));
            }));
        }
        let (a, id, name) = (app.clone(), label.id.clone(), label.name.clone());
        items.push(ui::item("Delete…", move || {
            let (b, id) = (a.clone(), id.clone());
            dialogs::confirm(
                &a,
                &format!("Delete the label “{name}”?"),
                "Work items lose it.",
                "Delete",
                move || {
                    b.act(b.store.delete_label(id.clone()));
                },
            );
        }));
        row.append(&ui::menu_button(&ui::icon("dots"), "Label", items));
        body.append(&row);
    }
    scrolled(app, "labels", &body)
}

fn archived(app: &A, project: &Project) -> gtk::Widget {
    let body = padded();
    let tasks = app.store.archived_tasks(project.id.clone()).unwrap_or_default();
    if tasks.is_empty() {
        body.append(&ui::lbl("No archived work items.", "dim"));
    }
    for task in &tasks {
        let row = ui::hbox(10);
        row.add_css_class("ob-lrow");
        row.append(&ui::glyph(Glyph::Kind(task.kind), 16));
        row.append(&ui::lbl(&task_id(&project.key, task), "dim"));
        let title = ui::lbl(&task.title, "");
        title.set_hexpand(true);
        row.append(&title);
        let (a, id) = (app.clone(), task.id.clone());
        row.append(&ui::text_button("Restore", "pill", move || {
            a.act(a.store.restore_task(id.clone()));
        }));
        let (a, id, name) = (app.clone(), task.id.clone(), task.title.clone());
        row.append(&ui::text_button("Delete…", "pill", move || {
            let (b, id) = (a.clone(), id.clone());
            dialogs::confirm(&a, &format!("Delete “{name}”?"), "This can't be undone.", "Delete", move || {
                b.act(b.store.delete_task(id.clone()));
            });
        }));
        body.append(&row);
    }
    scrolled(app, "archived", &body)
}
