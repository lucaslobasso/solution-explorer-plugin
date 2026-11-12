# Implementation plan: full-screen, keyboard-first explorer for Visual Studio

Source of truth: `SPEC.md` in this folder. Produced by the planning agent on 2026-11-11. Nothing in this plan has been run in Visual Studio.

Labels used below:
- **[doc]** — taken from a Microsoft source, link given.
- **[inference]** — reasoning from SDK knowledge, not confirmed in a current doc and not run.
- **[unverified]** — needs a spike before we rely on it.

## Owner decisions (2026-11-11)

These override anything below that says otherwise.

1. Vim mode: `/` starts type-to-filter.
2. File nesting is not needed. No nesting rule in M5.
3. Linked rename: no single undo is accepted; the dialog must ask for confirmation before applying.
4. Preview pane and tree layout are both deferred to a later phase (out of M2 and M6).
5. Toggle Explorer takes over `Ctrl+Alt+L`.
6. Visual Studio is to be installed on this machine by the assistant.

## 0. Findings about this machine

- **Visual Studio 2026 is not runnable here.** The registry points to `C:\Program Files\Microsoft Visual Studio\18\Community\common7\ide\devenv.exe`, but `C:\Program Files\Microsoft Visual Studio\18\` is empty and the VS Installer folder (with `vswhere.exe`) is missing. If this is the development machine, VS 2026 version 18.5 or later with the "Visual Studio extension development" workload must be installed first.
- **No .NET SDK is installed.** `C:\Program Files\dotnet\sdk` holds only `NuGetFallbackFolder`; only the 6.0, 8.0 and 10.0 runtimes are present. The VS workload brings an SDK.
- **Installed git is 2.35.1.windows.2.** Every git command in this plan works on it.
- **Nothing in this plan was executed in Visual Studio.** All Visual Studio behaviour comes from docs or is marked as inference.

## 1. SDK decision

**Decision: confirm the spec. Build a classic in-process VSSDK extension (`AsyncPackage`, `ToolWindowPane`, real WPF) plus a core library with no Visual Studio reference. Do not use the out-of-process model, and do not start as a hybrid.**

### Evidence

- **Both models are current.** Microsoft's comparison page (dated 2026-10-20) says "Don't think of these as 'new vs. old' models. They're both valid approaches for different scenarios today," and calls VSSDK "the most complete and the most powerful." [doc: extensibility models](https://learn.microsoft.com/en-us/visualstudio/extensibility/visualstudio-extensibility/how-it-works/models/extensibility-models?view=visualstudio)
- **Out-of-process UI cannot carry this product.** Remote UI "doesn't allow referencing your own custom controls," "doesn't support code behind or event handlers," and "most Remote UI operations, including binding to the data context and command execution, are asynchronous." [doc: Remote UI](https://learn.microsoft.com/en-us/visualstudio/extensibility/visualstudio-extensibility/how-it-works/remote-ui?view=visualstudio) A virtualized multi-column list with per-key navigation, inline rename and focus control needs custom controls and synchronous key handling.
- **The new model's tool window uses Remote UI even in-process.** "VisualStudio.Extensibility APIs that rely on Remote UI, like ToolWindow, use Remote UI for in-process extensions as well" (same page). The window therefore has to be a VSSDK `ToolWindowPane` in any case.
- **Visual Studio's own context menu needs in-process COM services** (`IVsUIShell`, `IVsUIHierarchy`, `IVsTrackSelectionEx`). These have no out-of-process equivalent. [inference from the scenario table on the comparison page]
- **The two SDKs can be combined in one extension.** Set `<VssdkCompatibleExtension>true</VssdkCompatibleExtension>`, `RequiresInProcessHosting = true` on the `Extension` class, and `ExtensionType="VSSDK+VisualStudio.Extensibility"` in the manifest. An existing `AsyncPackage` can also fetch `VisualStudioExtensibility` with `GetServiceAsync`. This needs VS 2022 17.9 or later. [doc: in-proc extensions](https://learn.microsoft.com/visualstudio/extensibility/visualstudio.extensibility/get-started/in-proc-extensions)
- **Hybrid buys us almost nothing today.** The only attractive piece is the Project Query API with change tracking, and tracking is still experimental (behind `VSEXTPREVIEW_PROJECTQUERY_TRACKING`). [doc: experimental APIs](https://github.com/microsoft/VSExtensibility/blob/main/docs/experimental_apis.md) We do not need it, because the file list comes from disk (section 2.3). Hybrid can be added later with a manifest and package change.
- **SDK-style project files are now officially supported for VSSDK extensions** from VS 18.5: `Microsoft.NET.Sdk`, `net472`, `Microsoft.VisualStudio.SDK` 17.14.x with `ExcludeAssets="runtime"`, `Microsoft.VSSDK.BuildTools` 18.5.x, `VSSDKBuildToolsAutoSetup`. [doc: SDK-style support](https://devblogs.microsoft.com/visualstudio/sdk-style-support-for-extension-projects/) In-process extensions are limited to .NET Framework (comparison page).

### Alternatives rejected

- **Index in a separate process to protect devenv memory.** A second .NET process costs more total RAM than the index itself (a few MB). Rejected. The core stays host-free, so a VS Code sidecar remains possible.
- **Community Toolkit.** It is only a helper library over VSSDK (comparison page). Skip it to keep the VSIX small.

### Cost of VS 2022 compatibility

- **Near zero in code.** "Visual Studio 2026 supports API version 17.x, and we determine API compatibility using only the lower bound of the installation target version range," and new extensions "automatically target both Visual Studio 2022 and Visual Studio 2026." [doc: extension compatibility](https://devblogs.microsoft.com/visualstudio/modernizing-visual-studio-extension-compatibility-effortless-migration-for-extension-developers-and-users/)
- **What to do:** use `InstallationTarget Version="[17.10,)"` for both `amd64` and `arm64`, reference `Microsoft.VisualStudio.SDK` 17.x, and avoid 18-only APIs.
- **Real cost:** a manual test pass on 2022 per release, and theme checks on both.
- **[unverified]** The SDK-style post does not say whether a VSIX built this way installs on 2022. It should, since the change is build-time only. Check in M0. Fallback: a classic-format csproj.

## 2. Answers to spec section 12

### 2.1 Visual Studio's own context menu on our items

**Step 1 — resolve each selected item to `(IVsHierarchy, itemid)`.**
- Files: `IVsUIShellOpenDocument.IsDocumentInAProject`, or `IVsProject.IsDocumentInProject` on the owning project.
- Folders: `IVsHierarchy.ParseCanonicalName` [unverified for the modern .NET project system].
- Projects: the project hierarchy with `VSITEMID_ROOT`.
- Solution folders and the solution node: from `IVsSolution`.

**Step 2 — publish the selection** from our pane with `IVsTrackSelectionEx.OnSelectChangeEx(hier, itemid, multiSelect, selectionContainer)`. The service comes from `ToolWindowPane.GetService(typeof(SVsTrackSelectionEx))`. For multi-select, implement `IVsMultiItemSelect` and pass `VSITEMID_SELECTION`. [doc: OnSelectChangeEx](https://learn.microsoft.com/en-us/previous-versions/visualstudio/visual-studio-2010/bb142904(v=vs.100)) Do this lazily (on menu request and on focus idle), so the Project and Build menus and the Properties window also target our selection.

**Step 3 — show the menu.**
- **Option A (preferred):** ask the hierarchy to show its own menu, exactly as Solution Explorer does: `IVsUIHierarchy.ExecCommand(itemid, VSConstants.GUID_VsUIHierarchyWindowCmds, UIHWCMDID_RightClick, 0, pvaIn = POINTS in VT_UI4, null)`. The docs say this command "is what tells the interface IVsUIHierarchy ... to display the context menu," and that a null command target should be passed to `ShowContextMenu`. [doc: VsUIHierarchyWindowCmdIds](https://learn.microsoft.com/fr-fr/previous-versions/visualstudio/visual-studio-2010/bb163264(v=vs.100))
- **Option B:** `IVsUIShell.ShowContextMenu(0, guidSHLMainMenu, menuId, POINTS[], null)` with `VsMenus.IDM_VS_CTXT_ITEMNODE`, `FOLDERNODE`, `PROJNODE`, `SOLNFOLDER`, `SOLNNODE`, or the `XPROJ_MULTIITEM` variants for mixed selections. [doc: ShowContextMenu](https://learn.microsoft.com/en-us/dotnet/api/microsoft.visualstudio.shell.interop.ivsuishell.showcontextmenu)

**Step 4 — handle the window-owned commands ourselves.** Delete, Rename, Cut, Copy, Paste and Open are implemented by Solution Explorer's window, not by the project. Handle `VSStd97CmdID.Delete/Rename/Cut/Copy/Paste` in our pane's `OleMenuCommandService`. This matches the spec, because those must go through our confirmations.

**Risk [unverified]:** no end-to-end sample of this for a custom window was found. It is not certain the modern .NET project system reads the shell selection (rather than its own tree selection) for every command.

**Fallback C:** select the node in the real Solution Explorer (`VsShellUtilities.GetUIHierarchyWindow` then `IVsUIHierarchyWindow.ExpandItem(..., EXPF_SelectItem)`) and show the menu from there. It is heavier but uses the real code path.

**Files not in any project:** a small menu of our own (open, copy path, open containing folder, rename, delete, include in project where possible).

### 2.2 Pinned first document tab that does not close

- **Document-area placement:** `[ProvideToolWindow(typeof(ExplorerToolWindow), Style = VsDockStyle.MDI, MultiInstances = false)]`. Also test the `DocumentLikeTool = true` variant. [unverified which behaves better]
- **Pin:** `IVsWindowFrame.SetProperty((int)__VSFPROPID5.VSFPROPID_IsPinned, true)`. The enum member is documented as "whether a window is pinned." [doc: __VSFPROPID5](https://learn.microsoft.com/de-de/previous-versions/visualstudio/visual-studio-2013/hh280637(v=vs.120)) **[unverified]** that this is the tab pin and not auto-hide. Fallback: run `Window.PinTab` while our frame is active.
- **First position:** pinned tabs sort to the left. If the owner pins other tabs, order among them is not ours to control. [inference]
- **Not closing:** vetoing is unreliable. A Microsoft Q&A thread reports that the pane "is still closed when canceling the close" from `OnClose` ([Q&A](https://learn.microsoft.com/answers/questions/984746/how-to-cancel-ivswindowframe-close-via-vspackage.html)). Tool windows "always hide" rather than being destroyed ([Dr. eX blog](https://learn.microsoft.com/en-us/archive/blogs/dr._ex/tool-window-is-closing-or-is-it-really)).
  - **Plan:** implement `IVsWindowFrameNotify3`. When the frame is hidden or closed, and the cause is not our own hide command, solution close or shutdown, re-show it with `ShowNoActivate()` on idle and re-pin it.
  - **Why this is good enough:** the pane object survives, so scroll position and selection are intact.
  - **[unverified]** Whether "Close All Tabs" touches a tool window in the document area at all. If it does not, the re-show code simply never runs.
- **Hotkey show/hide mode:** the same window. Leaving it calls `IVsWindowFrame.Hide()`.
- **Toggle and return:** track the last active document frame with `IVsUIShell7.AdviseWindowFrameEvents` (`IVsWindowFrameEvents.OnActiveFrameChanged`). The toggle command shows either the explorer or that frame.
- **Reveal current file:** read `VSFPROPID_pszMkDocument` from the current document frame (`IVsMonitorSelection`, `SEID_DocumentFrame`).

### 2.3 Source of truth for the file list

**Decision: disk is the source of truth for files and folders. Visual Studio supplies only the skeleton (solution folders, projects, project directories). Project membership is an attribute of a file, not the source of the list.**

| Concern | How it is handled |
|---|---|
| Why disk | No UI-thread hierarchy walks, so no effect on solution load. Works for unloaded projects. Identical in a VS Code port. Git and review workflows care about disk. |
| Skeleton | `IVsSolution.GetProjectEnum` plus `VSHPROPID_Parent` for solution-folder nesting. Read once after `SolutionExistsAndFullyLoaded`; updated from `IVsSolutionEvents`. The core also has a `.sln`/`.slnx` reader for tests and the benchmark tool. |
| Membership, SDK-style projects | Assumed "in project" unless under excluded folders. |
| Membership, legacy projects (the MVC ERP project is probably one) | The core parses the `.csproj` item list (`Compile`, `Content`, `None`, `Link`) as a light XML read. |
| Authoritative check | `IVsProject.IsDocumentInProject`, called only at action time (context menu, rename, delete). |
| Files on disk, not in a project | Shown dimmed, hideable per view, with our own menu including "Include in project". |
| Files in a project, outside its folder (linked) | Shown under a "Linked" group for that project. |
| Loose folders (docs, scripts) | A view column can bind to any path. |

**Not reproduced from Solution Explorer:** the Dependencies and References nodes, and file nesting such as `.Designer.cs` under its parent. The first is reachable through the project's context menu. The second could be added later as a name rule.

### 2.4 JSON schema and example

The format is JSON with comments and trailing commas allowed. A JSON Schema file ships in the repo so editors and Claude get validation.

```jsonc
{
  "$schema": "./schemas/explorer.schema.json",
  "version": 1,

  // Shared, hidden everywhere unless a view overrides it.
  "noise": ["bin", "obj", "node_modules", ".git", ".vs", "packages", "TestResults"],

  "nameRules": {
    // {name} captures the custom part. A pattern with "/" matches the path tail,
    // otherwise the file name. The role with the longest literal text wins,
    // so ICustomerService.cs is "serviceInterface", not "service".
    "roles": [
      { "id": "controller",       "pattern": "{name}Controller.cs" },
      { "id": "service",          "pattern": "{name}Service.cs" },
      { "id": "serviceInterface", "pattern": "I{name}Service.cs",  "newFile": "interface" },
      { "id": "repository",       "pattern": "{name}Repository.cs" },
      { "id": "viewsFolder",      "pattern": "Views/{name}/*" },
      { "id": "script",           "pattern": "{name}.js",  "scope": "**/wwwroot/js/**" },
      { "id": "style",            "pattern": "{name}.css", "scope": "**/wwwroot/css/**" }
    ],
    // Items whose {name} is equal are related, across any roles in the group.
    "links": [
      { "id": "feature", "roles": ["controller", "service", "serviceInterface",
                                   "repository", "viewsFolder", "script", "style"] }
    ]
  },

  "repos": { "src/Erp": { "baseBranch": "develop" } },

  "views": [
    {
      "id": "solution", "title": "Solution", "layout": "columns",
      "columns": [
        { "type": "drill", "source": "solutionFolders" },
        { "type": "drill", "source": "projects" },
        { "type": "drill", "source": "children", "repeat": true }  // folders, then files, as deep as needed
      ]
    },
    {
      "id": "web", "title": "ERP web", "layout": "columns",
      "linked": { "group": "feature", "mode": "filter" },          // or "highlight"
      "columns": [
        { "type": "list", "title": "Controllers",
          "bind": { "project": "Erp.Web", "path": "Controllers", "include": ["*Controller.cs"] } },
        { "type": "list", "title": "Views",
          "bind": { "project": "Erp.Web", "path": "Views" }, "show": "folders+files" },
        { "type": "list", "title": "JS / CSS",
          "bind": { "project": "Erp.Web", "path": "wwwroot", "include": ["**/*.js", "**/*.css"] } }
      ]
    },
    {
      "id": "api-versions", "title": "API v1 | v2 | v3",
      "linked": { "group": "feature", "mode": "highlight" },
      "columns": [
        { "type": "list", "title": "v1", "bind": { "project": "Company.Api.V1", "include": ["**/*Controller.cs"] } },
        { "type": "list", "title": "v2", "bind": { "project": "Company.Api.V2", "include": ["**/*Controller.cs"] } },
        { "type": "list", "title": "v3", "bind": { "project": "Company.Api.V3", "include": ["**/*Controller.cs"] } }
      ]
    },
    { "id": "docs", "title": "Docs", "layout": "tree", "bind": { "project": "Docs" }, "noise": [] }
  ]
}
```

- **`bind` keys:** `project`, `solutionFolder`, `repo`, `path` (relative to the project, or to the solution if no project is given), `include`, `exclude`.
- **The same rules drive four features:** linked selection, smart-rename preselection, linked-rename proposals, and the shape of new files (`newFile`: `class`, `interface`, `enum`, `record`).

### 2.5 Where the config lives, and precedence

Lowest to highest:

1. Built-in defaults (the "Solution" drill-down view and common .NET roles), embedded in the core.
2. User-wide: `%APPDATA%\SolutionExplorerPlugin\config.json`.
3. Shared, next to the solution: `<solution dir>\.slnexplorer.json`. It sits next to the `.sln` rather than a repo root because one solution spans several repos.
4. Personal for this solution: `<solution dir>\.slnexplorer.user.json` (git-ignored).

Merge rules:
- Views and roles merge by `id`; a later file replaces the whole entry, and `"disabled": true` removes it.
- Personal settings (vim keys, view strip position, window mode, key overrides) are read only from files 2 and 4, so a shared file cannot change someone's keyboard.
- Files are watched and reloaded live. Errors appear in a bar inside the explorer with line and column; the last good config stays active.

### 2.6 Phasing

See section 5.

## 3. Solution structure

| Project | Target | References | Responsibility |
|---|---|---|---|
| `src/Explorer.Core` | `netstandard2.0` (add `net8.0` when the sidecar is built) | No Visual Studio, no WPF | Config and schema, name rules, file index, kind scanner, cache, search and ranking, git, view models for columns/selection/navigation, key map, planners for rename/create/paste/delete |
| `src/Explorer.Vsix` | `net472`, SDK-style, `UseWpf` | Core; `Microsoft.VisualStudio.SDK` 17.x (`ExcludeAssets="runtime"`); `Microsoft.VSSDK.BuildTools` 18.5+; Roslyn workspace packages compile-only | Package, tool window, WPF views, `.vsct`, adapters to Visual Studio services |
| `tests/Explorer.Core.Tests` | `net8.0` and `net472` (xUnit) | Core | Unit tests |
| `tools/Explorer.Bench` | `net8.0` console | Core | Index a real folder; print build time, memory, search timings, git timings. Seed of a VS Code sidecar. |

Rules:
- **The core defines interfaces that the shell implements:** `IHostWorkspace` (skeleton and membership), `IFileOpener`, `IRecycleBin`, `ITypeRenamer`, `IUserPrompt`, `IClock`, `IProcessRunner`.
- **A test fails the build if the core references any `Microsoft.VisualStudio.*` or WPF assembly.**
- **View models live in the core, WPF-free.** Keyboard navigation is therefore unit-testable and reusable.
- **The VSIX ships two assemblies of ours.** Proposed target: under 1 MB, enforced by a build check.

**JSON parser [unverified, decide in M0]:**
- Preferred: `System.Text.Json`, referenced at a version Visual Studio already ships, and not included in the VSIX.
- Fallback 1: `Newtonsoft.Json`, which Visual Studio has long shipped.
- Fallback 2: bundle `System.Text.Json` (about 1 MB with dependencies).

## 4. Key designs

### 4.1 File index

- **Structure:** a directory table (id, parent id, name) and a flat array of file structs (directory id, name, size, mtime, flags, kind byte, git status byte, role id). Full paths are built on demand. No per-file objects and no lowercase copies.
- **Expected size:** about 100 bytes per file, so 3–5 MB for 30,000 files. [estimate, to be measured with the bench tool]
- **Build:** a background enumeration of project directories and bound paths, starting after solution load. Noise directories are not entered at all. A view that shows noise enumerates that folder on demand.
- **Staying current:**
  - One `FileSystemWatcher` per top-level root, with subdirectories and a 64 KB buffer.
  - Events are batched for 150 ms and applied on a background thread.
  - The UI gets a single "changed ranges" notification.
  - On buffer overflow, only that root is re-enumerated in the background.
  - `IVsSolutionEvents` and `IVsTrackProjectDocumentsEvents2` update the skeleton and membership.
- **Threading:** a single writer swaps immutable snapshots; readers never lock.

### 4.2 Kind detection and cache

- **Scanner:** a small hand-written C# scanner in the core. It skips comments, strings, attributes and preprocessor lines, and returns the first top-level `interface`, `enum`, `class`, `struct`, `record` or `delegate`. It reads at most the first 32 KB of a file.
- **Why not Roslyn:** the core must stay host-free, and syntax trees allocate far more.
- **Scheduling:** two low-priority background workers, after the index is ready. The kind pill shows a "scanning" state until done.
- **Cache:** one binary file, `.vs\<solution>\slnexplorer\index.bin`, keyed by relative path, size and mtime, with a format version. It is loaded on open (which gives an instant first paint), validated against the fresh enumeration, and saved on a debounce and on solution close. A corrupt or old-version file is discarded.

### 4.3 Fuzzy search and ranking

- **Matching:** case-insensitive subsequence match over file names first, then the relative path.
- **Scoring:** bonuses for consecutive characters, word starts (camel-case humps and separators), prefix and exact name; a penalty for path depth.
- **Ranking boosts:** recently opened files (our own list, fed by `IVsRunningDocTableEvents`, stored in `.vs`), pinned items, and the current view when scoped.
- **Execution:** entirely in memory on a background thread. It is cancelled on the next keystroke and keeps a top-200 heap. A query that extends the previous one searches only the previous matches.
- **Pills** are bit tests on the file struct (extension id, kind, repo id).
- **Target:** under 15 ms at the 95th percentile on 100,000 entries, asserted by a benchmark test.
- **Type-to-filter** in a column uses the same matcher over that column's items.

### 4.4 Git

- **Finding git:** `PATH` first, then the git bundled with Visual Studio. [inference: the path under `Common7\IDE\CommonExtensions\Microsoft\TeamFoundation\Team Explorer\Git` is known from 2022]
- **Finding repos:** `.git` entries seen during enumeration, plus a walk up from each project directory. No process is started for this.
- **Status:** `git --no-optional-locks status --porcelain=v2 --branch -z`, parsed into the status byte. An untracked directory marks its children.
- **Refresh triggers:** working-tree events from the index, and a watcher on `.git\HEAD`, `.git\index` and `.git\refs`. Debounce is 750 ms per repo, with one run at a time and at most one queued. Nothing runs while the explorer has never been shown.
- **Base branch:**
  - Candidates: `origin/HEAD`, then `origin/main`, `origin/master`, `origin/develop`, then the local names.
  - "Nearest" is defined as the candidate with the fewest commits in `git rev-list --count <merge-base>..HEAD`.
  - Recomputed only when HEAD changes. Overridable in `repos`.
- **Branch against base:** `git merge-base HEAD <base>`, then `git diff --name-status -z -M <merge-base>`, plus untracked files from status.
- **Opening a diff:** `git show <rev>:<path>` to a temp file, then `IVsDifferenceService.OpenComparisonWindow2` with the working file on the right.

### 4.5 Virtualized column UI

- **Each column** is a `ListBox` with a recycling `VirtualizingStackPanel`, fixed row height, and no grouping containers (group headers are ordinary rows).
- **Item source:** a virtual `IList` over index snapshots. A row view model exists only while its row is on screen.
- **Row template:** icon, name, a secondary dimmed path, a git glyph.
- **Icons:** `CrispImage` with `IVsImageService2.GetImageMonikerForFile`. Visual Studio's own icons, nothing bundled.
- **Colours:** `EnvironmentColors` and `TreeViewColors` resource keys, so both themes and the 2026 look follow automatically.
- **Tree layout:** a flattened, indented list in the same control, not a WPF `TreeView`.
- **Drill-down:** columns scroll horizontally to keep the active one visible.
- **Preview pane:** created only when toggled on. A read-only `IWpfTextView` from `ITextEditorFactoryService`, loaded for the selected file after a 150 ms pause, capped at 200 KB. [unverified how much C# colouring a buffer outside the workspace gets; fallback is plain text]

### 4.6 Keyboard and command routing

Two layers:

**Layer 1 — Visual Studio commands** in the `.vsct` file, so they are rebindable in Tools > Options > Keyboard.
- Global: Toggle Explorer, Reveal Current File.
- Explorer-only: Focus Search (`Ctrl+L`) and view 1–9 (`Alt+1..9`). These are bound with a `KeyBinding` whose `editor` attribute is our own scope GUID, registered with `[ProvideKeyBindingTable]`. The window frame carries the matching command-UI GUID.
- The docs describe the scope as "the scope in which the key binding will be available," tied to a window's CmdUIGUID. [doc: ProvideKeyBindingTableAttribute](https://learn.microsoft.com/en-us/previous-versions/visualstudio/visual-studio-2013/bb162540(v=vs.120))
- **[unverified]** These are old docs; test in M0.
- **Fallback:** handle `Ctrl+L` in WPF `PreviewKeyDown`. That works as long as the key is not bound globally; its default binding is editor-scoped. [inference]

**Layer 2 — in-window keys.** One `PreviewKeyDown` handler on the root turns keys into gestures. `KeyMap` in the core maps (gesture, context) to an `ExplorerCommand`. Contexts: list, search box, rename box, dialog.
- **Vim keys** are a second key map, switched on by a setting.
- **Standard commands** (Delete, F2, Cut, Copy, Paste) arrive as `VSStd97CmdID` commands through the pane's `OleMenuCommandService`. The Edit menu therefore works too.
- **Opening a file:** `VsShellUtilities.OpenDocument`. A "peek open" key uses `NewDocumentStateScope` with `NDS_Provisional`.

**Conflict in the spec:** with vim keys on, letters are commands, so type-to-filter cannot start on a bare letter. Proposal: in vim mode, `/` starts the column filter.

**Suggested default for Toggle Explorer:** take over `Ctrl+Alt+L` (the built-in Solution Explorer key), applied only with the owner's consent on first run.

### 4.7 Rename

- **Smart rename:** an inline text box. `NameRules.GetCustomPart(fileName)` returns the range to preselect (`Customer` in `ICustomerService.cs`). With no matching role, the name without extension is selected.
- **Type rename:** behind `ITypeRenamer`, in one lazily loaded class.
  - Get `VisualStudioWorkspace` through `IComponentModel`. This is Visual Studio's existing workspace, so no second compiler workspace is loaded.
  - Find the document by path.
  - Call `Renamer.RenameDocumentAsync(document, options, newName)` and apply the returned action set with `UpdateSolutionAsync`, then `workspace.TryApplyChanges`. [doc: Roslyn source, Renamer.cs](https://source.dot.net/Microsoft.CodeAnalysis.Workspaces/Rename/Renamer.cs.html)
  - Fallback: find the top-level type named like the file and call `Renamer.RenameSymbolAsync`.
- **This is the same rename engine Visual Studio uses, called through its API.** It does not drive the interactive rename UI, which cannot be scripted for a batch. To be confirmed with the owner as the reading of "Visual Studio's own rename refactoring".
- **File rename:** through the project (`VSHPROPID_EditLabel` on the hierarchy item) when the file is in a project, otherwise on disk.
- **[unverified]** Whether the project system then shows its own "rename the type too?" prompt. If it does, we rename the type first so there is nothing left to offer.
- **Linked rename:** `RenamePlanner` in the core takes the old and new name and the link group. It returns proposals (file or folder, new name). A dialog shows them with tick boxes and editable names. They are applied one by one, each with its own type rename, followed by a result summary.
- **Undo is not atomic across files.** Git is the safety net. No reliable cross-file undo was found. [inference]

### 4.8 Create, delete, paste, move

- **Create:** `NewFilePlanner` in the core parses the typed path, lists missing folders, and picks the template from the role.
  - Namespace = the project's default namespace (`VSHPROPID_DefaultNamespace`) plus the folder path.
  - File-scoped or block style is copied from a sibling file.
  - The file is written to disk. Legacy projects also get `IVsProject.AddItem`. Then it is opened.
- **Delete:** always a confirmation listing the items. The disk delete goes to the recycle bin through `IRecycleBin` (shell file operation with undo allowed). Legacy projects then get the item removed from the project.
- **Cut, copy, paste:** an internal clipboard of paths. Paste always shows "Copy" or "Move", the files, the destination and any name clashes.
- **Move to…:** a fuzzy folder picker built on the search engine.
- **Not in v1:** namespaces are not adjusted when a `.cs` file moves.
- **No drag and drop:** `AllowDrop="False"` on the root, no call to `DragDrop.DoDragDrop` anywhere, and mouse-move never starts a gesture. A unit test greps the UI sources for `DoDragDrop` and `AllowDrop="True"`.

### 4.9 How the spec section 9 targets are met and measured

| Target | Design | Measurement |
|---|---|---|
| No effect on startup or solution load | `AsyncPackage` with `AllowsBackgroundLoading`; `ProvideAutoLoad(SolutionExistsAndFullyLoaded, BackgroundLoad)`; async tool window creation; all indexing off the UI thread | Help > Manage Visual Studio Performance; `devenv /log` activity log; solution load timed with the extension on and off, 5 runs each |
| Memory under 50 MB (proposed working goal 30 MB) | Flat index, no per-file objects, virtualized rows, Roslyn and preview loaded lazily, no second workspace | Bench tool prints index bytes; devenv private bytes on and off, 5 minutes after load, 3 runs; heap snapshot filtered to our namespaces |
| Search well under 50 ms | In-memory, cancellable, incremental | Benchmark test (95th percentile under 15 ms at 100,000 entries); timings logged to an Output pane |
| Index updated without rescans | Watchers and Visual Studio events; rescan only on overflow | Counter of rescans in the Output pane; should stay at 0 in normal use |
| Git in the background | Debounced, one run per repo, installed git | Logged duration and run count per repo |
| VSIX a few MB at most (proposed under 1 MB) | Two assemblies, no bundled libraries or images | Build step fails over the limit |

All numbers must be taken on the owner's reference solution. None have been measured.

## 5. Milestones

**Running and debugging (all milestones).** Set `Explorer.Vsix` as the startup project and press F5. This deploys to the experimental instance (`devenv.exe /rootsuffix Exp`); the project must be marked Deploy in the solution file ([SDK-style post](https://devblogs.microsoft.com/visualstudio/sdk-style-support-for-extension-projects/)). Add `/log` to get the activity log. Use "Reset the Visual Studio Experimental Instance" if state gets stuck. A small `samples/TestSolution` (one SDK-style project, one legacy MVC project, a solution folder, two nested git repos) is the daily test bed. The real solution is used at each milestone's end.

### M0 — Skeleton and spikes (small)

- **Features:** package loads; empty tool window in the document area.
- **Spikes, each ending in a note in `docs/decisions.md`:**
  - Context menu on three item types (2.1).
  - Pin, first position, and Close All Tabs (2.2).
  - Scoped `Ctrl+L` (4.6).
  - JSON library (section 3).
  - Whether the VSIX installs on 2022.
- **Files:** `Explorer.sln`, `ExplorerPackage.cs`, `ExplorerToolWindow.cs`, `ExplorerPackage.vsct`, `source.extension.vsixmanifest`.
- **Verify:** F5; the window opens from the View menu; the activity log has no errors.

### M1 — First usable: tab, one drill-down view, open file, search

- **Features:**
  - Built-in "Solution" view (solution folders → projects → folders → files).
  - Arrows and Enter.
  - Open a file.
  - `Ctrl+L` global fuzzy finder.
  - Toggle hotkey and return to the previous file.
  - State kept while Visual Studio runs.
- **Core:** `FileIndex`, `IndexBuilder`, `DirectoryWatcher`, `FuzzyMatcher`, `SearchService`, `ColumnsViewModel`, `KeyMap`, `IHostWorkspace`.
- **Shell:** `VsWorkspaceAdapter` (`IVsSolution`, `IVsSolutionEvents`), `ExplorerControl.xaml`, `ColumnListBox`, `VirtualItemList`, `SearchBox`, `ToggleExplorerCommand`, `FrameTracker`.
- **Verify:**
  - Core tests pass.
  - On the real solution: time from open to first paint, search timing in the Output pane, memory on and off.
  - Add, rename and delete a file in Windows Explorer and watch the list update.

### M2 — Views from JSON

- **Features:**
  - Config loading with precedence and live reload.
  - Side-by-side columns.
  - View strip (four positions) and `Alt+1..9`.
  - Type-to-filter.
  - Noise rules.
  - Tree layout.
  - Pinned items.
  - Reveal Current File.
  - Hotkey show/hide mode.
  - Vim keys.
  - State saved in `.vs`.
  - Pinned first tab and re-show.
- **Core:** `ConfigLoader`, `ConfigMerger`, `ViewDefinition`, `ColumnBinding`, `GlobMatcher`, `StateStore`, `VimKeyMap`.
- **Shell:** `ViewStrip`, `TreeListView`, `FramePinning`, `ConfigErrorBar`, `explorer.schema.json`.
- **Verify:**
  - The example in 2.4 loads against the real solution.
  - A broken JSON file shows an error and keeps the old views.
  - Close All Tabs leaves the explorer present.

### M3 — Context menu and file operations

- **Features:**
  - Visual Studio's menu on our items.
  - Membership markers.
  - Create file and folder from a typed path.
  - Delete with confirmation, to the recycle bin.
  - Cut, copy, paste with confirmation.
  - Move to…
- **Core:** `ProjectFileParser`, `NewFilePlanner`, `FileTemplates`, `PastePlanner`, `DeletePlanner`.
- **Shell:** `HierarchyResolver`, `SelectionPublisher` (`IVsTrackSelectionEx`, `IVsMultiItemSelect`), `VsContextMenu`, `ConfirmDialog`, `FolderPicker`, `RecycleBin`, `ProjectItemService`.
- **Verify (manual matrix, SDK-style and legacy projects):**
  - Set startup project.
  - Build.
  - Manage NuGet.
  - Properties.
  - Publish.
  - An entry from another extension.
  - A deleted file is in the recycle bin.

### M4 — Git

- **Features:**
  - Status markers in every view.
  - Changed-files view grouped by repo.
  - Uncommitted and branch-against-base modes.
  - Base guess and override.
  - Open the diff.
  - Repo pill.
- **Core:** `GitLocator`, `RepoDiscovery`, `GitRunner`, `StatusParser`, `BaseBranchResolver`, `GitStatusService`.
- **Shell:** `DiffOpener` (`IVsDifferenceService`), `ChangesView`.
- **Verify:**
  - Parser tests on recorded output.
  - Integration tests on temporary repos.
  - On the real solution: switch branches and commit from the built-in window and watch the markers follow.
  - Check that no `index.lock` errors appear.

### M5 — Name rules

- **Features:**
  - Linked selection (highlight and filter).
  - Kind detection, cache and kind pill.
  - Extension pill.
  - Smart rename.
  - Linked rename with type rename.
- **Core:** `NameRuleSet`, `RoleMatcher`, `LinkResolver`, `KindScanner`, `IndexCache`, `RenamePlanner`.
- **Shell:** `InlineRenameBox`, `LinkedRenameDialog`, `RoslynTypeRenamer`.
- **Verify:**
  - Rename `Customer` to `Client` across controller, service, interface, repository and views folder in the test solution.
  - The solution still builds.
  - References are updated.

### M6 — Preview pane, hardening, release

- **Features:**
  - Preview pane.
  - Full measurement pass against spec section 9.
  - VS 2022 pass.
  - Marketplace assets.
- **Verify:** the table in 4.9, written up with real numbers.

## 6. Testing

**Unit tests in the core (most of the logic):**
- Config parsing, merging and precedence.
- Glob and role matching, including `I{name}Service` against `{name}Service`.
- Link resolution.
- Rename and create planners.
- Index updates from synthetic watcher events, including overflow.
- Kind scanner on tricky sources (comments, strings, attributes, file-scoped namespaces, records).
- Cache round-trip and corruption.
- Fuzzy ranking order.
- Git output parsing.
- Base-branch choice.
- Navigation and key maps on the view models.
- The "no Visual Studio reference" and "no drag and drop" guard tests.

**Integration tests in the core:** real temporary folders and real temporary git repos using the installed git.

**Benchmarks:** search at 100,000 entries; index build and memory through `Explorer.Bench`.

**Manual checks in Visual Studio, as a checklist per milestone:**
- The context-menu matrix.
- Tab pinning and close behaviour.
- Key scoping (`Ctrl+L` in the editor still does its normal job).
- Focus return.
- Both themes.
- A 13-inch screen at 125–150% scaling.
- Type rename.
- Legacy against SDK-style projects.
- Solution close and reopen.
- Unloaded projects.

Automated UI tests inside Visual Studio are not planned for v1. The cost is high for a one-user tool.

## 7. Risks, unknowns, and spec issues

| # | Risk or unknown | Fallback |
|---|---|---|
| 1 | Context menu commands may not all target our selection in the modern project system [unverified] | Fallback C in 2.1 (select in the real Solution Explorer, show the menu there) |
| 2 | Pin property may not be the tab pin; "first" not controllable among other pinned tabs; close cannot be vetoed | `Window.PinTab` command; re-show on close; accept approximate "first" |
| 3 | Scoped key binding for a tool window is documented only in old docs | WPF-level `Ctrl+L` handling |
| 4 | JSON library version shipped by Visual Studio unknown | Newtonsoft, or bundle about 1 MB |
| 5 | Watcher overflow during branch switches or builds | Per-root background rescan; noise folders are never watched for content |
| 6 | Git contention with Visual Studio's own git | `--no-optional-locks`; debounce; one run per repo |
| 7 | Project system may show its own rename prompt, causing a double rename | Rename the type first; otherwise detect and skip our step |
| 8 | Membership guess wrong for SDK-style projects with custom globs | Authoritative check at action time; a setting to query the project instead |
| 9 | Preview colouring for C# may be plain | Accept plain text, or drop the pane |
| 10 | SDK-style VSIX on 2022 not confirmed | Classic csproj format |
| 11 | Visual Studio is not installed on this machine | Install 18.5 or later with the extension workload before M0 |

**Points in the spec to change or confirm with the owner:**

1. **"Close all tabs must not close it" can probably only be approximated** by reopening instantly. The effect for the owner is the same.
2. **Vim keys and type-to-filter conflict** (4.6). The spec needs the `/` rule or similar.
3. **"Through Visual Studio's own rename refactoring"** should read "through Visual Studio's rename engine" (4.7).
4. **"Nearest of main/master/develop" needs a definition.** Proposed: fewest commits since the merge base.
5. **The memory saving has a limit.** The built-in Solution Explorer's data lives in the project system and stays loaded whatever we do. Our 30–50 MB is added on top. Hiding the built-in window saves only its UI.
6. **Disk-first means no Dependencies node and no file nesting.** If the owner relies on nesting (`.cshtml.cs`, `.Designer.cs`), add a nesting rule in M5.
7. **The preview pane is the weakest value for its cost** on a 13-inch screen. It is last, and could be cut.
8. **The tree layout is a second navigation model.** Kept cheap as a flattened list. If it is rarely used, defer it past M2.
9. **Linked rename has no single undo.** State this in the dialog.
10. **Paste confirmation on every paste** is in the spec and kept. Make Enter confirm so the keyboard flow stays short.

## Sources

- [Choose the right Visual Studio extensibility model](https://learn.microsoft.com/en-us/visualstudio/extensibility/visualstudio-extensibility/how-it-works/models/extensibility-models?view=visualstudio)
- [VSSDK-compatible VisualStudio.Extensibility extensions](https://learn.microsoft.com/visualstudio/extensibility/visualstudio.extensibility/get-started/in-proc-extensions)
- [Remote UI](https://learn.microsoft.com/en-us/visualstudio/extensibility/visualstudio-extensibility/how-it-works/remote-ui?view=visualstudio)
- [Tool windows (VisualStudio.Extensibility)](https://learn.microsoft.com/en-us/visualstudio/extensibility/visualstudio.extensibility/tool-window/tool-window)
- [What is Visual Studio extensibility?](https://learn.microsoft.com/en-us/visualstudio/extensibility/visualstudio.extensibility/visualstudio-extensibility)
- [Modernizing Visual Studio extension compatibility](https://devblogs.microsoft.com/visualstudio/modernizing-visual-studio-extension-compatibility-effortless-migration-for-extension-developers-and-users/)
- [SDK-style support for extension projects](https://devblogs.microsoft.com/visualstudio/sdk-style-support-for-extension-projects/)
- [Experimental APIs (project query tracking)](https://github.com/microsoft/VSExtensibility/blob/main/docs/experimental_apis.md)
- [IVsUIShell.ShowContextMenu](https://learn.microsoft.com/en-us/dotnet/api/microsoft.visualstudio.shell.interop.ivsuishell.showcontextmenu)
- [VsUIHierarchyWindowCmdIds](https://learn.microsoft.com/fr-fr/previous-versions/visualstudio/visual-studio-2010/bb163264(v=vs.100))
- [IVsTrackSelectionEx.OnSelectChangeEx](https://learn.microsoft.com/en-us/previous-versions/visualstudio/visual-studio-2010/bb142904(v=vs.100))
- [__VSFPROPID5](https://learn.microsoft.com/de-de/previous-versions/visualstudio/visual-studio-2013/hh280637(v=vs.120))
- [ProvideKeyBindingTableAttribute](https://learn.microsoft.com/en-us/previous-versions/visualstudio/visual-studio-2013/bb162540(v=vs.120))
- [How to cancel IVsWindowFrame close (Q&A)](https://learn.microsoft.com/answers/questions/984746/how-to-cancel-ivswindowframe-close-via-vspackage.html)
- [Tool window is closing, or is it really (Dr. eX)](https://learn.microsoft.com/en-us/archive/blogs/dr._ex/tool-window-is-closing-or-is-it-really)
- [Roslyn Renamer.cs](https://source.dot.net/Microsoft.CodeAnalysis.Workspaces/Rename/Renamer.cs.html)

## Files to create first (highest risk)

- `src/Explorer.Vsix/ExplorerPackage.cs` — package attributes, tool window registration, key binding table, commands.
- `src/Explorer.Vsix/Shell/VsContextMenu.cs`, with `SelectionPublisher.cs` and `HierarchyResolver.cs` — the highest-risk integration.
- `src/Explorer.Core/Index/FileIndex.cs` — memory and performance foundation.
- `src/Explorer.Core/Config/ConfigLoader.cs` — schema, name rules, precedence.
