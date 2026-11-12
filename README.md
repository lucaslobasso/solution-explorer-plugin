# Solution Explorer Plus

A full-screen, keyboard-first replacement for Visual Studio's Solution Explorer. It opens as a pinned tab in the editor area, so either the explorer or your file has the whole screen. See `SPEC.md` (what and why) and `PLAN.md` (how). Results of the experiments and measurements are in `docs/decisions.md`.

Built for Visual Studio 2026 (manifest also targets 2022, untested there). Core logic has no Visual Studio dependency, to allow a later VS Code port.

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
