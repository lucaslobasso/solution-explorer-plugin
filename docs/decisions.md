# M0 spikes and decisions

Each spike answers a question PLAN.md marks as unverified. Try it in the experimental instance (see README), then fill in the result and the decision. Results marked `TODO` have not been tried yet.

## How to run the experimental instance

1. Open `Explorer.slnx` in Visual Studio 2026, set `Explorer.Vsix` as the startup project, press F5. Or from a terminal: build with `scripts/run-exp.ps1`.
2. In the new window: **View > Solution Explorer Plus** opens the spike panel as a tab in the editor area.
3. The panel has two buttons ("Pin this tab", "Show frame info") and a log box.

## Spike 1: pin the tab (PLAN.md 2.2)

- **Question:** does `VSFPROPID_IsPinned = true` pin the tab (move it left, survive "Close All But Pinned"), or is it something else?
- **Try:** click "Pin this tab", note the HRESULT in the log. Open a few files; check where the explorer tab sits. Click "Show frame info".
- **Result (owner, 2026-11-12):** the button pinned the tab.
- **Decision:** use `SetProperty(VSFPROPID_IsPinned, true)`; no `Window.PinTab` fallback needed. Position among other pinned tabs is still not under our control.

## Spike 2: Close All Tabs (PLAN.md 2.2)

- **Question:** does "Close All Tabs" (and "Close All But This") close our document-area tool window?
- **Try:** with the panel open, use Window > Close All Documents, then the tab context menu "Close All Tabs".
- **Result (owner, 2026-11-12):** the tab did **not** survive Close All Tabs.
- **Decision:** implement the re-show fallback (`IVsWindowFrameNotify3`, re-show and re-pin on close unless we closed it ourselves or the solution/IDE is closing). Scheduled in M2. The pane object survives a close, so scroll, selection and expansion are kept.

## Spike 3: Ctrl+L inside the window (PLAN.md 4.6)

- **Question:** does Ctrl+L reach our WPF window, or does Visual Studio's global binding eat it first?
- **Try:** click in the panel, press Ctrl+L; look for `Key: Control+L` in the log. Then go to a code editor and confirm Ctrl+L still cuts the line there.
- **Result (owner, 2026-11-12):** with focus in our panel, Ctrl+L showed in the log (it reaches our WPF window). In a code editor Ctrl+L still did its normal job (cut line).
- **Decision:** handle Ctrl+L in the window's `PreviewKeyDown`; no `ProvideKeyBindingTable` needed. Ctrl+Alt+L still opens the built-in Solution Explorer until M1 binds the toggle command.

## Spike 4: right-click menu on our items (PLAN.md 2.1)

- **Question:** can we show Visual Studio's own item menu for a project item from our window?
- **Status (2026-11-12):** built in `Shell/VsContextMenu.cs` (resolve hierarchy + item id, publish selection with `IVsTrackSelectionEx.OnSelectChangeEx`, `IVsUIShell.ShowContextMenu` with the shell's item/folder/project menu ids). Right-click, Menu key and Shift+F10 call it.
- **Result (verified by self-test, 2026-11-12):** works. After right-click the shell's selection is our row (`DTE.SelectedItems` names it, for projects and files), and running Visual Studio's own `Project.SetasStartUpProject` changed the startup project from Api to Dal, so menu commands act on the row we selected. The menu is modal, so the test posts it and closes it from a timer. Still worth a manual look: the exact menu contents on folders, and that other extensions' entries appear.
- **Decision:** `IVsTrackSelectionEx.OnSelectChangeEx` + `IVsUIShell.ShowContextMenu` with the shell's project/folder/item menu ids (the planned Option B). No fallback needed.

## Spike 5: JSON library (PLAN.md section 3)

- **Question:** which JSON library can the VSIX use without growing the package?
- **Try:** check which `System.Text.Json` / `Newtonsoft.Json` versions Visual Studio 2026 loads (look in `Common7\IDE`) and reference one of them without bundling.
- **Result:** TODO
- **Decision:** TODO

## Spike 6: install on Visual Studio 2022 (PLAN.md section 1)

- **Question:** does the SDK-style VSIX built here install on 2022 (the manifest targets `[17.10,)`)?
- **Not possible here:** this machine has no working 2022 install. Test on a machine that does, or skip (2022 support is optional per the spec).
- **Result:** TODO

## Findings so far (not spikes)

- **Visual Studio 2026 Community 18.12** is installed at `C:\Program Files\Microsoft Visual Studio\18\Community`, with the extension workload.
- **Build tools:** `Microsoft.VSSDK.BuildTools` 18.12.1606 and 18.11.1034 need `Microsoft.VisualStudio.SDK.Analyzers` 17.7.179 / 17.7.161, which nuget.org did not have on 2026-11-11 (newest 17.7.122). We use **18.9.820** with `Microsoft.VisualStudio.SDK` **17.14.40265**. Revisit when nuget.org catches up.
- **NuGet:** the machine-wide NuGet config lists a missing local source and a Telerik feed that fails, so restore fails everywhere. The repo has its own `nuget.config` that uses nuget.org only.
- **Package size:** the M0 VSIX is about 33 KB (target: under 1 MB).
- **Deploys cleanly:** `msbuild /p:DeployExtension=true` installs the extension into the experimental hive (`%LOCALAPPDATA%\Microsoft\VisualStudio\18.0_*Exp\Extensions`). The generated pkgdef registers the tool window with `Style=MDI` in the document well and the package with background loading. Whether the window actually opens and behaves as expected has **not** been tried; that is what the spikes above are for.
