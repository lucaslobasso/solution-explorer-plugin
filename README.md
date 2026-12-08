# Solution Explorer Plus

![Visual Studio 2026](https://img.shields.io/badge/Visual%20Studio-2026-5C2D91.svg)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

<p align="center">
  <img src="docs/screenshots/views.png" alt="The explorer: a strip of six views on the left, then Finder-style columns with solution folders, projects and git markers" width="700">
</p>

A full-screen, keyboard-first replacement for Visual Studio's Solution Explorer. It opens as a pinned tab in the editor area, so either the explorer or your file has the whole screen. See `SPEC.md` (what and why) and `PLAN.md` (how). Results of the experiments and measurements are in `docs/decisions.md`.

**[Requirements](#requirements) · [Install](#install) · [What it does](#what-it-does) · [Keys](#keys-explorer-focused) · [Configuration](#configuration) · [How it looks](#how-it-looks) · [Known limits](#known-limits) · [Uninstall](#uninstall)**

## Requirements

- Windows with **Visual Studio 2026** (Community, Professional or Enterprise). The manifest also targets 2022 (17.10+), but that is untested.
- To build it: the **"Visual Studio extension development"** workload (18.5 or later), and git.
- `git` on your PATH for the git features (the extension calls your installed git; nothing is bundled).

There is no published release or Marketplace listing yet, so you build the VSIX yourself (about a minute).

## Install

```powershell
git clone https://github.com/lucaslobasso/solution-explorer-plugin
cd solution-explorer-plugin
$msbuild = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -prerelease -products * -find "MSBuild\Current\Bin\amd64\MSBuild.exe"
& $msbuild src\Explorer.Vsix\Explorer.Vsix.csproj /restore /p:Configuration=Release /p:DeployExtension=false
```

Close Visual Studio, then double-click `src\Explorer.Vsix\bin\Release\net472\Explorer.Vsix.vsix` and follow the installer. Open Visual Studio and press **Ctrl+Alt+L** (or use **View > Solution Explorer Plus**) to open the explorer. It stays pinned as the first tab.

To try it without touching your normal Visual Studio, use the experimental instance instead: `.\scripts\run-exp.ps1` (see [Build, test, try](#build-test-try)).

## Update

Pull, rebuild with the command above and double-click the new VSIX. The installer replaces the old version.

## Uninstall

In Visual Studio: **Extensions > Manage Extensions > Installed > Solution Explorer Plus > Uninstall**, then restart. Your saved state lives under `.vs` in each solution folder, and your config in `%APPDATA%\SolutionExplorerPlugin`; delete them if you want a clean slate.

## What it does

- **Views** defined in JSON: Finder-style drill-down columns, side-by-side columns bound to a project/folder with include/exclude globs, a Changes view, a Branch view, and a Pinned view. A strip of views sits on any side; `Alt+1..9` jumps to one.
- **Linked selection:** name rules (`{name}Controller`, `I{name}Service`, `Views/{name}/*`, ...) relate rows across columns, as highlight or filter.
- **Search** (`Ctrl+L`): fast fuzzy file search, with pills for file type and C# kind (interface, enum, class, record, struct), `Ctrl+1..9`.
- **File operations:** fast create from a typed path (right namespace, interface/class shape), multi-select, copy/cut/paste and delete with confirmation, smart rename (preselects only the custom part), linked rename (proposes related files, C# renames update types and references through Visual Studio's own engine). No drag and drop, anywhere.
- **Git** (information only): markers on every row, uncommitted and branch-versus-base Changes views grouped per repository, `Ctrl+D` diff, `Ctrl+Enter` reveal in the solution tree.
- **Visual Studio's own right-click menu** on any file, folder or project row (build, set startup project, properties, entries from other extensions).
- **Remembers** the view and position, and pinned items, per solution (under `.vs`).

## Keys (explorer focused)

| Key | Action |
|---|---|
| Arrows, Enter, Backspace, Home/End, PageUp/Down | move, open, go back |
| type any text | filter the current column (`Esc` clears) |
| `Ctrl+L` | search files; `Esc` leaves |
| `Ctrl+1..9` in search | toggle a pill |
| `Alt+1..9` | switch view |
| `Insert`, `Shift+Up/Down`, `Ctrl+A` | mark rows (multi-select); `Esc` clears marks |
| `Ctrl+N` / `Ctrl+Shift+N` | new file / new folder |
| `F2` | rename (smart; offers linked rename) |
| `Delete` | delete to the Recycle Bin (always asks) |
| `Ctrl+C` / `Ctrl+X` / `Ctrl+V` | copy / cut / paste (paste always asks, naming copy or move) |
| `Ctrl+D` / `Ctrl+Enter` | diff against HEAD (or the branch base) / reveal in the solution tree |
| `Ctrl+P` | pin or unpin |
| Right-click, `Menu`, `Shift+F10` | Visual Studio's context menu |
| `Ctrl+Alt+L` | open/leave the explorer; `Ctrl+Alt+Shift+L` reveal the current editor file (offered once, never bound without a click) |

Vim mode (`settings.vimKeys`): `h j k l`, `gg`, `G`, `o`, and `/` to start filtering.

## Configuration

JSON with comments and trailing commas. Layers, lowest to highest: built-in defaults, `%APPDATA%\SolutionExplorerPlugin\config.json`, `<solution dir>\.slnexplorer.json` (shareable), `<solution dir>\.slnexplorer.user.json` (personal, git-ignored). Views and name rules merge by `id`; `"disabled": true` removes one. Personal settings (`vimKeys`, `viewStrip`, `windowMode`, `linkedRename`) are read only from the user-wide and personal files. Files reload live; errors show in a bar and the last good config stays active. A full example is `samples/TestSolution/.slnexplorer.json`.

```jsonc
{
  "views": [
    { "id": "web", "title": "ERP web", "linked": { "group": "feature", "mode": "highlight" },
      "columns": [
        { "type": "list", "title": "Controllers", "bind": { "project": "Erp.Web", "path": "Controllers", "include": ["*Controller.cs"] } },
        { "type": "list", "title": "Views",       "bind": { "project": "Erp.Web", "path": "Views" } },
        { "type": "list", "title": "JS",          "bind": { "project": "Erp.Web", "path": "wwwroot", "include": ["**/*.js"] } } ] }
  ],
  "repos": { "src/Erp": { "baseBranch": "develop" } },   // base branch override per repository
  "settings": { "windowMode": "toggle", "vimKeys": false, "viewStrip": "left" }  // personal file only
}
```

## How it looks

The **Changes** view lists every changed file, grouped by repository, with a marker per file (`M` modified, `D` deleted, `?` untracked). Each entry is a normal row: open it, diff it (`Ctrl+D`) or reveal it.

<img src="docs/screenshots/changes.png" alt="The Changes view: repository solution on branch feature/x with four changed files, marked ?, M, D and ?" width="520">

<sub>Captured from the real extension in a separate Visual Studio "Dev" hive on the bundled sample solution, using `scripts/Run-SelfTest.ps1 -Script scripts\selftests\views.txt -InitGit` (the pictures are cropped).</sub>

## Layout

| Path | What |
|---|---|
| `src/Explorer.Core` | Host-free core: index, search, config, name rules, views, git, file operations |
| `src/Explorer.Vsix` | The Visual Studio extension (in-process VSSDK, WPF) |
| `tests/Explorer.Core.Tests` | 123 xUnit tests, including real git repositories |
| `tools/Explorer.Bench` | Benchmark: `<folder-or-.sln>` for index/search/kind scan, `<.sln> --session` for a full session |
| `samples/TestSolution` | Small solution for trying things |
| `scripts/` | `run-exp.ps1` (try it), `Run-SelfTest.ps1` + `selftests/` (automated checks inside a real Visual Studio) |

## Build, test, try

Needs Visual Studio 2026 (18.5+) with the "Visual Studio extension development" workload.

```powershell
dotnet test tests/Explorer.Core.Tests                         # core tests
.\scripts\run-exp.ps1                                         # build, deploy to the experimental instance, open it
.\scripts\Run-SelfTest.ps1 -Script scripts\selftests\basic.txt   # drive a separate "Dev" instance with a script, screenshots + state dumps
```

`Run-SelfTest.ps1` uses its own Visual Studio hive (`/rootsuffix Dev`) and a throwaway copy of the sample solution; it only ever closes the instance it started. The test hook (`SelfTest.cs`) exists in Debug builds only.

## Known limits

- Not yet tried on Visual Studio 2022, or on an old-style (non-SDK) project with the project-file sync.
- The Visual Studio crash/startup/memory comparison with the extension on and off has not been measured inside Visual Studio; see `docs/decisions.md` for what was measured.
- Preview pane and tree layout are deferred (by decision). Linked rename is not one undo step.

## Contributing

Issues and pull requests are welcome. Run `dotnet test tests/Explorer.Core.Tests` before opening one, and keep the core free of Visual Studio references (a test enforces it).

## License

[MIT](LICENSE) © Lucas Lobasso
