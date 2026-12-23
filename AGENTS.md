# Working with OpenBoard tasks

OpenBoard is a local project manager. You can read and change its work items with the `openboard`
command, or with its MCP server (`openboard mcp`). Both use the same rules as the app, every change
shows in the app within a second, and each edit is kept in the task's History.

## Names

- Projects have a key: `WEB`. Use it wherever a project is asked for (the name works too).
- Tasks have an id: `WEB-12` (project key, dash, number). Ids never change.
- Status is a lane. Use the lane name ("In Progress", "Review") or a status word:
  `backlog`, `todo`, `doing`, `done`. A project may have several lanes of one status.
- Labels and modules are named per project. Unknown names are refused with the list of real ones;
  run `openboard projects` to see them, or create them with `label-add` / `module-add` (`create_label` / `create_module`).
- Priority: `none`, `low`, `medium`, `high`, `urgent`. Type: `task`, `bug`, `feature`, `improvement`.
- Due dates and start dates are `YYYY-MM-DD`. A start date is the day work begins; it can't be after the due date.

## Command

Every command prints JSON. Errors go to stderr with exit code 1 and say what to fix.

```
openboard projects                                  projects, keys, notes, lanes, labels, modules
openboard repository WEB /absolute/path/to/repo     link local working tree (empty path unlinks)
openboard tasks WEB [--status doing] [--label Bug] [--module Launch] [--blocked] [--all] [--archived]
              [--agent claude] [--session working] [--limit 50] [--offset 50]
              [--created-by claude] [--completed-by codex]
                                                    open work items in board order (--blocked shows only blocked items,
                                                    --all adds done, --archived lists the archived ones instead);
                                                    with --limit or --offset, one page: {total, offset, tasks, next_offset};
                                                    --created-by and --completed-by take an agent's name or its
                                                    provider (claude, openai, gemini…), `you` (the app), or `cli`
openboard next [WEB] [--label Bug] [--module Launch] top open To Do item by priority, due date, and position
openboard show WEB-12 [--history]                   one item with notes, how to test, and links; --history adds its
                                                    change history (each entry includes `actor`)
openboard search "header bug" [--limit 20]          search every project
openboard add WEB "Title" [--notes …] [--status todo] [--priority high] [--type bug]
              [--how-to-test …]
              [--commit-id abc1234]
              [--due 2026-12-01] [--start 2026-11-20] [--label Bug] [--label Design] [--module Launch] [--top]
openboard label-add WEB "Perf" [--color orange]     create a label in a project
openboard module-add WEB "Checkout" [--description …] create a module in a project
openboard label-edit WEB Bug [--name …] [--color …] rename or recolor a label
openboard module-edit WEB Launch [--name …] [--description …]
openboard project-add "Mobile App" [--key APP] [--icon …] [--color teal]
openboard project-edit WEB [--name …] [--key …] [--icon …] [--color …] [--notes …]
openboard lane-add WEB Review --status doing [--index N]
                                                    a board lane (todo, doing, done); N counts from
                                                    0 after the backlog
openboard lane-edit WEB Review [--name …] [--status …] [--index N]
                                                    tasks in it follow a new status
openboard edit WEB-12 [--title …] [--notes …] [--append-notes …] [--status doing]
              [--how-to-test …]
              [--priority …] [--type …] [--due 2026-12-01 | --no-due] [--start 2026-11-20 | --no-start]
              [--commit-id abc1234 | --no-commit-id]
              [--label …]… [--add-label …] [--remove-label …] [--module … | --no-module]
              [--agent-session blocked | working --agent claude --claim KEY]
openboard claim WEB-12 --agent claude [--force]     take it before you start: moves it to In Progress;
                                                    prints the claim KEY, yours alone
openboard claim WEB --agent claude [--label Bug] [--module Launch]
                                                    take the project's top To Do item (the one `next` names)
                                                    in one step; prints null when To Do is empty
openboard release WEB-12 [--agent claude --claim KEY]
                                                    hand it back unfinished, for another agent
openboard move WEB-12 "In Progress"                 same as edit --status
openboard done WEB-12                               move to the Done lane
openboard archive WEB-12                            hide it from the board; kept, with its history
openboard restore WEB-12                            bring an archived item back to its lane
openboard history WEB-12 [--actor codex]            the item's History; each entry has a `change` id
openboard history WEB [--actor codex]               History of the project, its lanes, labels, modules
openboard restore-change t12                        set back the value that History entry set, as a
                                                    new edit (brings back an item deleted elsewhere)
openboard link WEB-12 blocks WEB-15                 link items (`blocks`, `relates`) or add `evidence` (<url-or-path>)
openboard unlink WEB-12 <link-id>                   remove a link by its id from `show`
openboard attach WEB-12 shot.png [more.jpg]…        add images to an item (PNG, JPEG, WebP, GIF; 10 MB each)
openboard attachments WEB-12                        its images: name, path, size, media type
openboard detach WEB-12 <image-name>                delete one image, by its name from `attachments`
openboard connect WEB-12 github "o/r#24" [--url …]  for connectors (command only): tie an item to one
                                                    outside item per connector (again moves it)
openboard connections [WEB-12] [--connector github] [--outside-id "o/r#24"]
                                                    outside links; with --outside-id, the item it's tied to
openboard connect-state WEB-12 github '{"title":"…"}'
                                                    what both sides last agreed on ('' clears)
openboard disconnect WEB-12 github                  untie it; nothing changes over there
openboard delete WEB-12 --yes                       delete for good (no undo); prefer archive
openboard export [FILE] [--project WEB]             all data, or one project, as an export file
                                                    (printed when there is no FILE)
openboard import FILE [--replace --yes]             add an export file's items (same ids are
                                                    overwritten); --replace deletes everything first
openboard import-file WEB export.csv                import Jira CSV, Linear CSV, or GitHub gh JSON offline
openboard changes [--since SEQ] [--follow] [--skip-device ID] [--connector NAME]
                                                    every change after SEQ, one JSON line each
                                                    (--follow keeps printing new ones; leave out
                                                    what device ID made), for sync and connectors;
                                                    --connector starts at its saved position and
                                                    leaves out its own writes (OPENBOARD_ACTOR=NAME)
openboard connector-state github [--position SEQ] [--set KEY=VALUE]… [--unset KEY]… [--clear]
                                                    what a connector keeps on this device: its place
                                                    in the feed and small values (not synced or
                                                    exported); in a batch it saves with the writes
openboard apply < CHANGES                           apply change lines from another device: per
                                                    field the newest edit wins, older ones are kept
                                                    in History
openboard discard-changes --after SEQ               take back this device's own changes after SEQ
                                                    that were never sent (for sync connectors)
openboard batch < CALLS                             many calls, one transaction: JSON lines like
                                                    {"tool": "update_task", "args": {"id": "WEB-12", …}};
                                                    "$1.id" is call 1's answer's id; the first failure
                                                    saves nothing (no delete, export, or import)
openboard connector list | show ID                  installed connectors, their settings and last run
openboard connector add FOLDER [--yes]              shows what it asks for; --yes adds it (an update
                                                    keeps its settings and secrets)
openboard connector set ID KEY [VALUE] [--project P] [--unset]
                                                    a setting; a secret is read from stdin
openboard connector enable|disable ID [--project P] turn it, or its work for a project, on or off
openboard connector every ID 10m|"0 9 * * 1-5"|default
                                                    run a scheduled connector less often, or at the
                                                    times of a cron line (local time)
openboard connector run ID [--check | --options NAME | --action ID [--input PATH]]
openboard connector log ID | remove ID --yes
openboard connector reset ID --yes                  back to just added: settings, secrets, schedule,
                                                    and what it keeps (`connector-state`) go; it's off
openboard connector serve                           run turned-on connectors by their mode until stopped
                                                    (when the app isn't open; one of the two at a time)
openboard mcp                                       run as an MCP server on stdin and stdout
```

A connector is a folder with `connector.json` and a program, kept beside the store (`Connectors/`).
When it runs, it gets `OPENBOARD` (this command), `OPENBOARD_STORE`, `OPENBOARD_CONNECTOR`, and
`OPENBOARD_ACTOR` set to its id, its settings as JSON on stdin, and may only make the calls its
permissions allow (`read`, `write-tasks`, `links`, `create`, `delete`, `apply`).

Notes are Markdown (headings, lists, `- [ ]` checklists, quotes, code, bold, italic, links); the app shows them formatted.

Work items also have a dedicated How to test field. Use `--how-to-test` on add or edit,
or `how_to_test` with create_task and update_task. An empty string clears this field.

Link each project to a local Git working tree in Project Settings or with `openboard repository`. Commit IDs resolve to a full commit hash and Git's exact committer timestamp (ISO 8601 with timezone). The timestamp is read-only; only its visibility changes. The UI shows seven characters and copies the full hash; agent output and exports retain the full hash. `--no-commit-id` unlinks the commit and clears its derived timestamp. Repository paths are machine-local and excluded from exports. Existing resolved commits remain readable when the repository is offline.

`--label` repeats; on `edit` it replaces all labels, while `--add-label` and `--remove-label`
change some. `--append-notes` adds a paragraph to the notes; prefer it to rewriting `--notes`.
Each change records an `actor` in History: set `OPENBOARD_ACTOR` on the CLI (defaults to `"cli"`),
while MCP records the client's `clientInfo.name` and app edits record `""`.

## MCP

Add it to Claude Code with `claude mcp add openboard -- openboard mcp`. Tools: `set_project_repository`, `list_projects`,
`list_tasks`, `next_task`, `get_task`, `search_tasks`, `create_task`, `create_tasks`, `create_label`, `create_module`,
`update_task`, `update_tasks`, `claim_task`, `release_task`, `archive_task`, `restore_task`, `get_attachment`,
`remove_attachment`, `link_task`, `unlink_task`, `get_history`, `restore_change`. They take the same fields as the command, in snake_case (`append_notes`,
`add_labels`, `include_done`, `archived`, `agent_session`, `blocked`). There is no delete tool: archive instead, which
the user can undo in the app. Export, import, connector links (`connect` and the rest), and creating or editing
projects and lanes (and editing labels and modules) are on the command only;
`get_task` shows an item's `outside_links`.

Answers are kept small, on MCP and on the command:

- `list_tasks` answers in pages over MCP: `{total, offset, tasks}` with 50 items unless `limit` says otherwise (500 at
  most), and `next_offset` to pass as `offset` while there are more. Empty fields are left out of each item.
- `get_task` has no History unless `history` is true; `get_history` has it too. Over MCP a long old or new text in it
  is cut to 200 characters and the entry says `cut`; `full: true` gives it whole.
- `create_task`, `create_tasks`, `update_task`, and `update_tasks` answer with the id, title, status, lane, and the
  fields that were set or changed. Notes and how to test are not sent back: `changed` names them. Read the item with
  `get_task` when you need it whole.
- An edit is saved whole or not at all, and an argument a tool doesn't have is refused, not ignored.
- `update_tasks` takes `tasks`, a list of `update_task` arguments, and makes every edit in one save, or none when one
  is refused: use it for the same change on many items.
- `claim_task` with `project` in place of `id` claims the top To Do item and answers with it whole: one call to pick,
  claim, and read.

## Who made and finished an item

Every item names who made it and, once it is done, who finished it: `created_by` and `completed_by`, the actor
names from its History (`claude-code`, `codex`, `cli` for the command with no `OPENBOARD_ACTOR`, empty for an
edit in the app). They are read from History and can't be set. `completed_by` is the actor of the last move into
a Done lane and is gone when the item is reopened. The apps show them with the agent's mark, so use your own
name as the actor. `list_tasks` filters by them (`created_by`, `completed_by`): give a name, or a provider to
match all of its agents (`claude` finds `claude-code`; `openai` finds `codex` and `gpt`).

## Images

A work item can hold images (screenshots, mockups). Give `attachments`, a list of absolute file paths, to
`create_task`, `create_tasks` (per item), or `update_task`: the files are copied into OpenBoard's folder beside
the store, so the originals can go. PNG, JPEG, WebP, and GIF are taken, told apart by their content, 10 MB each
at most; anything else is refused and nothing is saved. `get_task` lists an item's images under `attachments`
(name, path, size, media type) without their content. `get_attachment` with the item's id and an image's `name`
returns that one image for you to look at; ask only for the ones you need, each is a few thousand tokens.
`remove_attachment` deletes one. Adding and removing are in the item's History. Deleting an item deletes its
images; archiving keeps them. Export, import, and sync leave images out.

## Claiming work

When more than one agent works on a board, claim an item before you start, so no other agent takes
it. `claim_task` with your agent name (`claude`, `codex`; letters, digits, `.`, `-`, `_`) moves the
item to In Progress and marks it `working` for you; the board shows who holds it. The answer has a
`claim` key, given only to you: keep it for as long as you hold the item, and never use a key you
didn't get from your own claim. Another session with the same agent name has its own key, so it
can't take or change your claim. If another agent or session holds the item, the claim is refused:
pick another item. With `project` in place of an id, `claim_task` picks the top To Do item itself, so two
agents never start on the same one. Set `agent_session` to `blocked` (with your `agent` and `claim`) when you're stuck
and keep the item; claiming it again with your `claim`, or setting `working`, goes on. When you
finish, move it to `done`, which ends the claim; to stop without finishing, `release_task` it with
your `agent` and `claim`. `force` takes over an item another agent or session left behind (a lost
key included); use it only when the user asks. To see what you hold, list your items with `agent`
and `session`.

## Good habits

- Read before you write: `show` the task, or `tasks` the lane, so you don't duplicate work.
- Keep titles short and put detail in notes. Add what you did with `append_notes`.
- Claim a task (or move it to `doing`) when you start it and move it to `done` when it's finished.
- The data is the user's own. To get rid of a duplicate or dropped item, archive it; delete only
  when the user asks.

## Where the data is

`~/Library/Application Support/OpenBoard/OpenBoard.sqlite` on a Mac, `~/.local/share/OpenBoard/OpenBoard.sqlite`
on Linux, and `%APPDATA%\OpenBoard\OpenBoard.sqlite` on Windows. Pass `--store <path>` or set
`OPENBOARD_STORE` to use another file, for example a copy in `/tmp` for trying things out.

<!-- The app's built-in guide (`openboard help`, the MCP server's instructions) ends above this line. -->

# Working on OpenBoard's code

## Development workflow

- Work on Windows tickets one at a time in the **OpenBoard** project (`OB`). Keep the macOS and Linux apps in the repository for future ports.
- Move the selected ticket from To Do to In Progress before making changes. Develop and commit directly on `main`. Create a branch only when the user asks for one.
- Add a checklist to the ticket's **How to test** field before coding. Include setup, steps, expected results, and relevant edge cases. Keep test results in Notes.
- Build and test the changed Windows executable with a separate test store. Use automated checks and hands-on UI checks where available. Record the commit, the results, and any checks still needed on the ticket.
- Run one OpenBoard app instance at a time. Close the current instance gracefully before launching a test build, and finish the required checks successfully before marking a ticket Done.
- After running the available checks, move the ticket to Testing for review. Move it to Done once the required checks and review are complete.

For agents and people changing OpenBoard itself. A native macOS project manager for one person:
Rust core plus a SwiftUI app, local SQLite data, no server, no Xcode project.

## Layout

- `core/` Rust crate `openboard-core`: models, rules, SQLite (`rusqlite`, bundled), JSON export and import. All logic and validation live here.
  - `src/store.rs` the `ProjectStore` object exported to Swift; task edits record a `TaskChange` each (the task's history). `src/db.rs` schema migrations and queries. `src/transfer.rs` export and import. `src/search.rs` the ⌘K search: every word must match somewhere (title, notes, id, labels, module, cycle, project), ranked, any script.
  - `src/attachments.rs` images on work items: files in `Screenshots/<project id>/<task id>/<32 hex>.<ext>` beside the store (the folder the Windows app always pasted into), no table. It checks what is added (PNG, JPEG, WebP, GIF by their first bytes, 10 MB, never through a linked folder), writes through a temporary file, and `ProjectStore::add_attachment` / `remove_attachment` record a History entry (`attachment`). Images added inside a transaction that spans several calls (`update_task`, `batch`) are deleted again if it is undone (`settle_attachments`). The Windows app reaches it through `ffi.rs` (`ScreenshotFiles.cs` is only its C# face); the Mac and Linux apps have no attachments UI.
  - `src/provider.rs` the one table that turns an actor name from History into a provider (`claude`, `openai`, `gemini`, …, `agent` for a name it doesn't know, `you` for the app, `cli`), by how the name starts, and `matches` for the `created_by` and `completed_by` filters. A task's `created_by` and `completed_by` are History's answer (the actor of the `created` entry; the actor of its latest `status` or `created` entry, shown only while the task is done), kept in two columns by a trigger on `task_change` (`add_task_makers` in `db.rs`), so every path that writes History keeps them right and a list reads no History. No store method writes them, and `feed.rs` leaves them out of the change feed (`LOCAL_FIELDS`). The apps ask the table through `ffi.rs` (`agent_provider`).
  - `src/home.rs` is Home across all projects in one read (`ProjectStore::home(today, today_started)`, `"home"` on the C ABI; not exported to Swift yet): the five numbers, Deadlines with their group (overdue, today, tomorrow, this week, next week, later up to 30 days; weeks run Monday to Sunday), In progress with the lane's name, the 10 items changed last with their latest History entry in words (`describe`), the 10 finished last, and per project its counts by status, next due date, last change, and Up next (`next_key`, the same order `next_task` uses). The store has no time zone, so the app passes its date and when that day began. Archived projects and items are left out. The apps draw what it returns and decide nothing.
  - `src/update.rs` reads GitHub's answer for the newest release for the Mac and Linux apps' update check (`newer_release`: newer than the running version, published, with this platform's file, downloaded from this repository only). The Windows app has the same rules in C# (`Updater.cs`); change both together.
  - `src/agent.rs` what agents use: tools (`list_projects`, `list_tasks`, `get_task`, `search_tasks`, `create_task`, `update_task`, `update_tasks`, `claim_task`, `release_task`, `archive_task`, `restore_task`, `link_task`, `unlink_task`, the connector links for the command only (`connect_task`, `list_connections`, `set_connection_state`, `disconnect_task`, kept in `outside_link`; `get_task` shows them), `get_history`, `restore_change`, `get_attachment`, `remove_attachment`, plus `delete_task` and `list_attachments` for the command only: agents archive instead) that take names people see (`WEB-12`, lane names, label names), the MCP handler, and the command-line parser. `src/bin/openboard.rs` is the `openboard` command (`openboard mcp` serves MCP on stdio). The first part of `AGENTS.md` (above its marker line) is the guide built into the binary (`openboard help`, MCP `instructions`), so keep it in step with the tools.
- `mac/` the macOS app: `Package.swift`, `Info.plist.in`, `build.sh`, `Sources/`, `Tests/`, `tools/` (`snap.sh`, `stress.sh`, `make_icon.swift`). Run `swift build` and `swift test` from inside it. A `build.sh` at the repo root only calls `mac/build.sh`, and the DMG still goes to `dist/` at the root. Names below that don't start with `core/`, `linux/`, `windows/`, `samples/`, or `assets/` (`Sources/`, `tools/`, `build.sh`) are inside `mac/`.
- `mac/Sources/OpenBoardCore/` and `mac/Sources/OpenBoardCoreFFI/include/` are generated by `mac/build.sh` (UniFFI). Never edit them; they are git-ignored.
- `mac/Sources/OpenBoard/` the SwiftUI app. `AppModel.swift` holds state and calls the store (projects, labels, modules, and lanes in `AppModel+Projects.swift`; work items, export, and import in `AppModel+Tasks.swift`); views stay thin. The loaded arrays are written only in `AppModel.swift` (`reload`, the `replaceLocally` helpers), and `attempt` wraps every store call so a failure shows as `errorMessage`. `Entry.swift` is `@main`: the app, or the agent command when started as `openboard`.
  - Window (`ContentView.swift`): no title bar and no split view. The sidebar and the page sit side by side on one background (sidebar material plus the project theme); the page is a rounded card inset by the page frame (Settings > Appearance, ⌥⌘F), so sidebar and frame read as one surface. The sidebar resizes by its edge (210 to 320 pt) and hides with ⌘S (`model.isSidebarVisible`); hidden, it takes the traffic lights with it and peeks in from the left edge. The selected work item opens in `TaskPanel` (`TaskDetailView.swift`) on the right, on the same background, with Details and History tabs. Title and notes save after a 2 s pause, on Return, on leaving the field, or with the ✓ that shows while they're unsaved; everything else saves at once. The store folds a title or notes change into the previous one to the same field within a minute (`record_text`), so History shows one entry per edit. Replacing the `.sidebar` command group drops groups placed `before: .sidebar`, so the View menu items all live in one `CommandGroup(replacing: .sidebar)`.
  - Navigation: the sidebar (`SidebarView.swift`) works like Arc's Spaces: one project page at a time (its tabs Overview, Board, Modules, Labels, then pins, modules, and labels), project icons along the bottom. `SpacePager.swift` slides pages on a two-finger swipe (a local scroll-event monitor, since SwiftUI has no trackpad swipe), the mouse's back and forward buttons over the sidebar (the same monitor, `.otherMouseDown`, buttons 3 and 4, one project per press), or icon click; pages trail the fingers on a short spring and give way past 45 %, release plays a set-length timing curve, the content switches halfway through a slide's duration while the pages keep their own anchor until it ends (timers, not SwiftUI animation completions, which didn't fire reliably), and only the small pager views read the offset, so nothing heavy redraws mid-slide. `SpaceTheme.swift` holds each project's theme (up to three colors, Auto/Light/Dark sidebar, intensity, grain) and blends two themes by the pager's progress over sidebar and window. `ThemeEditor.swift` is the Arc-style editor popover; it previews live and saves on close. `NewProjectPage.swift` is the New Project form: a sidebar page after the last project (`SpacePager.draftID`, a "+" page on overscroll), backed by `model.projectDraft` and saved only by Create (`create_project_from`). `ProjectMenu.swift` is the one project menu everywhere (its items are data, `ProjectMenu.items`, so `AppKit/SidebarMenuFallback.swift` can show them as an AppKit menu when a right-click in the sidebar brings up no SwiftUI menu); `SpaceBar.swift` is the bottom bar: the project list on the left, the projects in the middle as dots like Arc's (four show, more scroll; the current one shows its icon), New Project on the right; `IconPicker.swift` is Arc's space icon picker (Emoji with search and categories, Icon with filled symbols, trash to clear); project icons never sit on a color tile; a project without an icon (the picker's trash) shows a folder on pages and a dot in the bottom bar; `ProjectList.swift` is the list of all projects (⌘P, the list button in the bottom bar); `ManageProjectsView.swift` reorders, archives, and restores. `Pins.swift`: pinned tasks, cycles, and modules, and `SidebarSection` (folding titles). `PaletteCommand` (`PaletteCommands.swift`) lists the commands ⌘K can run. Liquid Glass goes through `Theme.swift`: `liquidGlass(in:)` for surfaces (cards, the task panel's groups), `glassButton()` and `glassMenu()` for buttons and menus (`GlassCapsuleButtonStyle`, a capsule of glass sized by the control size; prominent tints it with the accent; bordered on macOS 15). Every button and menu we style is glass (except the bottom bar's two end icons, bare like Arc's): icon-only ones round (`glassButton(circle: true)`, `glassMenu(circle: true)`), text ones capsules; tabs are `GlassTabs`, dates `GlassDatePicker`, the ⌘K panel and Home/Overview/Modules/Labels cards glass. No `.borderless`/link-style buttons, materials, or segmented pickers in the app's own UI. Native controls (forms, toggles, sliders, Settings, alerts) already draw in the macOS 26 style. Settings › Appearance › Interface style (`SettingKey.interfaceStyle`) turns all of that solid: `liquidGlass(in:)` then draws the control background and a hairline, like a solid board card, so nothing else calls `glassEffect`. Board cards keep their own setting and pass it as `style:`. `mac/tools/snap.sh` can't capture glass (and pages with glass menus come out without their header), so check glass on screen. Solid does show: `solid-*.png`, with `INTERFACE` lines that count each page's glass layers (0 as Solid), and `APP_SET=interfaceStyle=solid` takes every other shot solid too. Tab views live in `ProjectView.swift` and `PlanningViews.swift`. Cycles were removed from the app; Rust still stores and exports them so old data isn't lost. Work items show as Kanban (`BoardView`, backlog as the first column), List, or Gantt (`GanttView.swift` draws what `Gantt.swift` plans: one bar per dated item from its start date to its due date, by module; read-only; the same rules as the Windows `Gantt.cs`, change them together). `ModuleProgress.swift` counts a module's work for the ring on sidebar module rows and the Modules list view (`SettingKey.modulesView`); `ProjectDescription` in `PlanningViews.swift` is the Overview's Description card, the project's notes in a `MarkdownEditor`, saved after a pause and on leaving the field. Gantt, the ring, the Modules list, the Description card, the start date, and the wide Home and Overview (three columns from `WidePage.minWidth`) were written without a Mac at hand: the Mac workflow is their only compile check so far. `TaskPanel` is the inspector, `NewTaskSheet` the create modal, `SearchPalette` the ⌘K search across all projects (projects, work items, modules) and command bar. Notes are Markdown, edited like Obsidian's Live Preview (`Markdown.swift`): `MarkdownEditor` is an AppKit text view (TextKit 1) where the line with the caret shows its Markdown and the other lines, or all of them once focus leaves, show formatted; `MarkdownStyler` sets the styles and marks characters to hide or draw as a bullet or box, and the layout manager delegate does the hiding. Headings, lists, checklists, quotes, fenced and inline code, rules, bold, italic, strikethrough, links; ⌘B and ⌘I wrap the selection. A fenced block (```` ```yaml ````) is one rounded panel drawn behind its lines (`drawBackground`), with a copy button, the language as its label, and colors from `SyntaxHighlighter` (keywords, strings, numbers, comments, keys, tags; per line, about 25 languages). The editor is as tall as its text (`sizeThatFits`) between `minHeight` and `maxHeight` (220 to 460 in the work item sheet, 150 to 360 in the task panel), then scrolls inside its box with a scroller; sizing the editor itself keeps it top aligned (a `.frame` around it would center it), and its text and placeholder colors resolve against the project theme appearance, not the system one. `NOTESFIT` lines and `edit-work-item-long-*.png` check it. `MARKDOWN` lines and `notes-editing-*.png` check it. `NewTaskSheet` is the work item sheet (820 wide): it creates a new item (`TaskDraft`), or edits a selected one opened from the task panel's expand button or Task › Open… (⌘O) (`TaskDraft(editing:)`, saved by `AppModel.apply`). Return in the title creates or saves. Shared card parts and menus: `TaskParts.swift`; chips, type and priority icons, palette, and `FlowLayout`: `Theme.swift`.
  - Board dragging (`BoardDrag.swift`) is a plain `DragGesture`, not system drag and drop: the lifted card is a live overlay. On release the task moves at once (lanes reflow while the overlay glides, 0.17 s on a timing curve, not a spring, so it ends on time), the real card waits invisible in its slot, and it takes the overlay's place in the same frame. System drag and drop drops its image on mouse-up and the card reappears elsewhere, which reads as a jump. Lane items carry their own bottom gap instead of stack spacing, so a collapsed dragged card leaves no gap. `mac/tools/snap.sh` logs `DROP` lines; every gap must be 0.
  - The Dock icon (`DockIcon.swift`) is always set at run time (256 px in an 8-bit context, 256 KB), even when it matches the icon `mac/build.sh` baked in (`OAIconStyle`, `OAIconLook`), so it never shows in macOS 26's gray box for icons it can't use as they are. The bundle's `.icns` (`AppIconBundleArt`) stays out of that box too: full-color PNGs (macOS 26 boxes grayscale ones), the tile on the 824-in-1024 grid, no shadow or outline. Check with `NSWorkspace.shared.icon(forFile:)` on a fresh copy with its own bundle id (icons are cached).
  - App icons: 10 drawn styles in black and white, each in a Light look (white tile) and a Dark look (black tile), in `AppIconArt.swift` (shared with `mac/tools/make_icon.swift`, so SwiftUI only, no SF Symbols: their license bars icon use). Settings › Icon picks style and look; the look is the user's choice and doesn't follow the system's dark mode. `DockIcon.swift` shows the choice in the Dock. `mac/build.sh` bakes the choice (or `APP_ICON=<style>`, `APP_ICON_LOOK=light|dark`) into the `.icns`.
  - Updates (`AppModel+Updates.swift`): OpenBoard › Check for Updates… and a launch check at most once a day (`checkForUpdates`, `lastUpdateCheckAt`; never with `APP_STORE`). It fetches the newest release, lets the core pick the update, downloads `OpenBoard.dmg`, checks its SHA-256, and starts a `/bin/sh` script that waits for the app to quit, copies the new app beside the old one, swaps them, and opens it. Its alerts are plain `NSAlert`s. Written without a Mac at hand: the Mac workflow is its only compile check so far.
  - Settings: keys, defaults, and option enums in `Settings.swift`; the window in `SettingsView.swift`, laid out like System Settings: the panes in a fixed 200 pt sidebar under a search field (⌘F), the pane on the right on one surface with its title (the toolbar background is hidden), in an 880 by 700 window that resizes down to 720 by about 400 (Esc clears a search, then closes it); a pane taller than that scrolls. The sidebar doesn't resize or fold: `navigationSplitViewColumnWidth` (min = max; it only takes effect as the sidebar's outermost modifier) fixes its width, and `FixedSidebar` (`AppKit/`) keeps the AppKit split view item from collapsing, which SwiftUI turns back on as it updates. `SettingsWindowSetup` (`AppKit/`) makes the window resizable. The search field (`SidebarSearchField`, an `NSSearchField` in `AppKit/`) sits above the panes' list, not in it: `.searchable(placement: .sidebar)` makes it the list's first row, which scrolls and bounces with the panes. `SettingsCatalog.swift` lists every control with its label, pane, and search keywords; the window takes its labels from it and each row carries `.settingAnchor` (an id to scroll to and the highlight). Typing in the sidebar lists the matches by pane, and picking one, or Return for the first, opens its pane, scrolls to the row, and highlights it; ⌘K finds settings too and hands one over through `model.revealedSetting`. `SETTINGS` lines check both; per-project name, key, icon, color, and labels in `ProjectSettingsView.swift`; its Save and Edit Theme… write the project, renamed labels, and a typed new label in one transaction (`save_project_settings`), so a refused key writes none of it and the typed text stays. Views read settings with `@AppStorage`; the model reads `model.defaults`. Test runs use their own cleared defaults suite. Connectors: Settings › Connectors (`ConnectorsSettings.swift`, the manifest-drawn fields in `ConnectorFields.swift`, per project in `ProjectConnectors.swift`) goes through `AppModel+Connectors.swift` to the core's `ConnectorHub` (`core/src/connector/app.rs`); connector secrets live in one shared item in the system's password store (`core/src/connector/secrets.rs`; one access prompt, changes under a lock file), the app runs the scheduler while it's open unless `openboard connector serve` holds it, polls `generation()` in its 1 s loop, and adds each connector's fields to `SettingEntry.connectorEntries` for search and ⌘K.
  - Design: task ids like `WEB-12`, type icons, colored state icons, signal-bar priorities, bordered property chips, Filters and Display menus, cycles and modules. Keep it lean: no members, views, pages, or analytics dashboards.
- `linux/` the Linux app, crate `openboard-linux`: GTK 4 through `gtk4-rs`, no libadwaita, on the same core by path. One executable, `openboard`: the window without arguments, the agent command with them.
  - `main.rs` holds `State` and `App`. There is no widget state to keep in step: `App::refresh` reloads from the store and rebuilds sidebar, page, and task panel on the next idle (a board is a few hundred widgets). Scroll positions survive through named `Adjustment`s (`App::adjustment`); the task panel is rebuilt only when what it shows changes (`panel::Key`), so typing and focus survive, and its fields save by reading the task at that moment (`App::edit_task`), never a copy from when the widget was built.
  - `assets.rs` what the binary carries: the Inter font (`fonts/`, SIL OFL), loaded for this process only through fontconfig before GTK starts, and the app icons from `assets/icons` for Settings; the first run of a bare binary puts the icon where launchers look.
  - `update.rs` the app's own updates from GitHub releases: it runs `curl`, `sha256sum`, and `tar` (no HTTP client in the binary), reads the answer with the core's `update.rs`, puts the archive's `openboard` in place of the running one by a rename, and starts again once it has quit. Only a release build looks at launch (`OPENBOARD_VERSION`, which `release.yml` stamps in); Settings and Ctrl K look on request.
  - `ui.rs`: widget builders, the icons (drawn with Cairo on a 16 by 16 grid in the text color: no icon theme, no image files), colors, dates, and `stylesheet`, which mixes each project's theme into opaque named colors in front of `style.css`. CSS classes carry an `ob-` prefix because desktop themes style `.card`, `.sidebar`, and `.title`; the provider sits above the user's `gtk.css` for the same reason.
  - `pages.rs` Home, Overview (its Description field is kept across refreshes by `App.overview`, as `panel::Key` does for the task panel), Kanban, List, Gantt, Modules (cards or a list, `modulesView` in the settings file), Labels, archived items. `gantt.rs` plans the Gantt (plain Rust with tests; `pages::gantt` draws it with Cairo at one scale) and `progress.rs` counts a module's work for the ring `ui::ring` draws on sidebar rows and the Modules list. `panel.rs` the task panel. `dialogs.rs` prompts, the work item and project forms, Settings, Ctrl K, export, import. `sidebar.rs`.
  - It draws with Cairo unless `GSK_RENDERER` is set (the numbers are in the README and beside the line in `main`). Below 1100 px wide (`State::compact`, half a screen when tiled) the sidebar gives way to an open task panel and Home stacks.
  - Check: `cd linux && cargo test && cargo clippy --all-targets` (without GTK installed, clippy and `cargo check` still run when each `SYSTEM_DEPS_<LIB>_NO_PKG_CONFIG=1` and `SYSTEM_DEPS_<LIB>_LIB` is set for the GTK libraries; only linking and `cargo test` need the real ones), then look at the window in light and dark with `OPENBOARD_STORE` on a copy in `/tmp`. `linux/install.sh` builds and installs for the user; in a release download it installs the binary beside it (`release.yml` packs it).
- `samples/sample-data.json` is an export file with test data (5 projects, cycles, modules, labels). A Rust test imports it, so keep it in step with the export format.
- Agent claims: a task's `agent` and `agent_session` (`working`, `blocked`, `idle`, or empty) change only through `claim_task`, `release_task`, and `set_agent_session` in `store.rs`, which take an expected owner (agent name and claim key) and check it inside the transaction. The claim key (`agent_claim`, made by `claim_task` and cleared when the claim ends) tells apart two sessions with one agent name; only the `claim_task` answer shows it, and it is never exported or sent over the C ABI. Every agent is its own process with its own connection, so the store opens its connection with `BEGIN IMMEDIATE` as the default: a write transaction takes the file's write lock before it reads, and a store method that changes tasks, lanes, or their order reads what it changes inside its transaction. `upsert_task` leaves both columns alone on an existing row, so a save from an older copy can't undo a claim. Every path that finishes or archives a task (moves, lane retypes and deletes, archive) ends its claim through `end_claim_if_finished`. Import keeps a claim live in the store, brings a file's held claims in as `idle`, and drops invalid names. The apps show who holds an item and can release it (naming the agent they show); they never claim.
- Lanes: every project has one Backlog lane plus board lanes typed To Do, In Progress, or Done. A task's status is always its lane's type; Rust keeps them in sync.
- `assets/` images the apps and the README share: `icons/` (the 10 app icon styles in both looks as 256 px PNGs, which the Linux binary carries; `columns-*` are the logo) and the README's screenshot. There is no website in the repository.

## Toolchain

- Command Line Tools only, no Xcode. Rust via Homebrew `rustup` (keg-only: `/opt/homebrew/opt/rustup/bin`; `mac/build.sh` adds it to PATH).
- Use `@ViewState`, not `@State`: the `@State` macro needs Xcode's SwiftUIMacros plugin. See `ViewState.swift`.
- Run cargo from inside `core/` so `core/.cargo/config.toml` (macOS 15 deployment target) and `core/uniffi.toml` apply.
- Minimum macOS 15: keep `mac/Package.swift`, `mac/Info.plist.in`, and `core/.cargo/config.toml` in sync.

## Build and check

- Rust tests: `cd core && cargo test`. Every rule gets a test here first. The core is formatted with `cargo fmt` (`core/rustfmt.toml`) and has no clippy warnings; CI checks both (`cargo clippy --all-targets -- -D warnings`).
- CI is one workflow per part, each started only by the paths it builds from (`paths:` on push to `main` and on pull requests; any of them can also be run by hand), so a Windows-only or Linux-only change doesn't wait for a Mac runner. `core.yml` (Core: fmt, clippy, tests on Linux) runs for `core/**`, `samples/**`, and `AGENTS.md`, which the core reads with `include_str!`; `mac.yml` (Mac: `SIGN_IDENTITY=- mac/build.sh` on `macos-26` with the newest Xcode) adds `mac/**`; `linux.yml` (Linux: fmt, clippy, tests with GTK 4) adds `linux/**` and `assets/icons/**`, which the binary carries; `windows.yml` adds `windows/**` and `LICENSE`, which the app ships. Each also runs when its own file changes, and a newer push to the same branch cancels its older run. When a build starts reading a file outside these paths (an `include_bytes!`, a `../` in a project file), add that path to its workflow, or a change there ships untested. `release.yml` ignores all of this: a `v*` tag builds and attaches every platform. Mac runners can be short: a job GitHub never starts fails with "not acquired by Runner"; re-run it.
- Agents: the command is the app's own executable started under the name `openboard` (`Entry.swift` checks the name and calls `run_command_line`, which is `core/src/cli.rs`; `src/bin/openboard.rs` is the same for `cargo run` and CI). `mac/build.sh` makes `OpenBoard.app/Contents/Helpers/openboard` a link to `MacOS/OpenBoard` (not in `MacOS/`: the disk ignores case) and links `~/.local/bin/openboard` to it. As an MCP server it rests at about 2 MB. It writes the real store by default; test it with `--store` on a copy in `/tmp` (copy the `-wal` file too). The app polls `PRAGMA data_version` once a second and reloads when another connection wrote; `mac/tools/snap.sh` checks this and logs `AGENT` and `ARCHIVE` lines. Archived tasks (`archived_at`) are left out of `tasks`, search, and the board; `archived_tasks` lists them.
- Build and install: `mac/build.sh` (`--open` restarts the app, `--dmg` writes `dist/OpenBoard-<version>.dmg`, `--clean` removes all build output and stops). `VERSION=x.y.z` stamps a version (the release workflow passes the tag). Local builds sign with the Mac's Apple Development certificate when it has one, so the Keychain's "Always Allow" for connector secrets lasts from build to build (an ad hoc signature changes with every build); `--dmg` and CI stay ad hoc unless `SIGN_IDENTITY` names a certificate (`SIGN_IDENTITY=-` forces ad hoc). The release job signs with the project's own self-signed certificate ("OpenBoard Release Signing", from the `MACOS_CERT_P12` and `MACOS_CERT_PASSWORD` secrets) so the signature, and with it the Keychain's "Always Allow", stays the same from release to release; it is not a Developer ID, so macOS still asks to Open Anyway once. Release builds stay small: symbols stripped (`strip`), the snapshot and stress runners and sample data left out of shipped builds (`--dmg`; plain `mac/build.sh` keeps them for `tools/`), Rust at `opt-level = "s"` (10 % slower than 3 on a 4,000-task search, `"z"` was 60 %), Swift at `-Osize`, and the system SQLite instead of a bundled copy (macOS only; Linux CI bundles it). The shipped app is 5.9 MB (`mac/build.sh --dmg`; a local build with test tools is 6.4 MB). After changes that could move the size or idle CPU and memory, measure again and update the README table.
- Memory: `mac/tools/stress.sh [rounds] [actions] [store]` repeats everyday actions (`Testing/StressRunner.swift`; `APP_STRESS_VIEWS=1` counts the window's AppKit views and layers) and prints footprint and malloc per round; it must level off, not climb. The opt-in actions `theme`, `icon`, `plist`, `sheets`, and `sidebar` open and close those (`popovers alive` should stay 0 or 1); `menu`, `swipe`, and `overlays` scan the sidebar with right-clicks (`RIGHTCLICK` lines) after slides, swipes, popovers, and sheets. SwiftUI's `TextField` leaks a few observers each time it joins the window, so fields shown often use `PlainTextField` (`AppKit/`), and views that show one item after another keep their identity instead of `.id(item)`. SwiftUI's `.popover` keeps every popover it showed alive (1 to 3 MB each), so popovers use `appKitPopover` (`AppKit/AppKitPopover.swift`). Board lanes stack their cards lazily. Sidebar rows are tap targets, not `Button`s (a button adds a focus view and focus ring per row). What memory measurement showed, so it isn't redone: an empty window is about 26 MB, the sidebar adds 7 to 9, Home 6 to 7, a board 13 to 15; Liquid Glass costs 0 to 3 MB, SwiftUI `Menu`s 0.4 MB on a board, and allocator settings (`MallocNanoZone`, `malloc_zone_pressure_relief`) nothing. The traffic lights sit at the roomier toolbar position (`TrafficLights` in `AppKit/MainWindow.swift` moves them, since SwiftUI drops a toolbar from a hidden title bar; `WINDOW` lines). The window opts out of Resume (`ApplePersistenceIgnoreState`, `isRestorable = false`): AppKit photographed the whole window after each change (38 MB at a time); `MainWindowSetup` saves the frame by name.
- After every UI change: `mac/tools/snap.sh`, then look at `/tmp/OpenBoard-shots/*-light.png` and `*-dark.png`.
- Tests, seed data (`APP_SEED=1`), and snapshots run only against `APP_STORE` in `/tmp`. Their code lives in `mac/Sources/OpenBoard/Testing/`, compiled only with `TEST_TOOLS` (`TestTools.swift`); `APP_SET=key=value,…` starts a test run with other settings. Never touch the real store in `~/Library/Application Support/OpenBoard/`.
- A change is done when `cargo test` passes, `mac/build.sh` shows no warnings, and you looked at the light and dark snapshots.

## Rules

- New fields get a migration appended to `MIGRATIONS` in `db.rs` with a default value, so existing data keeps loading. Bump the export `VERSION` in `transfer.rs` when the file shape changes, and keep importing older versions.
- System controls and colors only; the accent is the system accent. SF Symbols for icons inside the app, never in the app icon. `ContentUnavailableView` for empty states.
- Every action has a menu item and a keyboard shortcut (`AppCommands.swift`). ⌘S is our own Hide Sidebar item (no `SidebarCommands()`: there is no split view). SwiftUI re-reads `Commands` only when AppKit updates the menus (before a real key press or when a menu opens); `mac/tools/snap.sh` presses shortcuts through the menu after forcing that update and logs `SHORTCUT`, `SEARCH`, `NEWPROJECT`, `PROJECTMENU`, `PROJECTLIST`, `PINS`, `COMMAND`, `RENAME`, `HISTORY`, `MODAL`, `CREATE`, `MARKDOWN`, `EDIT`, `NOTESFIT`, `MOUSE`, and `LABELS` lines to check; a `FAIL` line makes the run exit with status 1.
- One thing open over the window at a time: the search bar, every sheet, the theme and icon popovers, and the prompts are model state whose `didSet` calls `opened(_:)` (`AppModel.swift`), which closes the rest. A new one of these gets a `Presentation` case there. `MODAL` lines show ⌘K, ⌘N, and ⌥⌘P swapping, sheets included.
- Avoid `⌘⌫` and other text-editing shortcuts for destructive menu items: they fire while typing in a field.
- `FEATURE_PARITY.md` is the feature matrix of the three apps (✅ done, ◐ partly done, with what differs or is missing in the cell, ❌ missing, `CLI` when only the command has it). When you add, finish, or remove a feature in any app, update its cell in the same change: ✅ when it matches the others, ◐ with the gap named when part of it is there. Add a row for a new feature, with every platform's cell filled in, then recount the Summary table (a cell's first symbol decides it) and fix "Headline gaps" and Appendix A if the change touches them. Judge the GUI: a call the bridge offers but no screen uses is still ❌.

# The Windows app

`windows/` is the native Windows port: WinUI 3 on the Windows App SDK, in C# (.NET 8), on the same Rust
core and the same SQLite file format. Its parity checklist is `windows/PARITY.md`.

- `core/src/ffi.rs` is a small C ABI over `ProjectStore`: `ob_store_open`, `ob_store_call(handle, method, args_json)`, `ob_string_free`, `ob_store_close`, plus `ob_default_store_path`, `ob_guide`. Every call takes and returns JSON (`{"ok":…}` or `{"error":{"kind","message"}}`), so the bridge is one function and the rules stay in Rust. A new store method gets a case there and a Rust test.
- `windows/src/OpenBoard.Core/` (net8.0, no UI): `Native.cs` (LibraryImport and a SafeHandle), `ProjectStore.cs` (typed calls), `Models.cs`, and the ports of the Swift app's logic: `AppModel.cs` (state, presentations, every action), `Settings.cs` (a JSON file beside the store), `Markdown.cs` (the Live Preview styler and syntax colors), `PaletteCommands.cs`, `Backups.cs`, `SeedData.cs`, `AppIconArt.cs` (the 10 icon styles, drawn without SF Symbols). `windows/tests/OpenBoard.Core.Tests` (xunit) runs it against the real Rust DLL; it also runs on Linux.
- `windows/src/OpenBoard.App/` is the WinUI app, built in C# with no XAML files, so it type-checks anywhere (`cd windows && dotnet build -p:Platform=x64 -p:WindowsAppSDKSelfContained=false -p:RuntimeIdentifier=win-x64` fails only at the Windows-only packaging steps on Linux). Run every `dotnet` command from `windows/`: `windows/global.json` pins the SDK, and dotnet looks for it only in the current folder and its parents. It is unpackaged and self-contained. `AgentMarks.cs` draws who made or finished an item (`Mark`, `OnCard` for the Kanban card and List row, `Named` for the panel): letter tiles in the app's own style standing in for the providers' logos, a person for the app, a prompt for the command line; `AppModel.ProviderOf` asks the core's table. `MainWindow.cs` (Mica, a tall title bar with the menu bar and search box, the sidebar, the page card, the task panel) rebuilds views from the model a frame at a time; views that hold a focused text field don't rebuild under it. `Commands.cs` is the one table of commands: the menu bar and the keyboard accelerators come from it (macOS ⌘ is Ctrl, ⌥⌘ is Ctrl+Alt, ⌃1–9 is Alt+1–9). `Presenter.cs` shows the model's one open dialog. Colors are Fluent tokens per theme in `Ui.cs`; follow Windows controls and the system accent, never a macOS look. The Board tab has three layouts: Kanban (`BoardView.cs`), List, and Gantt (`ProjectView.Gantt.cs`: one row per dated work item, a bar from its `start_date` to its due date, by module; `Gantt.Plan` in Core decides the rows and the span, the view only draws; read-only so far). The Modules tab shows cards or a list (`modulesView`); card pages lay out with `Parts.CardGrid`, equal columns that fill the row. The Overview's Description card is one `MarkdownEditor` kept by `ProjectView` and moved into each rebuilt page, so typing survives a render. Below 1100 px the sidebar gives way to an open task panel (`MainWindow.SidebarShown`).
- Updates: `Updater.cs` (Core) reads the newest published GitHub release of `Updater.Repository`, takes `OpenBoard-windows-<arch>.zip` only from that repository's release downloads, checks the SHA-256 GitHub reports, unpacks it in `%TEMP%\OpenBoard-update`, and starts a hidden PowerShell that waits for the app to exit (named by process id and start time, since Windows reuses ids), copies the files over the app's folder (adds and replaces, never deletes), and starts it again. `MainWindow.CheckForUpdates` shows it as a toast (`update-available`: Install and Restart, Later, Don't show again; the same toast turns into the download's progress, "Restarting…", or the error with Try Again): Help › Check for Updates… always answers ("up to date" and failures are toasts too), and the app looks by itself when `UpdateSchedule` (Core, `Toasts.cs`; tested with a hand-moved `Day.Now`) says so: 5 s after launch, then every hour, Later an hour from then, Don't show again nothing more until the next launch (kept in memory only), never when `checkForUpdates` is off, and in a test run only when `APP_SET=updateCheckSeconds=N` sets the interval. In a test run `APP_UPDATE_FEED` names a file read in place of GitHub's answer. `release.yml` keeps a release a draft until its zips are attached, so the check never finds one without them; the zip names are part of this contract.
- Home (`HomeView.cs`) draws `model.Home`, the core's `home` call kept until the store's data is loaded again (`Reloaded`) or the day changes: a header with New work item and New project, five numbers (a click brings the matching card into view), then the cards Deadlines, In progress, Recent work items, Recently done, Projects, Up next. Lists show 8 rows and "Show all"; an empty card keeps one line. From `Ui.WidePage` the lists sit in three columns with Projects across the page under them; narrower, down to the 800 px minimum window, every card is one column wide, so a row always has room for its title (text shortens with an ellipsis, never mid-word by clipping). Rows are `home-task-<id>` (Deadlines), `home-doing-`, `home-recent-`, `home-done-`, `home-next-`.
- Toasts: `model.Toasts` (`ToastQueue` in Core's `Toasts.cs`) is what anything asks for a toast with (`Show(new Toast { Id, Title, Text, Buttons, Quiet, Stays, Closed, WaitsForDialogs, Progress })`, `Dismiss(id)`): one shows at a time and the next waits; a toast with the id of one that shows or waits replaces it in place. `ToastHost.cs` draws the current one at the window's bottom right (360 px, 16 px from the edges, the app icon, a line that runs down its time), never takes focus (F6 moves focus in, Esc and the x call `Closed`), stops its clock while the pointer or focus is in it, and hides a `WaitsForDialogs` toast while a dialog or the search bar is open. A toast's id is its AutomationId; its buttons carry their own (`toast-close`, `toast-progress`).
- Pointer: `Cursors.cs` gives the hand to what does something on a click. A plain element with a click handler (a card, a row; `SidebarView.Hover` does it for rows) calls `.Hand()` where it is built; buttons, menu buttons, checkboxes, switches, and pickers get it from `Cursors.Watch(root)` as the pointer first moves onto them, so no button asks for it. The window, Settings, every dialog (`Presenter.Prepare`), and flyouts with their own content (`Ui.Flyout`, the sidebar's) are watched; a new flyout with buttons in it calls `Cursors.Watch(content)`, since its content isn't under the window's root. WinUI's cursor setter is protected, so `Hand` sets it by reflection. Menu items, the menu bar, scroll bars, and text keep the arrow; text fields and the resize grips set their own.
- AutomationIds (`.Id("…")`) name everything the UI tests touch. `windows/tests/ui/run.ps1` drives the published app with the WinApp CLI (`winapp ui …`) in a light and a dark run against a seeded store in `%TEMP%` (`APP_STORE`, `APP_SEED=1`, `APP_SET=key=value,…`, `APP_PICK_FILE` instead of a file picker, `-OffPrimary` to keep its windows off the primary display), checks the store through `openboard.exe`, and saves a screenshot of every screen.
- CI (`.github/workflows/windows.yml`) builds the core for x64 and ARM64, runs the Rust and C# tests, publishes `OpenBoard-windows-x64` and `-arm64`, runs the UI tests, and uploads the screenshots and zips; `.github/workflows/release.yml` attaches the zips to a `v*` tag's release after the DMG job creates it.
- WSL: do not install the Linux `openboard` binary inside WSL when using the Windows app — it writes to a separate `~/.local/share/OpenBoard/` store, and SQLite WAL mode is not safe across `/mnt/c/...`. Invoke the Windows `bin\openboard.exe` directly via WSL interop (e.g. `claude mcp add openboard -- /mnt/c/path/to/OpenBoard/bin/openboard.exe mcp`).

