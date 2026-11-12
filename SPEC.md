# Solution Explorer replacement for Visual Studio — product spec

Status: draft for review, input for the planning agent.
Working name: `solution-explorer-plugin` (placeholder, rename freely).

## 1. Why

The owner now works mostly on a 13–15" laptop screen and, with Claude writing much of the code, opens individual files less and reviews/navigates more. The built-in Solution Explorer is a narrow permanent sidebar that wastes width, and the built-in Git Changes window only shows diffs (no way to open the file itself or go to its folder). Ctrl+T is slow and ranks badly.

Goal: a full-screen, keyboard-first explorer that lives as a tab, so either the explorer or the file has the whole screen.

## 2. Context and constraints

- **Host:** full Visual Studio, 2026 first. Compatibility with 2022 is welcome but not required.
- **Later:** a VS Code port may follow, so core logic must not depend on Visual Studio.
- **Role:** replaces the built-in Solution Explorer in daily use (the built-in one stays installed; ours must cover what the owner does with it).
- **Reference solution:** about 5 solution folders with 3–4 projects each plus a docs project. Many .NET APIs in several versions, services, DALs, and one MVC ERP web project. Several git repos inside the one solution.
- **Stack priority:** .NET and MVC first. React, Next, Node, Python, Angular should work but are not the priority.
- **Audience:** the owner first; publishable to the Marketplace later.
- **Performance, memory, and install size are first-class requirements** (section 9).

## 3. Window behavior

- Opens as a normal document tab occupying the whole editor area. A setting switches to a hotkey show/hide mode instead.
- The explorer tab is always open and pinned first; "close all tabs" must not close it.
- One hotkey jumps to the explorer from anywhere; the same hotkey returns to the previous file.
- Scroll position, selection, and expansion are remembered so returning feels instant.
- "Reveal current file": a manual hotkey from the editor that switches to the explorer with the current file selected. No automatic tracking.
- Opening a file opens it in the normal Visual Studio editor, full width.

## 4. Views

Views are the core concept. A view defines scope, layout, order, and visibility of solution folders, projects, folders, and files.

- A view strip lists the views; its position is a setting (top, bottom, left, right). `Alt+1..9` jumps to a view.
- Views are defined in JSON (no visual editor in v1). The file can live in the repo or in the user folder, so views can be shared and can be written by Claude.
- A view is a list of columns. Two kinds of column:
  - **Drill-down:** shows the children of the selection in the previous column (Finder style). Example view: solution folders → projects → folders → files.
  - **Side-by-side:** an independent list bound to a folder, pattern, project, or repo. Example view for the web project: controllers | views | js/css.
- Other example views: docs project only; API v1 | v2 | v3 side by side.
- A classic tree layout and a toggleable read-only preview pane are wanted, but deferred to a later phase (section 11).
- Noise (bin, obj, and similar) hidden by default; visibility is configurable per view.
- Pinned/favorite items.

### Linked selection

- Selecting an item in one column highlights or filters its related items in the other columns.
- Relations come from name rules in the JSON, for example `{name}Controller` ↔ `{name}Service` ↔ `I{name}Service` ↔ `{name}Repository` ↔ `Views/{name}/*` ↔ `{name}.js`.
- Covers: layers (API | Service | DAL), MVC (controller ↔ views folder ↔ js/css), and API versions (same controller across v1/v2/v3).
- v1 uses name rules only. Linking by real code references is a possible later upgrade.

## 5. File operations

- Fast create file and create folder:
  - A typed path such as `Customers/Dto/CustomerDto.cs` creates missing folders.
  - New `.cs` files start with the right namespace and type; the suffix or prefix decides the shape (`I….cs` is an interface, `…Service.cs` a class, and so on).
  - Later: "create a set" for a feature (controller, service, interface, DAL) driven by the name rules.
- Multi-select move, copy, delete.
- **No drag and drop at all.** Moves use cut/paste or a "move to…" command with a folder picker.
- **Always confirm delete.** Deletes go to the recycle bin.
- **Always confirm paste,** stating whether it is a copy or a move, with the files and the destination.
- Smart rename: only the custom part of the name is preselected (`Customer` in `ICustomerService.cs`), using the same name rules.
- Linked rename, as a separate option: after a rename, propose the related files with their resulting names; the user ticks which to apply and can edit any proposed name, then confirms before anything is applied. There is no single undo across files (git is the safety net); the dialog says so. Type names inside files are updated through Visual Studio's own rename refactoring.
- Everything else (set startup project, build/run/debug a project, references, NuGet, properties, publish, entries added by other extensions) is covered by showing Visual Studio's own context menu on our items.

## 6. Search

- Files only. Symbols (classes, methods) stay with Ctrl+T; improving that is a possible separate plugin.
- `Ctrl+L` focuses the search box (only while the explorer has focus; in the editor that key keeps its normal meaning).
- Type-to-filter inside any column.
- Global fuzzy file finder: instant, ranking favors recent and pinned files, can be scoped to the current view.
- Pill filters: by extension (`.cs`, `.cshtml`, `.js`), by kind (interface, enum, class, …), and by repo.
- Results are normal file entries: open, reveal, diff, rename all work.

## 7. Git

- Information only: no stage, discard, or commit. Those stay in the built-in window.
- Status markers on files in every view.
- Changed-files view where each entry is a normal file: open the file, open the diff, reveal in its folder.
- Two comparison modes: uncommitted changes, and the whole branch against a base branch.
- Base branch: guessed (nearest of main/master/develop), overridable per repo.
- Several repos: detected automatically, status and current branch shown per repo, changed files grouped by repo, base branch per repo.

## 8. Keyboard

- Keyboard navigation is a primary investment; every action reachable without the mouse.
- Arrow keys and Enter by default; vim-style keys (`h/j/k/l`) behind a setting. In vim mode, `/` starts type-to-filter (letters are commands there).
- Toggle Explorer takes over `Ctrl+Alt+L`, the built-in Solution Explorer shortcut.
- Mouse still works for selection and opening (but no dragging).

## 9. Performance, memory, and size

These are requirements, not nice-to-haves. Proposed targets, to be confirmed or adjusted by the planning agent with measurements on the reference solution:

- **No effect on Visual Studio startup or solution load:** load in the background, never block the UI thread.
- **Memory:** aim for under about 50 MB added on the reference solution. One compact in-memory file list; no duplicate copies of the solution model; do not load a second compiler workspace.
- **Lists are virtualized:** only visible rows are created.
- **Search:** results in well under 50 ms per keystroke, never touching the disk while typing.
- **File index:** kept up to date from change notifications, not rescans. Kind detection (interface, enum, class) uses a light scan of declarations, not full compilation; cached on disk between sessions (for example in `.vs`).
- **Git:** status queries debounced and run in the background, per repo; prefer calling the user's installed git over bundling a git library, to keep the install small.
- **Install size:** aim for a VSIX of a few MB at most; avoid heavy dependencies.
- **Preview pane:** loads only when open, and only for the selected file.

## 10. Architecture direction

- **Core library with no Visual Studio dependency:** views and JSON config, name rules, file index, git, search and ranking. This is what a VS Code port would reuse (possibly via a small local process).
- **Visual Studio shell:** recommendation is the classic in-process SDK (VSSDK, WPF) because the spec needs Visual Studio's own context menu on our items, a pinned document-area window, heavy keyboard handling, and fully custom column UI. The newer out-of-process model is safer for IDE stability but its UI is more limited. The planning agent should verify this against what VS 2026 actually supports and may challenge it.

## 11. Out of scope for v1

- Drag and drop (never).
- Git write actions.
- Symbol search.
- Visual editor for views.
- Linking by code references.
- VS Code port.
- "Create a set" for a feature.
- Preview pane and tree layout (later phase).
- File nesting (`.Designer.cs` under its parent) and the Dependencies node: not reproduced; Dependencies stays reachable through the project's context menu.

## 12. Open points for the planning agent

- Confirm the SDK choice for VS 2026 and what it costs for 2022 compatibility.
- How to show Visual Studio's own context menu for an item from a custom window.
- How to pin a tool window as the first document tab and keep it from closing.
- Source of truth for the file list: project system vs disk, and how to handle files on disk that are not in a project.
- JSON schema for views and name rules, and where the file lives (repo vs user, and precedence).
- Phasing: a first usable milestone (tab + one drill-down view + open file + search) before linked selection, git, and rename.
