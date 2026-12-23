<p align="center">
  <img src="assets/icons/columns-light.png" alt="" width="96" height="96">
</p>

<h1 align="center">OpenBoard</h1>

<p align="center"><b>Plan. Organize. Execute.</b><br>
A small, native project manager for one person, on your own PC, with room for your AI agents.</p>

<p align="center">
  <a href="https://github.com/satyasootar/openboard/releases/latest/download/OpenBoard-windows-x64.zip">Download for Windows</a> ·
  <a href="https://github.com/satyasootar/openboard/releases">All releases</a> ·
  <a href="#build-from-source">Build from source</a>
</p>

<p align="center"><img src="assets/readme-board-windows.webp" alt="OpenBoard on Windows: a project's Kanban board with the task panel open beside it, on a lavender theme." width="900"></p>

No accounts, no cloud, no seats. Your data stays in one file on your computer, and you can export it
as JSON whenever you like.

## Features

- **Kanban or List.** Backlog as the first column, your own lanes after it, as wide as the window
allows. Drag a card and the lane makes room; Ctrl+] and Ctrl+[ move it a lane, Ctrl+Enter marks it done.
- **Work items** with ids like `WEB-12`, four types, five priorities, colored labels, due dates,
modules, Markdown notes, and a **How to test** checklist of their own.
- **Task panel** beside the board, as wide as you drag it, with Details and **History**: every
change to a work item, what it was and what it became, with the time. Ctrl+O opens the item in a
full editor.
- **Screenshots on work items.** Paste one from the clipboard, see it in the panel, and clean up
the screenshots of old items when they're no longer needed.
- **Links** between work items (blocks, relates) and to evidence: a URL or a file.
- **Projects as spaces.** The sidebar shows one project at a time, and a tab for every project
sits along its bottom with the project's icon and key (Alt+1 to Alt+9, Ctrl+Alt+→).
- **A theme per project**: up to three colors, a light or dark sidebar, intensity, and grain, with
a built-in icon, any emoji, or your own PNG as its icon (Ctrl+Shift+T, Ctrl+Alt+I).
- **Home** (Ctrl+0): where every project stands. Deadlines by date, what's in progress and who
holds it, what changed last and what was finished, a tile per project, and the item to start next.
Each project's Overview, Modules, and Labels show how much is done.
- **Ctrl+K** searches every project (titles, ids, notes, labels, modules; words in any order, any
language), finds settings, and runs commands.
- **Archive** work items: off the board and out of search, history kept, back in a click.
- **Your data**: one SQLite file, export everything or one project as JSON (Ctrl+Shift+E,
Ctrl+Alt+E), import merged or replacing (Ctrl+Shift+I), and a daily JSON backup. Settings shows what
the app uses and how much each project stores.
- **Settings**: light, dark, or system; accent color; card density and what cards show; ten app
icons in black and white.
- **Agents**: the `openboard` command and its MCP server let Claude, Codex, or any agent list,
add, edit, move, and archive work items, and claim one so two agents never take the same item;
cards show which agent holds it. The app shows each change within a second. See
[AGENTS.md](AGENTS.md).
- **Updates itself** from this repository's releases, after asking.
- **Keyboard first**: every action is in the menu bar, and Ctrl+/ lists the shortcuts.

Try it with test data: File › Import… and pick `samples/sample-data.json`.

## Windows

Download `OpenBoard-windows-x64.zip` (or `-arm64`) from
[Releases](https://github.com/satyasootar/openboard/releases), unzip it anywhere, and run
`OpenBoard.exe`. It needs Windows 10 version 2004 or later (Windows 11 for Mica).
The archive includes the .NET and Windows App SDK runtimes; no separate redistributable is needed.
`bin\openboard.exe` is the agent command.
OpenBoard looks for a new version when it starts, every hour while it stays open, and from Help ›
Check for Updates…; a new version shows as a small toast in the corner of the window (Install and
Restart, Later, or Don't show again until the next start). It downloads the new zip, checks it,
replaces its own folder, and starts again. Your data isn't touched. Settings › General turns the
automatic checks off.
Settings › General › “Add openboard to PATH” makes it available in every terminal. Data lives in
`%APPDATA%\OpenBoard\OpenBoard.sqlite`, in the same format on every platform.

To connect an MCP client on Windows, use the full path to `bin\openboard.exe` as the
command and `mcp` as its only argument. It uses the same local database as the app.

### WSL

From WSL, run the Windows `bin\openboard.exe` directly through WSL interop rather than installing
the Linux `openboard` binary:

```bash
claude mcp add openboard -- /mnt/c/path/to/OpenBoard/bin/openboard.exe mcp
```

Installing the Linux binary inside WSL quietly uses its own store under `~/.local/share/OpenBoard/`,
so edits never appear in the Windows app. Pointing the Linux binary at `/mnt/c/...` with `--store`
is also unsafe because SQLite WAL mode is not safe across the WSL filesystem bridge. Running the
Windows `.exe` from WSL avoids both issues and talks directly to the Windows app's store.

### Build from source

Install Rust, the .NET 8 SDK, and Visual Studio 2022 Build Tools with the Desktop development with
C++ workload and the Windows SDK. Run these commands from a Developer PowerShell at the repository
root. `dotnet` runs from `windows/`, where `global.json` pins the SDK (dotnet looks for it only in
the current folder and its parents).

```powershell
Push-Location core
cargo build --release --locked --lib --bin openboard
Pop-Location
Push-Location windows
dotnet publish src/OpenBoard.App -c Release -r win-x64 -p:Platform=x64 -o ../dist/OpenBoard-windows-x64
Pop-Location
& .\dist\OpenBoard-windows-x64\OpenBoard.exe
```

## Linux

The same Rust core with a GTK 4 window, in `linux/`. Ubuntu 24.04 or later (GTK 4.12 or later).

From a release: download `OpenBoard-linux-x86_64.tar.gz` from the
[latest release](https://github.com/satyasootar/openboard/releases/latest), unpack it, and run
`./install.sh` in the `OpenBoard` folder.

That installs `~/.local/bin/openboard`, a desktop entry, and the icon. A release download looks for
a new version when it starts, at most once a day, and from Settings; it downloads the new archive,
checks it, replaces its own binary, and starts again. The Inter font and the app icons
are inside the binary, so it looks the same on any desktop. `openboard` alone opens the
app; with arguments it is the agent command (`openboard projects`, `openboard mcp`). The data is
`~/.local/share/OpenBoard/OpenBoard.sqlite`, with a daily JSON backup in `Backups` beside it.

| The whole app | CPU when idle | Memory when idle | Video memory |
| --- | --- | --- | --- |
| 2.2 MB | 0.1% | 69 MB (31 MB of its own) | 0 |

Measured on Ubuntu with an RTX 5060 and the sample data, 20 seconds after launch with a board open.
It draws on the CPU by default: the GPU renderer cost 206 MB, 46 MB of video memory, and five times
the idle CPU for the same flat window. `GSK_RENDERER=gl openboard` switches it back.

Shortcuts: Ctrl K search and commands, Ctrl N new work item,
Ctrl Shift N new project, Ctrl 0 Home, Ctrl S sidebar, Ctrl ] and Ctrl [ move the selected item a
lane, Ctrl Return marks it done, Alt 1 to 9 switch projects, Ctrl , Settings.

Notes are Markdown, formatted as you type; the line with the caret shows its marks. A sideways
swipe on the sidebar goes to the next project. Right-click a project or a pin to move it. The app
icon is chosen in Settings.

Build from source:

```bash
sudo apt install build-essential libgtk-4-dev   # and Rust: https://rustup.rs
git clone https://github.com/satyasootar/openboard
cd openboard
linux/install.sh
```

## macOS

The Mac app (SwiftUI, in `mac/`) shares the core and the data format. This repository doesn't
publish a Mac download yet; build it from source.

Requirements: macOS 15 or later, the Xcode Command Line Tools (`xcode-select --install`), and
Rust 1.91 or later (`brew install rustup && rustup default stable`). Xcode itself isn't needed.

```bash
git clone https://github.com/satyasootar/openboard
cd openboard
mac/build.sh --open
```

This builds the Rust core, generates the Swift bindings, builds the app, installs it to
`~/Applications/OpenBoard.app`, and links the agent command to `~/.local/bin/openboard`.
`mac/build.sh --dmg` also writes `dist/OpenBoard-<version>.dmg`; `mac/build.sh --clean` removes all
build output. Data lives in `~/Library/Application Support/OpenBoard/OpenBoard.sqlite`.
OpenBoard › Check for Updates… installs a newer release when it carries a DMG.

## Agents

```bash
openboard help                                  # the guide, for people and agents
openboard add WEB "Fix the footer links" --label Bug
openboard claim WEB-12 --agent claude              # no other agent can take it now
claude mcp add openboard -- openboard mcp       # or any MCP client
```

Agents use the same names and rules as the app, and archive instead of delete. The full guide is
[AGENTS.md](AGENTS.md).

## How it's built

Three native apps share one Rust core (`core/`): models, rules, SQLite, export and import, and the
agent command.

| Platform | UI | Bridge to the core |
| --- | --- | --- |
| macOS | SwiftUI in `mac/` | UniFFI Swift bindings |
| Windows | WinUI 3 in `windows/` (C#) | JSON C ABI (`core/src/ffi.rs`) |
| Linux | GTK 4 in `linux/` (Rust) | direct crate dependency |

| Platform | Data file |
| --- | --- |
| macOS | `~/Library/Application Support/OpenBoard/OpenBoard.sqlite` |
| Windows | `%APPDATA%\OpenBoard\OpenBoard.sqlite` |
| Linux | `~/.local/share/OpenBoard/OpenBoard.sqlite` |

The second half of [AGENTS.md](AGENTS.md) is the map of
the code and its rules, for people and agents changing it.

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md).

## Trademarks

The Windows app shows who made or finished a work item with the provider's own logo where it has
one, and a letter tile for the others. Each logo belongs to its owner and is used only to name the
agent that did the work; OpenBoard is not affiliated with or endorsed by any of them.

- Cursor: the Cursor cube, from [cursor.com/brand](https://cursor.com/brand)
- Mistral AI: the Mistral AI mark, from [mistral.ai](https://mistral.ai/brand)

## License

[MIT](LICENSE)

The MIT license covers OpenBoard's own code and art, not the logos above.
