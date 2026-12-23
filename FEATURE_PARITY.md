# OpenBoard — Feature Parity Matrix

Features are listed vertically, platforms horizontally: **macOS** (SwiftUI app in
`mac/Sources/OpenBoard/`), **Windows** (WinUI 3 app in `windows/src/OpenBoard.App/` +
`windows/src/OpenBoard.Core/`), **Linux** (GTK 4 app in `linux/src/`). A shared Rust
core (`core/`) sits underneath all three.

## How to read this matrix

- ✅ — implemented in that platform's GUI
- ◐ — implemented with a divergence or limitation (stated in the cell)
- ❌ — no GUI surface; annotated `CLI` when the core CLI/MCP binary still provides it
- Cells judge the **GUI**. "The bridge exposes it" is not counted as present — the
  shared-core analysis found several capabilities that every bridge can call but a
  given GUI never does (e.g. cycles, item links on macOS/Linux).

Method: derived from source (all Swift files in `mac/Sources/OpenBoard/`, all C# under
`windows/src/`, all Rust under `linux/src/`, plus `core/src/store.rs`, `core/src/ffi.rs`,
`core/src/agent.rs`, `core/src/connector/`), 2026-12-12, then re-audited cell by cell
against the code the same day. `windows/PARITY.md` was treated as untrusted and checked
against the code — corrections are in Appendix B. There are no TODO/stub implementations
in any app; every ❌ below is an absent feature, not a broken one.

## Summary

Counts generated mechanically from the tables below (167 feature rows; a cell's first
symbol decides it, so "❌ GUI · ✅ CLI" counts as ❌).

| Platform | ✅ Full | ◐ Partial | ❌ Missing in GUI | Rows |
|---|---|---|---|---|
| macOS | 102 | 14 | 51 | 167 |
| Windows | 117 | 30 | 20 | 167 |
| Linux | 32 | 51 | 84 | 167 |

The macOS and Linux cells for the Gantt layout, start date, progress ring, Modules list view,
project description, and wide Home and Overview describe code written on a Windows PC: Linux is
type-checked and linted, macOS is not built yet, and neither has been seen on screen.

Headline gaps:

- **macOS** is the most complete GUI (only one with connector management, commit details,
  read-only outside-link chips), but like Linux it has **no internal task links in the
  GUI** — Windows has them fully, and the core/UniFFI bridge exposes them unused. Board
  display options (layout, backlog, density, swimlanes, done window, card fields/style)
  are still one global setting; Windows keeps them per project.
- **Windows** matches macOS on everyday features but is capped by its bridge and wrapper:
  `core/src/ffi.rs` has no `project_repository`, `set_project_repository`,
  `commit_details`, or `resolve_commit`, and no connector hub (that is UniFFI-only); the
  C# wrapper (`ProjectStore.cs`) skips 10 more dispatched methods (including
  `save_project_settings`, the only FFI path that can set a repository) — so no connectors
  UI, no outside links, no commit/repository UI, no history restore in the GUI.
- **Linux** has a solid core GUI but the longest missing list (no swimlanes, connectors,
  links, commits, syntax highlighting, menu bar, settings search, edit sheet, launch
  failure screen). Its single binary delegates all arguments to the core CLI, so it is
  **CLI-complete** despite the GUI gaps.
- **Cycles are missing in all three GUIs and in the CLI/MCP**: the core store has full CRUD
  (reachable only through UniFFI/FFI, called by no GUI); cycle data round-trips through
  export/import/sync untouched. The sync feed (`changes`/`apply`/`batch`) is CLI-only on
  every platform, by design.

## 1. Window & navigation

| Feature | macOS | Windows | Linux |
|---|---|---|---|
| Single main window, custom chrome | ✅ hidden titlebar, traffic lights over sidebar | ✅ tall titlebar with menu bar and search button | ◐ hidden titlebar; only the sidebar top drags the window (own colored window-control dots, hidden with the sidebar) |
| Sidebar resize by dragging its edge | ✅ 210–320pt, persisted | ✅ 240–320px, persisted on release | ❌ fixed 240px minimum, no handle |
| Hide/show sidebar | ✅ ⌘S, animated | ✅ Ctrl+S, animated | ✅ Ctrl+S, not animated; below 1100px it also hides while a task is open |
| Peek sidebar from the left edge when hidden | ✅ 6pt strip, 350ms grace | ✅ 8pt strip, closes as the pointer leaves (no grace) | ❌ |
| Page frame (rounded card inset around the page) | ✅ width/corner/full-screen options | ✅ same options, Ctrl+Alt+F | ◐ fixed card (12px corners, 8px inset, none on the left beside the sidebar), always on; no options or shortcut |
| Window size/position persisted | ✅ frame autosaved by name | ✅ bounds incl. maximized, 800×560 min | ❌ no persistence in code |
| Launch failure screen + error surfacing | ✅ "Can't Open Your Data" + error alert | ✅ failure window + closable InfoBar | ◐ no failure screen: a store that won't open prints to stderr and quits; AlertDialog on failed actions |
| One-open-at-a-time overlay rule | ✅ 15 presentation cases, mutually exclusive | ✅ Presentation enum, mutually exclusive | ◐ modal dialogs independent; no central arbitration |
| Project dots + number-key project switching | ✅ ⌃1–9, ⌥⌘←/→, ⌘P list | ✅ Alt+1–9, Ctrl+Alt+←/→, Ctrl+P list | ◐ Alt+1–9 and dots (all shown, no 4-dot scroll window); no prev/next shortcut, no project list |
| Swipe/wheel pager between projects | ✅ trackpad swipe over the sidebar, rubber-band + overscroll "+" page | ✅ horizontal wheel over the sidebar (Shift-wheel anywhere) + overscroll "+" page | ◐ sideways scroll over the sidebar steps one project; no slide, overscroll page, or theme blend |
| Mouse back/forward buttons switch project | ✅ buttons 3/4 over the sidebar, while swipe switching is on | ✅ XButton1/2 anywhere in the window, always on | ❌ |
| Drag bottom-bar dots to reorder projects | ✅ system drag; target dot shows its icon (no insertion line) | ❌ (↑↓ buttons in Manage Projects only) | ❌ (menu Move left/right only) |

## 2. Projects

| Feature | macOS | Windows | Linux |
|---|---|---|---|
| Create project | ✅ draft page slid in past last project | ✅ draft page slid in past last project | ◐ modal form |
| Suggested/derived project key while typing | ✅ live suggestion + "Tasks show as KEY-1" preview | ◐ suggestion placeholder + live hint; key box takes 10 chars, core refuses over 5 on Create | ◐ no live suggestion; empty key derived by core at create; field capped at 5 chars |
| Rename project inline | ✅ double-click title, ⌃⌘R, menu | ◐ sidebar header only, from the project menu's Rename (no double-click; not on the page header) | ◐ project form only |
| One project menu everywhere | ◐ identical from title, sidebar, dots, list, menu bar; Home tiles have none | ✅ same from sidebar header, dots, Home tiles, list (page header has none) | ◐ shorter menu (no Rename, New Module, Manage Projects; adds Move left/right); page-header ⋯ and dot right-click only; Home tiles have none |
| Manage projects (list, reorder, archive/restore, delete) | ✅ sheet, drag reorder | ◐ ↑↓ reorder, no drag | ◐ no manage page; restore only inside Settings |
| Archive / restore project | ✅ | ✅ | ◐ restore via Settings list only |
| Delete project with confirmation | ✅ cascading-delete warning | ✅ | ✅ |
| Project Settings | ◐ name/key/notes/repo/icon/label renames/new label atomic on Save; label color and delete write immediately | ◐ labels write immediately; refused key does not roll them back | ◐ name/key/icon/theme only; no notes, repo, or label editing |
| Git repository linking in GUI | ✅ path field + folder chooser | ❌ CLI (`repository` command); FFI could set it via `save_project_settings`, unwrapped in C# | ❌ CLI |
| Project color as its own picker | ❌ color token assigned by rotation at creation, never editable; theme colors are separate | ◐ theme's first color becomes the project color | ❌ color token assigned by rotation at creation, never editable; theme colors are separate |
| Project icon picker (emoji + symbols + clear) | ◐ search in emoji tab only; 111 SF Symbols (mostly filled) | ◐ search in emoji tab only; 19 symbols drawn from vector paths, rest mapped to Segoe glyphs (some shared) | ◐ search in emoji tab only; 111 symbols redrawn from Phosphor paths |
| Tabs Overview/Work Items/Modules/Labels with shortcuts | ✅ ⌘1–4 (the tab is still named Board) | ✅ Ctrl+1–6: Canvas (Ctrl+5) and Prototypes (Ctrl+6) come after Work Items, and the older tabs keep their numbers | ◐ tabs exist, no shortcuts (the tab is still named Board) |

## 3. Board, list & lanes

| Feature | macOS | Windows | Linux |
|---|---|---|---|
| Work Items header: count of the items the view shows, icon view switcher with a shortcut per view, one Filters button with a chip per filter in use | ◐ tab named Board; a Layout menu and a Filters menu, no count, no view shortcuts, no chips but the module chip | ✅ count chip follows the view and the filters; List, Kanban, Calendar, Spreadsheet, Gantt icons (Ctrl+Shift+1–5, also in Ctrl K and the View menu); chips with ✕ and Clear all; text buttons fold to icons below 1000 px | ◐ tab named Board; layout buttons and a Filters menu, no count, no view shortcuts, no chips but the module pill |
| Kanban board with backlog-first column toggle | ✅ lanes 240–300pt, shrink to 240 before scrolling | ✅ width clamped 240–380 | ✅ 304px columns |
| Board cards: type/id/title/property chips | ✅ priority, ≤2 labels or "N labels", module, due, agent | ✅ priority, start and due date as one range (red when overdue), module, labels (one "N labels" chip past one), agent, blocked; the chips change the value in place; an item without dates gets a calendar button on hover | ◐ every label as its own chip (no ≤2 / "N labels" cap); labels and module only on the current project's board; no blocked chip |
| Priority fades to neutral gray on done items | ❌ stays in priority color (Urgent stays red) | ✅ Urgent badge and signal bars use gray/tertiary on board, list, and Home; green reserved for Done/Improvement | ❌ stays in priority color |
| Card density Comfortable/Compact | ✅ | ✅ | ✅ |
| Click card selects; click title again renames inline | ✅ board; in List, double-click the title renames | ◐ board only; in List, double-click opens the edit sheet | ◐ click selects; no inline rename (panel title only) |
| Drag card between lanes / reorder in lane | ✅ live lifted overlay, glides into slot | ✅ ghost card, 185ms landing glide | ◐ GTK system drag, snapshot icon, hovered column tinted; no insertion indicator or reflow |
| Swimlanes None/Module/Priority/Label, collapsible | ✅ (collapse state session-only) | ✅ (collapse state in-memory) | ❌ no swimlanes |
| Swimlane drag reassigns module/priority/label | ✅ | ◐ reassigns; dropping into another cell of the same lane doesn't reorder | ❌ |
| Inline new-task field per lane | ◐ top/bottom position setting, stays open after each task; header "+" opens the New Work Item sheet when swimlanes are on | ◐ position setting, stays open after each task; New task stays pinned under the cards while they scroll; no field with swimlanes on (header "+" does nothing there) | ◐ field always at the column bottom; header "+" only switches insert to top; closes after each task; no setting |
| Add lane | ✅ starts In Progress | ✅ starts In Progress | ◐ only from a lane's "…" menu (backlog's included); starts To Do, change via its "Type: …" items |
| Lane rename / retype (Counts As) / move / delete | ✅ "…" and right-click menus; delete sends tasks to the previous board lane, else next, else Backlog | ✅ same | ◐ "…" menu only (no right-click); delete sends tasks to Backlog |
| Empty-lane hints | ✅ "Drop tasks here" / "No matching tasks"; "Empty" in swimlane cells | ◐ plain lanes only; swimlane cells are an empty bordered box | ❌ no empty-lane hint (cards + New task row only) |
| Gantt view (bars from start to due date by module, three scales, today mark) | ◐ read-only: click selects the item into the panel; no dragging, no dependency arrows; zoom not remembered | ◐ read-only: click opens the item, dates change in the panel or by command; bars in the status color, redder over the last 7 days before an open item's due date and red once overdue, with the title inside when it fits; no dragging, no dependency arrows | ◐ read-only, one scale (weeks): no zoom, no title beside a bar (tooltip); no dragging, no dependency arrows |
| Gantt scales Week/Month/Quarter kept per project, ISO week numbers in the header, Duration column, today column, arrows to bars out of view, row count | ❌ Days/Weeks/Months zoom, not remembered; no week numbers, no duration | ✅ | ❌ one scale (weeks); no week numbers, no duration |
| Calendar view (month or week, always with the weekend; the week number on each row; items on their due date, bars from start to due date; Today, first weekday) | ❌ | ✅ drag to another day moves the dates; `+` on a day adds an item due that day; four lines a week, then "+N more"; arrow keys between days; options kept per project | ❌ |
| Calendar: items without a due date listed under the grid, draggable onto a day | ❌ | ✅ first 60 shown | ❌ |
| Spreadsheet view (a row per item, a column per property, fixed first column, values changed in the cell, title edited in place) | ❌ | ✅ Status, Priority, Type, Start date, Due date, Module, Labels, Created, Completed, Commit; rows made as they scroll into view; arrow keys between cells, F2 for the title; quick add under the rows | ❌ |
| Spreadsheet: sort by a column (header click: up, down, board order; or the arrow menu in each header, which also hides the column), hide columns, change widths, kept per project | ❌ | ✅ | ❌ |
| Analytics panel for a project (from the Work Items header, the Project menu, and the command bar): Total, Backlog, To Do, In Progress, Done, Overdue, each a button that shows those items in Work Items | ❌ | ✅ a dialog; the numbers come from the core (`project_analytics`); archived items are left out | ❌ |
| Analytics charts: Created vs Done over the last 12 weeks or months with the same numbers as a table to copy; open and done items by priority, type, label, module, or lane; each module's progress ring | ❌ | ✅ drawn by the app; a tooltip per point and bar, a legend on each chart; the two menu choices are kept | ❌ |
| List view grouped by lane | ◐ no drag; always shows backlog, ignores swimlanes | ◐ no drag; always shows backlog, ignores swimlanes | ◐ no drag; always shows backlog; opening a row clears active filters |
| List rows: chips that change the value in place (status, priority, start and due date as one range, module, labels), every group folds (kept per project), quick add and Load more under each group | ❌ read-only chips; no folding, no quick add in the list | ✅ empty values show as quiet chips on hover or focus; Done groups fold by the Done lanes setting | ❌ read-only chips; no folding, no quick add in the list |
| Task context menu (card and row) | ✅ rename, pin, status/priority/type/labels, copy ID, release, archive, delete | ✅ same + Open…, Add Link… | ◐ Move to lane (lands at its end), pin, release, archive, delete; no rename, copy ID, or field pickers |
| Delete key deletes selected task, Esc deselects | ✅ ⌫ on board and List (honours confirm setting); Esc on board and in panel | ◐ board: Delete (honours confirm setting) and Esc; no Esc in List or panel | ◐ Esc closes the panel; no Delete key |
| Keyboard move to prev/next lane, mark done | ✅ `[` `]` and ⌘↩ | ✅ Ctrl+`[`/`]` and Ctrl+Enter | ◐ Ctrl+`[`/`]` puts the task at the end of the lane (top on macOS/Windows); Ctrl+Enter |
| Done lanes time window (7d/30d/all) | ✅ | ✅ | ✅ |
| Done lanes collapse/hide (Expanded / Collapsed rail / Hidden) | ❌ | ✅ per-project setting, animated rail & List drawer, drag-to-Done drop target, Ctrl+Shift+D | ❌ |
| Any lane folds to a narrow strip (kept per project) that still takes a dropped card | ❌ | ✅ fold button in the lane header and the lane menu, unfold by clicking the strip; shared with the List view's groups | ❌ |

## 4. Task detail & creation

| Feature | macOS | Windows | Linux |
|---|---|---|---|
| Inspector panel with Details/History tabs | ✅ 330pt right-side panel, Board tab (Kanban or List) | ✅ 356px column, Work Items tab (Kanban or List) | ✅ 360px column beside the page |
| Expand panel to full edit sheet (⌘O) | ✅ | ✅ Ctrl+O | ❌ no expand sheet anywhere |
| Title/notes autosave with dirty indicator | ✅ 2s pause, Return, blur, or ✓ | ✅ 2s pause, ✓ buttons, Return, blur | ◐ Return or focus-leave only (title, notes, due); no ✓, no timer |
| Status/Type/Priority/Module editing in panel | ✅ status moves task to top of lane | ✅ status moves task to top of lane | ✅ status moves task to end of lane |
| Labels editor in panel | ✅ chips + "+" toggle menu | ✅ chips + toggle menu | ✅ checkboxes, saved when popover closes |
| Start date editing (never after the due date) | ✅ calendar + No Start Date in the panel; Today / Tomorrow / In a week in the sheet | ◐ calendar + clear (✕) in panel; not in the sheet | ✅ typed `YYYY-MM-DD` field in the panel and the New work item form, like the due date |
| Due date editing | ✅ calendar picker with Today / No Due Date in panel; quick presets in sheet | ◐ calendar + clear (✕) in panel, no Today shortcut there; presets in sheet | ◐ free-text YYYY-MM-DD entry, no calendar |
| Created/Completed timestamps in panel | ◐ Completed and Committed rows; Created only in History | ✅ Created, Updated, Completed | ◐ Created only |
| New/Edit work-item sheet | ✅ 820pt; due date presets only (no calendar) | ◐ 820–900pt; due date presets only; no commit field | ◐ 520px create-only dialog (no edit mode); no labels or commit fields; free-text due; create-then-update in two steps, always at the lane end |
| Images on a work item (attach, preview, delete; PNG, JPEG, WebP, GIF kept by the core beside the store) | ❌ CLI (`attach`, `attachments`, `detach`; MCP `attachments`, `get_attachment`, `remove_attachment`) | ✅ paste a screenshot in the panel, previews, delete, per-project clean-up; shows images the command or an agent attached within a second | ❌ CLI |
| "Create more" (keep entering tasks) | ✅ | ✅ | ❌ |
| Copy task ID | ✅ panel, menus (⌥⌘C for full commit hash) | ✅ panel and card menu | ❌ no clipboard code in the GUI |
| Delete task with optional confirmation | ✅ setting "Ask before deleting" | ✅ same setting | ◐ always confirms; no setting |

## 5. Markdown notes editor

| Feature | macOS | Windows | Linux |
|---|---|---|---|
| Live Preview: caret line raw, other lines formatted | ✅ all lines formatted when unfocused | ◐ rendered preview surface when unfocused, the same sizes as the editing view; while editing no line shows its markers, the caret's line included (a code block keeps its two ``` lines in gray, has no panel, and a checkbox shows as `[ ]`) | ✅ marks hidden off the caret line |
| Block/inline subset (headings, lists, quotes, rules, bold, italic, strike, code, links) | ✅ | ✅ | ◐ h4–h6 render at h3 size; no nested inline marks; `__bold__` renders as italic; only `- [x]` counts as done; rules dimmed, not drawn (`***`/`___` unsupported); list markers and `[ ]` not redrawn |
| Clickable checklist toggle | ❌ drawn glyphs; complete by editing text | ✅ a checkbox in the preview surface; a click on the `[ ]` while editing | ❌ not clickable |
| Clickable links | ✅ in the editor (`.link` attribute, AppKit's own link click; no custom handler) | ◐ preview surface only; http/https/mailto only | ❌ underlined but not activated |
| Fenced code panel + language label + copy button | ✅ one rounded panel per fence | ◐ panel + copy in preview; no panel/copy in edit mode | ❌ dimmed fences, single mono style |
| Syntax highlighting in fences | ✅ 14 grammars, 41 fence aliases | ✅ same 14 grammars, 44 fence aliases | ❌ |
| ⌘B / ⌘I wrap selection | ✅ (⌘B bold, ⌘I italic) | ✅ Ctrl+B/I; pressed again in bold or italic text they take it off; with nothing selected they take the word at the caret | ◐ Ctrl+B/I, toggles off when the selection includes the marks; does nothing without a selection (macOS/Windows insert an empty pair) |
| Formatting toolbar on every description field (work item Notes and How to test, the sheet's Description and How to test, the project Description): paragraph, headings 1 to 3, bold, italic, strikethrough, bulleted, numbered, checklist, quote, link, image; More: inline code, code block, rule | ❌ | ✅ a `CommandBar` with a shortcut for each (Ctrl+Alt+0 to 3, Ctrl+Shift+X/7/8/9/./K, Ctrl+E); buttons that don't fit fold into More; a link's address is typed in the Link button's box; Image attaches a file to the work item (task panel only) and draws nothing in the text | ❌ |
| List keys while editing: Enter starts the next item (numbers count on), Enter on an empty item ends the list, Backspace at the start of a heading, item, or quote removes its marker | ❌ | ✅ also Backspace and Delete step over hidden markers | ❌ |
| Editor grows with text then scrolls | ✅ between min/max heights | ◐ grows in panel; capped with scroll in sheet | ◐ panel: fills the remaining height and scrolls; new-item dialog grows uncapped |

## 6. Home, overview, filters, modules, labels, pins

| Feature | macOS | Windows | Linux |
|---|---|---|---|
| Home reachable from sidebar | ◐ no Home button; ⌘0, palette, or launch setting | ✅ Home nav item | ✅ Home tab |
| Home blocks: overdue, due this week, in progress, projects grid | ◐ blocks exist; task rows and project tiles have no context menus | ✅ in the dashboard below (Deadlines takes the place of Overdue and Due this week); rows and tiles have context menus | ◐ blocks exist; rows/tiles have no context menus |
| Home as a dashboard of every project: numbers (open, in progress, due this week, overdue, done this week), Deadlines by date group, In progress with lane and agent, Recent work items with what changed, Recently done, project tiles with a bar by status, Up next; from the core's one `home` call | ❌ the four blocks above | ✅ `HomeView`; project icons in the project's color on rows and tiles; rows are buttons (Tab, Return, Space); lists show 8 rows and Show all; one column under 1300 px, three from there | ❌ the four blocks above |
| Overview page | ✅ stat tiles (incl. Overdue), progress, due-soon and completed cards, clickable label/module cards, Edit Project… | ◐ no stat tiles (progress card with open/in-progress captions); labels card has no per-label progress | ◐ display-only: progress + lane counts, nothing clickable |
| Project description on the Overview (Markdown, edited in place) | ✅ Live Preview card; saved after a 2 s pause and on leaving the field | ✅ same editor as work item notes; saved after a 2 s pause and on leaving the field | ✅ saved on leaving the field |
| Long project description: cut at about 12 lines with a fade and Show more / Show less, no scrolling inside the card; lines at most 900 px long | ❌ | ✅ editing shows it whole; kept per project until the app closes | ❌ |
| Filters Type/Priority/Labels/Module | ✅ | ✅ one Filters button, accent colored while a filter is on; also by Status, and Overdue from an Analytics number | ✅ |
| Filter state persistence | ◐ session only; cleared on project/Home change and when a task opens from Home, search, or Overview; kept across tabs | ◐ same as macOS | ◐ session only; also cleared on every tab switch and when opening a List/Home row |
| Active module scope chip with clear | ✅ module chip (no label chip) | ✅ a chip with ✕ in the filter row, like every other filter in use | ✅ pill with ✕ clears it (Filters button also tinted) |
| Display menu: card fields, backlog, density, done window | ✅ | ✅ (+ swimlanes here, not in Settings) | ✅ (+ card glass/solid; no swimlanes anywhere) |
| Board display settings per project | ❌ one global UserDefaults set for every project | ✅ layout, backlog, density, swimlanes, done window, card fields, and card style under `boardPrefs` in `settings.json`; a project with none starts from the previous global value | ❌ one global key=value set for every project |
| Modules tab: cards, progress, editor | ✅ name + description in one sheet; cards fill the page width, or a list view with the sidebar's progress ring | ✅ name + description in one editor; cards fill the page width, or a list view with the sidebar's progress ring | ◐ create asks name only; description via separate prompt; cards fill the page width, or a list view with the progress ring |
| Archive and unarchive modules | ✅ Archived section on Modules; archived modules and their pins are hidden from the sidebar | ❌ | ❌ |
| Module delete confirmation | ❌ immediate | ❌ immediate | ✅ confirms |
| Labels tab + management (add/rename/recolor/delete) | ✅ managed in Project Settings; tab is display + "View on Board" | ✅ managed in Project Settings; tab adds progress bars | ✅ managed on Labels page |
| Pin task/module to sidebar + reorder pins | ✅ drag reorder | ✅ native drag + Move up/down | ◐ Move up/down via context menu only |
| Progress ring on sidebar modules (Done, then each In Progress lane) | ✅ pinned modules too; numbers in the tooltip | ✅ pinned modules too; numbers in the tooltip | ✅ pinned modules too; numbers in the tooltip |
| Foldable sidebar sections (Pinned/Modules/Labels) | ✅ remembered globally by name | ✅ remembered globally by key | ❌ sections always expanded |
| Counts on the sidebar's page rows (open and overdue work items, modules, labels; open items per label) | ❌ | ✅ | ❌ |
| Progress by lane in the sidebar (a bar by status, a row per lane that shows that lane in Work Items) | ❌ | ✅ a Lane filter chip in the Work Items header takes it off | ❌ |
| Up next card in the sidebar (the item an agent is working on, else the top To Do item) | ❌ | ✅ can be turned off in Settings › Sidebar | ❌ |
| Cycles tab/page/picker/pins | ❌ | ❌ | ❌ (core store CRUD exists, no CLI either; see Appendix A) |

## 7. Search & command palette (⌘K / Ctrl+K)

| Feature | macOS | Windows | Linux |
|---|---|---|---|
| Cross-project search: projects, tasks, modules | ✅ core-ranked; 40 tasks, ≤8 projects, ≤8 modules | ✅ core-ranked; 40 tasks, ≤8 projects, ≤8 modules | ◐ core `search`; 12 tasks, ≤8 projects, ≤8 modules; list doesn't scroll |
| Settings reachable from palette | ✅ opens pane, scrolls, highlights row | ✅ opens pane and highlights the card | ❌ settings are not searchable |
| Palette command breadth | ✅ ~28 command builders (navigation, project, tab, layout, swimlanes, task actions, connectors), expanded per project/lane; no import/export | ✅ same set minus connector and Swimlanes commands (25 builders); no import/export | ◐ 9 hardcoded commands (new item/project, home, Kanban, List, sidebar, settings, export, import), matched by title substring, no keywords |
| Labels as search results | ❌ (label names are match fields, not results) | ❌ | ❌ |
| Empty-query project switcher | ✅ all projects + 2 new commands | ✅ all projects + 2 new commands | ❌ only the 9 commands; results appear on typing, above the commands |

## 8. Links, commits, history & agent claims

| Feature | macOS | Windows | Linux |
|---|---|---|---|
| Internal links blocks/relates/evidence in GUI | ✅ Add Link sheet (⌘L), Links section, badges, open target, http evidence, remove | ✅ Add Link dialog (Ctrl+L), badges, open target, launch http evidence, remove | ❌ CLI (`link`/`unlink`) |
| Blocked chip on board (unfinished blocker) | ✅ board cards only | ✅ board cards only | ❌ |
| Outside (connector) links shown on a task | ✅ read-only chips; click opens URL (disabled without one), copy ID/URL | ❌ | ❌ CLI (`connections`) |
| Outside links create/disconnect in GUI | ❌ CLI/connector only | ❌ CLI only | ❌ CLI only |
| Commit ID set/view/unlink in GUI | ✅ field with resolve, unlink, copy full hash; Show/Hide Commit Date ⌥⌘D | ❌ C# model drops the fields; stored commits silently preserved | ❌ GUI; values preserved untouched through edits / CLI |
| Commit details (full `git show`, open on GitHub/GitNav) | ✅ local sheet + external destinations (setting), Open Commit ⌥⌘O | ❌ | ❌ |
| History tab per task | ✅ actor + sync outcome (applied/older/refused) | ✅ actor with its mark + relative time; filter by actor | ◐ field, values, timestamp; no actor, no outcome |
| Restore a single history change in GUI | ◐ task changes (`t<seq>`) only; no project-level (`e<seq>`) | ❌ no `Seq` in C# model, no wrapper, no button | ❌ CLI (`restore-change`) |
| Archive/restore task + archived-items view | ✅ sheet per project | ✅ dialog per project | ✅ page per project (rows cannot be opened) |
| Delete archived task for good | ✅ always confirms (ignores the delete setting) | ✅ inline confirm | ✅ confirms |
| Who made and who finished a work item, with the agent's mark | ❌ CLI (`created_by`, `completed_by`; `tasks --created-by`, `--completed-by`) | ◐ card, List row, panel (Created by, Finished by), History; Display switch "Agents". The provider's own logo for Cursor and Mistral, letter tiles for the others (their files could not be got yet); not in Filters, Home, or the other views yet | ❌ CLI |
| Agent chip / held-by display | ✅ card, row, panel (blocked highlighted on card/row) | ✅ card, row, panel | ✅ card, row, panel |
| Release a held task from GUI | ✅ panel, menus, palette, ⌥⌘L | ✅ panel, menus, palette, Ctrl+Alt+L | ✅ panel button and card menu |
| Claim a task / set yourself Working or Blocked in GUI | ❌ by design (apps never claim) | ❌ by design | ❌ by design |

## 9. Settings, appearance, themes & app icon

| Feature | macOS | Windows | Linux |
|---|---|---|---|
| Settings window with panes + search jump-to-setting | ✅ 880×700 default (resizable, Esc clears search then closes), 7 panes, ⌘F search, ⌘K handoff, scroll + highlight | ✅ 880×700 default (resizable, Esc clears search then closes), 6 panes (no Connectors), Ctrl+F search, Ctrl+K handoff | ◐ single 440px modal, subset of controls, no search, no panes |
| Appearance system/light/dark + accent choice | ✅ follows system accent option | ✅ follows Windows accent option | ✅ follows GNOME scheme/accent when available (other desktops: light unless set); accent defaults to blue, system accent is opt-in |
| Global interface style (glass vs solid everywhere) | ✅ Liquid Glass / Solid setting | ◐ experimental "tinted search and menus" toggle only | ◐ translucent CSS on board cards only |
| Card glass/solid style | ✅ own setting, real glass effect | ◐ "Acrylic" label over a translucent brush in dark mode only; light cards opaque white (no AcrylicBrush used) | ◐ Display menu picker; board cards only, Home blocks stay solid |
| Per-project theme editor (≤3 colors, Auto/Light/Dark, intensity, grain) | ✅ Arc-style dot field, live preview, saves on close | ✅ same editor; swatch pages unlabelled | ✅ same editor incl. live preview |
| Theme tint scope (window+sidebar / sidebar only / off) | ✅ | ✅ | ❌ no setting; theme always tints window, sidebar, and page |
| App icon picker, 10 styles × light/dark look | ✅ live Dock icon; Finder icon updates at next build | ✅ runtime `.ico`, applies immediately | ◐ name-only dropdown, no thumbnails; writes hicolor PNG |
| Open at launch (Home or last project) | ✅ | ✅ | ◐ last project restored; no setting |
| Settings storage | ✅ UserDefaults | ✅ `settings.json` beside the store | ✅ key=value file in XDG config |

## 10. Import, export & backup

| Feature | macOS | Windows | Linux |
|---|---|---|---|
| Export all data to JSON | ✅ ⇧⌘E | ✅ Ctrl+Shift+E | ✅ Ctrl+Shift+E |
| Export one project | ✅ Project menu | ✅ Project menu | ✅ Project menu |
| Import with Merge / Replace All | ✅ mode alert, summary alert | ✅ mode dialog, summary dialog | ✅ confirm dialog (merge default); Replace writes a safety backup first; summary in a generic message dialog |
| Import older export versions (v1–13) | ✅ same core importer | ✅ | ✅ |
| Automatic daily backup, keep newest 14, Back Up Now | ✅ launch check + Data pane | ✅ hourly timer + Data pane button | ◐ startup/hourly check, keeps 14 (pre-import backups count, and one skips that day's automatic backup); no Back Up Now, no on/off setting |
| Open data file / backups folder in file manager | ✅ "Show in Finder" | ✅ Explorer select/open | ❌ store path shown, no open action |

## 11. Connectors

| Feature | macOS | Windows | Linux |
|---|---|---|---|
| Connector management GUI (install, fields, secrets, permissions, schedule, test, actions, log, run/stop, reset) | ✅ Settings › Connectors, full manifest-field rendering | ❌ CLI (`bin\openboard.exe connector …`) | ❌ CLI (`openboard connector …`) |
| Per-project connector enable + settings | ✅ in Project Settings | ❌ CLI (`connector enable/set … --project`) | ❌ CLI (`connector enable/set … --project`) |
| Scheduler runs while the app is open | ✅ in-process hub, 1s generation poll | ❌ run `connector serve` separately | ❌ run `connector serve` separately |
| Attention indicator outside Settings | ✅ puzzle button appears in the bottom bar while a connector needs attention | ❌ | ❌ |
| Run All Connectors from menu/palette | ✅ ⌥⌘R | ❌ CLI (`connector run ID` each, or `connector serve`) | ❌ CLI (`connector run ID` each, or `connector serve`) |
| Connector questions (e.g. S3 Sync's Send or Discard after rejoining) | ✅ dialog over the window with Decide Later, and on the connector's row | ❌ CLI (`connector run ID` prints it; `--action` answers) | ❌ CLI (`connector run ID` prints it; `--action` answers) |

## 12. Keyboard, menus, platform & agent entry points

| Feature | macOS | Windows | Linux |
|---|---|---|---|
| Menu bar with the full command set | ✅ App/Edit/File/Project/View/Task menus | ✅ title-bar File/View/Project/Task/Help (no Swimlanes item: Display menu only) | ❌ no menu bar; popovers, context menus, tooltips only |
| Keyboard Shortcuts help | ❌ | ✅ Ctrl+/ dialog renders the command table | ❌ |
| Shortcut on every menu/context action | ◐ 4 menu items have none (Archived Work Items, Delete Project, Archive Task, Delete Task); context-menu actions have none | ◐ 8 menu commands have none (Exit, Archived Work Items, Delete Project, Archive Task, Delete Task, Agents guide, Check for Updates, About); context-menu actions have none | ◐ limited global set (Ctrl+0, Ctrl+,, Ctrl+Shift+I/E, Esc, …; no tab, lane-create, or module shortcuts) |
| Live reload when CLI/agent writes externally | ✅ 1s `data_version` poll; skips during a drag, inline rename, or New Project form; panel merges edits | ✅ same poll, same skips; panel protects unsaved text | ◐ 1s poll, never pauses; each reload rebuilds page and sidebar, dropping half-typed inline entries, open popovers, and a drag in flight |
| CLI available from shipped install | ✅ app binary itself, via `Contents/Helpers/openboard` symlink | ◐ separate `bin\openboard.exe`; GUI ignores its own argv | ✅ same binary: any argument runs the CLI |
| MCP server (`openboard mcp`) | ✅ same binary | ✅ `bin\openboard.exe mcp`; Settings buttons copy Windows + WSL commands | ✅ same binary |
| Sync feed `changes` / `apply` / `batch` | ❌ GUI · ✅ CLI | ❌ GUI · ✅ CLI | ❌ GUI · ✅ CLI |
| Install `openboard` on PATH from inside the app | ❌ `mac/build.sh` links `~/.local/bin/openboard` on local builds; DMG installs get none | ✅ Settings toggle edits user PATH | ❌ `install.sh` copies it to `~/.local/bin` (PATH not edited) |
| App updates | ◐ OpenBoard › Check for Updates… and a daily check at launch (Settings › General); installs from `OpenBoard.dmg` after checking its SHA-256, but this repository's releases carry a DMG only when `MAC_RELEASE` is set; no progress or cancel | ✅ Help › Check for Updates…, a check at every launch and every hour while open (Settings › General); downloads the zip from GitHub releases, checks its SHA-256, replaces the app folder and restarts; progress and cancel | ✅ Settings › Updates and Ctrl K, a daily check at launch; downloads the archive, checks its SHA-256, replaces its own binary and restarts (release builds on x86-64; no progress or cancel) |
| Toasts: an update is offered in a corner of the window, not a dialog (Install and Restart, Later for an hour, Don't show again until the next launch; progress and errors in the same toast) | ❌ alerts | ✅ `ToastHost`: bottom right, one at a time, 15 s (5 s for "up to date"), waits while a dialog is open, F6 and Esc, read by Narrator | ❌ a dialog |

## 13. Canvas

| Feature | macOS | Windows | Linux |
|---|---|---|---|
| Canvases: boards of nodes and arrows in a project (shapes, text, tables, images, groups, work items), listed, read, made, changed, archived, and restored | ❌ GUI · ✅ CLI | ✅ a Canvas tab after Work Items (Ctrl+5) lists the project's canvases as cards with their counts, when they changed, and who made them; the sidebar's row counts them; New canvas, and Rename, Duplicate, and Archive from a card's menu; Archived lists the archived ones with Restore and Delete; an agent's change shows within a second | ❌ GUI · ✅ CLI |
| A canvas drawn in the page: shapes, text, tables, images, groups, work items, and arrows with labels; pan (drag, wheel, arrow keys), zoom (Ctrl+wheel, +, -, 1), Fit (Home) | ❌ | ✅ drawn with the app's own elements, no web view; only what is in view has elements, text gives way to one line and then to boxes as it gets small; a double-click on a work item node opens the item | ❌ |
| Search finds canvases by their name and by the text in them | ❌ | ✅ Ctrl K, a Canvases section; opens the canvas in its project | ❌ |
| Editing a canvas: add a box, text, table, group, or image; move, resize, connect with an arrow, edit text, color, shape, align, group, duplicate, delete; Undo and Redo; paste a picture or text | ❌ GUI · ✅ CLI (operations by id) | ◐ a toolbar over the canvas and the pointer and keys on it (double-click adds a box or edits text, drag moves, the corner resizes, a drag from a selected node's side draws an arrow, Shift+click and Shift+drag select several, Del, Ctrl+Z, Ctrl+Y, Ctrl+D, Ctrl+G, Ctrl+A, Ctrl+V, arrows nudge); every edit is one operation by id, so an agent's edit of another node is kept; no properties panel (Color, Shape, and Align are menus), a table is edited as lines of text, arrows keep their ends, a copy stays in its original's group, no menu bar items for these keys; written without the app on screen | ❌ GUI · ✅ CLI (operations by id) |
| Mermaid text (flowchart, erDiagram) taken in as real nodes and arrows, laid out by the core | ❌ GUI · ✅ CLI | ◐ Ctrl+V, or Add › Paste, with Mermaid text on the clipboard adds the diagram to the open canvas in one group, with Undo; no way to start a canvas from Mermaid in the list | ❌ GUI · ✅ CLI |
| Hand off: a canvas as text to build from (outline, tables as Markdown, flows as Mermaid, open comments, work items) | ❌ GUI · ✅ CLI | ❌ GUI · ✅ CLI | ❌ GUI · ✅ CLI |
| Comments on a canvas: on a node, an arrow, a spot, or the whole canvas; open until resolved, with a reply; agents read the open ones with what each is on | ❌ GUI · ✅ CLI | ◐ a Comments panel beside the canvas (write one on the selected node, on a right-clicked spot, or on the canvas; Resolve, Reopen, Show, Show resolved), a marker with the count on what has open comments, and the open count on the card, the header's button, and through the sidebar's row; a comment is plain text here, not formatted Markdown, and one on an arrow is written by an agent or the command only | ❌ GUI · ✅ CLI |
## 14. Prototypes

Clickable HTML pages an agent writes into a project, to agree on how something works before it is
built. The core keeps them (`core/src/prototype.rs`), so the command and MCP have them everywhere.

| Feature | macOS | Windows | Linux |
|---|---|---|---|
| Prototypes tab: a project's prototypes as cards with state, version, open comments, errors of the last run, and who made it | ❌ GUI · ✅ CLI and MCP | ✅ with a picture of the page as it was last opened (a cache, 30 KB each at most) | ❌ GUI · ✅ CLI and MCP |
| A prototype runs inside the app, shut in: its own address and stored data, no network, no new windows, downloads, or permissions | ❌ | ✅ WebView2, made on the first open, one reused for all, suspended off the page and closed a minute after it is left | ❌ |
| Prototype toolbar: Reload, Desktop / Tablet / Mobile width, Page and Code (the version's files, read-only, in the syntax colors) | ❌ | ✅ also says when a newer version was saved and what the page was refused | ❌ |
| ⌘K / Ctrl+K finds prototypes of every project by name or id | ❌ | ✅ | ❌ |
| Prototype comments: comment mode marks an element of the page for a comment, a list beside the page with resolve and reopen and the agent's reply | ❌ GUI · ✅ CLI and MCP (read, resolve with a reply) | ✅ | ❌ GUI · ✅ CLI and MCP (read, resolve with a reply) |
| Prototype state (Draft, In review, Approved; only the app approves) and versions (the last 20, any of them shown again) | ❌ GUI · ✅ CLI and MCP (Draft and In review) | ✅ | ❌ GUI · ✅ CLI and MCP (Draft and In review) |
| JavaScript errors of a prototype's last run: a marker on its page and card, and agents read them | ❌ | ✅ also files that did not load | ❌ |
| Prototype tweaks: the knobs of its `tweaks.json` (number, color, switch, choice) move the running page; where they are left is saved and agents read it | ❌ GUI · ✅ CLI and MCP (read the values) | ✅ | ❌ GUI · ✅ CLI and MCP (read the values) |
| Prototype variants: up to three takes (A, B, C) on a version, switched on the page, one picked to go on with | ❌ GUI · ✅ CLI and MCP (save a variant, read the pick) | ✅ | ❌ GUI · ✅ CLI and MCP (save a variant, read the pick) |
| Prototype hand-off: the approved version's files, picked variant, tweak values, comments, and work item in one call for the agent that builds it | ❌ GUI · ✅ CLI and MCP | ✅ More › Copy hand-off command; the call itself is the command's and MCP's | ❌ GUI · ✅ CLI and MCP |
| Prototype extras: Save as zip, Show folder, Open in browser, New work item from this, Clear the page's stored data, and Settings › Clear prototype data | ❌ | ✅ | ❌ |
| Prototype linked to a work item | ❌ GUI · ✅ CLI and MCP | ✅ set on the prototype's page; the work item's Links show it and open it | ❌ GUI · ✅ CLI and MCP |

## Appendix A — Core capabilities with no (or CLI-only) GUI surface

These live in `core/`; except where noted they work identically through the CLI/MCP
binary on all three platforms, and the GUIs above simply don't expose them.

- **Cycles:** full CRUD on the store (`cycles`, `create_cycle`, `update_cycle`,
  `delete_cycle`), reachable through UniFFI and the FFI dispatch only — **no CLI command
  or MCP tool**, and no GUI calls them (Windows has wrappers, unused). Task `cycle_id` and
  cycle pins are stored; cycle writes enter the change feed, round-trip through
  export/import/apply, and `e<seq>` changes can be restored. Cycle names are not indexed
  by `search.rs`.
- **Canvases:** `core/src/canvas/` (tables `canvas`, `canvas_change`, `canvas_comment`): documents in the
  JSON Canvas shape, checked and saved whole, nodes without a position placed by the core, History as
  operations, images once per project by content, comments that are open until resolved, Mermaid
  flowchart and erDiagram text read into nodes, and the hand-off of a canvas as text (`canvas_handoff`,
  on the command and MCP only). MCP tools and `openboard canvas…` commands on every
  platform; the FFI dispatch has one `canvas` call for the apps. Canvases travel in the export file (v17,
  without images and History) and are **not** in the sync feed; connectors cannot call the canvas tools.
- **Sync feed:** `changes` (with `--follow`, `--connector`), `apply`, hybrid clocks and
  per-field last-writer-wins are `pub(crate)` in the core — CLI and connectors only. GUIs
  instead poll `data_version()` once a second.
- **Batch:** `openboard batch` (one transaction, `$N.field` references) — CLI/connector only.
  MCP has `update_tasks` (many edits, one transaction) and `create_tasks`.
- **Small answers for agents:** `list_tasks` pages over MCP (`limit`, `offset`, `total`),
  `get_task` leaves History out unless asked, writes answer with what changed, and
  `claim_task` with a project picks and claims the top To Do item — CLI/MCP only.
- **Agent-only tools:** `claim_task`, `set_agent_session` (Working/Blocked). No shipped GUI
  calls them: macOS uses `claim_task` only in seed data and never calls
  `set_agent_session`; Windows uses `ClaimTask` in seed data and `SetAgentSession` in tests
  only; Linux calls neither (only `release_task`).
- **Connector permissions model:** `read/write-tasks/links/create/delete/apply` are enforced
  for running connectors by `core/src/connector/guard.rs`; the declared `network` permission
  is shown at install time but explicitly unenforced, and `set_project_repository` maps to
  no permission (connectors can never call it).
- **Store methods present on bridges but unused by GUIs** (non-test call sites):
  - all three: the cycle methods; `search_tasks` (tasks-only search); `create_project` (GUIs use
    `create_project_from`; macOS calls it only in seed data).
  - macOS: `set_outside_state`, `disconnect_task`, `outside_link`,
    `connector_state`, `set_connector_state`; `connect_task` only in connector checks.
  - Windows, not wrapped in C# (10 of the 65 FFI methods): `save_project_settings`
    (atomic; also the only FFI path that can set a repository), `update_task_from`
    (field-level merge; Windows uses full-object `update_task`), `restore_change`, and the
    seven outside-link and connector-state methods (`outside_links`, `outside_link`,
    `connect_task`, `set_outside_state`, `disconnect_task`, `connector_state`,
    `set_connector_state`). Wrapped but unused: cycles, `SearchTasks`, `CreateProject`.
  - Linux: item links (incl. `blocked_task_ids`), outside links and connector state, cycles,
    `create_project`, `update_task_from`, `restore_change`,
    `save_project_settings`, `suggest_project_key`, `rename_project`, repository and commit.
- **FFI gaps:** the dispatch lacks `project_repository`, `set_project_repository`,
  `commit_details`, and `resolve_commit`, and the connector hub (`connector/app.rs`) is
  UniFFI-only. Windows could set a repository through `save_project_settings` and set or
  clear a commit id through `update_task` (C# `TaskItem` lacks the field; an omitted
  `commit_id` keeps the stored one, so Windows edits never drop a commit), but reading the
  repository path, commit details, and connectors need an ABI addition.

## Appendix B — Corrections to `windows/PARITY.md` (verified against source)

`windows/PARITY.md` is materially stale. Claims found wrong in the current code:

1. Export format is **v14** (`transfer.rs`). Older versions still import.
2. Default window size is **1320×840 scaled** to the display (min 800×560); PARITY gives only the macOS 1280×800 and implies Windows matches.
3. There is **no F11/fullscreen toggle** (PARITY §2.4 Windows column); the app only reacts if the presenter is already fullscreen.
4. Store errors surface as a closable **InfoBar**, not a ContentDialog (§2.10 wrong).
5. Pinned-row reorder is native drag on `Button` rows plus Move menu items, **not a ListView**.
6. Sidebar section folding is **one global set** for all projects; PARITY §3.5's "remembered for every project" is ambiguous and reads as per project.
7. The pager commits at **>30%** progress or on flick; the 45% in PARITY §3.6 is the macOS column, so Windows' threshold is undocumented.
8. **Drag-to-reorder projects does not exist** — Manage Projects uses ↑↓ buttons; dots have no drag handlers (§3.9 wrong; §15.2's Windows column says only Ctrl+Alt+P).
9. The New Project key box allows 10 chars with casing only (core validates ≤5 alphanumerics on submit); the hint reads `KEY-12`, not `KEY-1`.
10. Theme swatch pages are **unlabelled** chevron cycles; "No color" exists only on page 3.
11. Page-header icon-click and name-double-click rename are **not wired** there. The sidebar header has the icon click; its name is a button that opens the project list, and Rename is in the project menu.
12. Overview has **no stat tiles at all** (a Progress card with open/in-progress captions; Overdue only as a heading in the Due dates card), and the Overview labels card has **no per-label progress** (progress lives on the Labels tab).
13. Lane width clamp is **240–380**, not 240–300.
14. Card titles wrap to **4 lines**, not 3; the "glass" card style is a translucent brush labelled Acrylic, translucent only in dark mode — **no `AcrylicBrush` is used anywhere**.
15. Board landing glide is **185ms** in code, not 0.17s (cosmetic).
16. List rows show **all** labels, not 2; double-click opens the edit sheet, it does not rename.
17. The panel due-date picker has **no Today shortcut** (quick dates exist only in the sheet); it does have a ✕ "No due date" clear button.
18. Checklist click-toggle and link activation work only in the **unfocused preview surface**; in edit mode they are inert, and tapping preview to edit places the caret at the end.
19. "**Every action has a menu item and a shortcut**" is false: 7 menu commands have no shortcut, and all context-menu-only actions have none (§17 wrong).
20. The store-failure text is "Your data could not be opened.", not "Can't Open Your Data" (cosmetic).
21. Undocumented but present: swimlanes board, internal item links with blocked chip (Ctrl+L), mouse XButton project switching, `APP_PICK_FILE` test hook, notes-editor undo/redo (Ctrl+Z/Y), the Help menu (Keyboard Shortcuts, Agents guide, About; §17 lists only File, View, Project, Task). (Palette Settings results and the Ctrl+Shift+P alias *are* documented, in §16.8 and §17.) Undocumented and absent: connectors UI, outside links, cycles UI, repository/commit UI, history restore, atomic project-settings save.

## Appendix C — Platform-only features (no equivalent to compare)

- **macOS:** Liquid Glass material system with macOS 15 fallback (`Theme.swift`); Dock icon
  restyled at runtime in the chosen style/look; traffic lights repositioned to toolbar
  height and hidden with the sidebar; sidebar peek with 350ms grace; AppKit menus as
  fallback when SwiftUI sidebar context menus don't appear; Show in Finder for the data
  file, backups, and connector folders.
- **Windows:** Mica backdrop with theme wash/gradient/grain layering; separate Settings
  *window* (NavigationView) instead of a pane; Keyboard Shortcuts dialog (Ctrl+/); "tinted
  search and menus" experimental overlay tinting; runtime-generated multi-size `.ico` app
  icon; Settings buttons that copy `claude mcp add` commands for Windows and WSL; PATH
  install toggle; honours the Windows Animations setting and High Contrast; notes editor
  with its own 200-step undo/redo and plain-text paste; per-project board display settings
  (`boardPrefs` in `settings.json`); priority icons fade to neutral gray on done items;
  `AutomationId`s on nearly every interactive element (not the Add Link dialog's fields)
  driving the WinApp UI tests.
- **Linux:** compact mode under 1100px (panel replaces sidebar, Home stacks) for tiling
  compositors; Cairo-drawn 16px-grid UI icons with no icon-theme dependency (project
  symbols on a 256 grid from Phosphor paths); bundled Inter font registered process-only
  via fontconfig; `GSK_RENDERER=cairo` default with measured rationale; `ob-` CSS class
  namespacing so desktop themes can't restyle the app; first-run hicolor icon installation
  and a rootless `install.sh` (binary + desktop entry).
- **All platforms (by design):** no collaborators/members, no notifications,
  no widgets — the apps are local-first and single-user.
