#if DEBUG
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Explorer.Vsix.UI
{
    /// <summary>
    /// Debug-only test hook. If the environment variable SLNEXP_SELFTEST names a script file, the control runs
    /// it once the index is ready: scripted keys and searches go through the same handlers as real input, and
    /// "shot"/"dump" write a PNG of the control and a text dump of its state next to the script.
    /// Script lines (# starts a comment):
    ///   wait MS | key NAME | text CHARS | alt N | ctrlL | search TEXT | clearsearch | view N | vim on|off
    ///   strip top|bottom|left|right | reveal RELATIVE-PATH | toggle | revealcmd | closeall | shot NAME | dump NAME | done
    /// Never compiled into release builds.
    /// </summary>
    internal static class SelfTest
    {
        private static bool _started;

        public static void MaybeStart(ExplorerControl control)
        {
            if (_started) return;
            var script = Environment.GetEnvironmentVariable("SLNEXP_SELFTEST");
            if (string.IsNullOrEmpty(script) || !File.Exists(script)) return;
            _started = true;
            _ = RunAsync(control, script!);
        }

        private static async Task RunAsync(ExplorerControl c, string script)
        {
            var dir = Path.GetDirectoryName(script)!;
            var log = new StringBuilder();
            try
            {
                await Task.Delay(1500);
                foreach (var raw in File.ReadAllLines(script))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    var sp = line.IndexOf(' ');
                    var cmd = sp < 0 ? line : line.Substring(0, sp);
                    var arg = sp < 0 ? "" : line.Substring(sp + 1).Trim();
                    log.AppendLine("> " + line);
                    switch (cmd)
                    {
                        case "wait": await Task.Delay(int.Parse(arg)); break;
                        case "key": c.SimulateKey((Key)Enum.Parse(typeof(Key), arg)); await Task.Delay(250); break;
                        case "text": c.SimulateText(arg); await Task.Delay(250); break;
                        case "alt": c.SimulateAltDigit(int.Parse(arg)); await Task.Delay(300); break;
                        case "ctrlL": c.SimulateCtrlL(); await Task.Delay(150); break;
                        case "pill": c.SimulatePill(int.Parse(arg)); await Task.Delay(700); break;
                        case "search": c.SimulateSearch(arg); await Task.Delay(700); break;
                        case "clearsearch": c.SimulateKey(Key.Escape); await Task.Delay(250); break;
                        case "view": c.SwitchToView(int.Parse(arg) - 1); await Task.Delay(300); break;
                        case "vim": c.VimMode = arg == "on"; break;
                        case "strip": c.ApplyStripPosition(arg); await Task.Delay(300); break;
                        case "reveal": log.AppendLine("  -> " + c.Reveal(Path.Combine(c.SolutionDirectory, arg.Replace('/', '\\')))); await Task.Delay(300); break;
                        case "toggle": RunVsCommand("View.SolutionExplorerPlus"); await Task.Delay(1200); break;
                        case "revealcmd": RunVsCommand("View.SolutionExplorerPlusReveal"); await Task.Delay(1500); break;
                        case "closeall": RunVsCommand("Window.CloseAllDocuments"); await Task.Delay(1800); break;
                        case "shot": await Task.Delay(300); Shot(c, Path.Combine(dir, arg + ".png")); break;
                        case "dump": File.WriteAllText(Path.Combine(dir, arg + ".txt"), Dump(c)); break;
                        case "cmd": c.SimulateCommand((ExplorerCommand)Enum.Parse(typeof(ExplorerCommand), arg)); await Task.Delay(500); break;
                        case "prompt": c.PromptText = arg; await Task.Delay(200); break;
                        case "enter": c.AcceptPrompt(); await Task.Delay(1500); break;
                        case "confirm": ConfirmDialog.TestAnswer = arg == "yes"; break;
                        case "extend": c.ActiveView?.ExtendMark(int.Parse(arg)); await Task.Delay(150); break;
                        case "linked":
                            LinkedRenameDialog.TestChoice = ps => arg == "all" ? LinkedRenameChoice.RenameSelected : arg == "only" ? LinkedRenameChoice.RenameOnlyThis : LinkedRenameChoice.Cancel;
                            break;
                        case "menu": await ShowMenuTest(c, dir, arg); break;
                        case "startup":
                            // A shell command that acts on "the selected project": proves the menu's commands see our row.
                            try { RunVsCommand("Project.SetasStartUpProject"); } catch (Exception ex) { log.AppendLine("  command failed: " + ex.Message); }
                            await Task.Delay(800);
                            break;
                        case "done": break;
                        default: log.AppendLine("  unknown command"); break;
                    }
                }
            }
            catch (Exception ex)
            {
                log.AppendLine("ERROR: " + ex);
            }
            File.WriteAllText(Path.Combine(dir, "done.txt"), log.ToString());
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool EndMenu();
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }
        [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out Rect r);

        private static long _menuElapsedMs = -1;

        /// <summary>
        /// Opens Visual Studio's context menu on the current row. A timer fires while the menu is up: it saves a screenshot
        /// of the Visual Studio window (menus are separate windows, so a screen grab is the only way to see them) and then
        /// closes the menu so the script can continue.
        /// </summary>
        private static async Task ShowMenuTest(ExplorerControl c, string dir, string name)
        {
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                try
                {
                    var h = System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle;
                    if (GetWindowRect(h, out var r))
                    {
                        using (var bmp = new System.Drawing.Bitmap(r.Right - r.Left, r.Bottom - r.Top))
                        using (var g = System.Drawing.Graphics.FromImage(bmp))
                        {
                            g.CopyFromScreen(r.Left, r.Top, 0, 0, bmp.Size);
                            bmp.Save(Path.Combine(dir, name + ".png"), System.Drawing.Imaging.ImageFormat.Png);
                        }
                    }
                }
                catch (Exception) { }
                EndMenu();
            };
            timer.Start();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            c.SimulateMenu();
            sw.Stop();
            _menuElapsedMs = sw.ElapsedMilliseconds;
            await Task.Delay(2600);
        }

        /// <summary>Where in the menu bar "Solution Explorer Plus" entries are (e.g. "View > Solution Explorer Plus").</summary>
        private static string FindMenuEntries()
        {
            Microsoft.VisualStudio.Shell.ThreadHelper.ThrowIfNotOnUIThread();
            var found = new System.Collections.Generic.List<string>();
            try
            {
                var bars = Dte()?.CommandBars as Microsoft.VisualStudio.CommandBars.CommandBars;
                if (bars == null) return "(no command bars)";
                var menuBar = bars["MenuBar"];
                Walk(menuBar.Controls, "", 0, found);
            }
            catch (Exception ex) { return "(error " + ex.Message + ")"; }
            return found.Count == 0 ? "(none found)" : string.Join(" | ", found);
        }

        private static void Walk(Microsoft.VisualStudio.CommandBars.CommandBarControls controls, string path, int depth, System.Collections.Generic.List<string> found)
        {
            Microsoft.VisualStudio.Shell.ThreadHelper.ThrowIfNotOnUIThread();
            if (depth > 3) return;
            foreach (Microsoft.VisualStudio.CommandBars.CommandBarControl c in controls)
            {
                string caption;
                try { caption = (c.Caption ?? "").Replace("&", ""); } catch { continue; }
                if (caption.IndexOf("Solution Explorer Plus", StringComparison.OrdinalIgnoreCase) >= 0)
                    found.Add(path + caption + (c.Visible ? "" : " [hidden]") + (c.Enabled ? "" : " [disabled]"));
                if (c is Microsoft.VisualStudio.CommandBars.CommandBarPopup popup)
                {
                    try { Walk(popup.Controls, path + caption + " > ", depth + 1, found); } catch { }
                }
            }
        }

        private static string SelectedItemInShell()
        {
            Microsoft.VisualStudio.Shell.ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                var items = Dte()?.SelectedItems;
                if (items == null || items.Count == 0) return "(nothing)";
                return items.Count + " item(s), first: " + items.Item(1).Name;
            }
            catch (Exception ex) { return "(error " + ex.Message + ")"; }
        }

        private static EnvDTE80.DTE2? Dte() =>
            Microsoft.VisualStudio.Shell.Package.GetGlobalService(typeof(EnvDTE.DTE)) as EnvDTE80.DTE2;

        private static void RunVsCommand(string name)
        {
            Microsoft.VisualStudio.Shell.ThreadHelper.ThrowIfNotOnUIThread();
            Dte()?.ExecuteCommand(name);
        }

        private static string ActiveWindowCaption()
        {
            Microsoft.VisualStudio.Shell.ThreadHelper.ThrowIfNotOnUIThread();
            try { return Dte()?.ActiveWindow?.Caption ?? "(none)"; } catch (Exception ex) { return "(error " + ex.Message + ")"; }
        }

        private static string ExplorerWindowState()
        {
            Microsoft.VisualStudio.Shell.ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                var dte = Dte();
                if (dte == null) return "(no dte)";
                for (var i = 1; i <= dte.Windows.Count; i++)
                {
                    var w = dte.Windows.Item(i);
                    if (w.Caption == "Explorer") return "visible=" + w.Visible;
                }
                return "not found";
            }
            catch (Exception ex) { return "(error " + ex.Message + ")"; }
        }

        private static void Shot(ExplorerControl c, string path)
        {
            var w = Math.Max(1, (int)c.ActualWidth);
            var h = Math.Max(1, (int)c.ActualHeight);
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(c);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            using (var fs = File.Create(path)) enc.Save(fs);
        }

        private static string Dump(ExplorerControl c)
        {
            var sb = new StringBuilder();
            var view = c.ActiveView;
            if (view == null) return "no view\n";
            sb.AppendLine("tabs=" + string.Join(" | ", c.Tabs.Select(t => (t.IsActive ? "*" : "") + t.Number + ":" + t.Title)) + "  stripDock=" + c.StripDock);
            sb.AppendLine("view=" + view.Id + " active=" + view.ActiveColumn + " filter='" + view.FilterText + "' vim=" + c.VimMode);
            for (var i = 0; i < view.Columns.Count; i++)
            {
                var col = view.Columns[i];
                var linked = col.Items.Where(n => n.IsLinked).Select(n => n.Name).ToList();
                sb.AppendLine($"col{i} '{col.Title}' owner={(col.Owner?.Name ?? "-")} items={col.Items.Count} selected={(col.Selected?.Name ?? "-")} active={col.IsActive}" +
                              (linked.Count > 0 ? " linked=[" + string.Join(",", linked) + "]" : ""));
            }
            var marked = view.Columns.SelectMany(col => col.Marked).Select(n => n.Name).ToList();
            if (marked.Count > 0) sb.AppendLine("marked=[" + string.Join(",", marked) + "]");
            if (c.IsPrompting) sb.AppendLine("prompt='" + c.PromptTitleText + "' text='" + c.PromptText + "' selected='" + c.PromptSelection + "' error='" + c.PromptErrorText + "'");
            if (ConfirmDialog.LastHeading != null) sb.AppendLine("lastConfirm='" + ConfirmDialog.LastHeading + "' lines=[" + string.Join(" | ", ConfirmDialog.LastLines ?? new string[0]) + "]");
            if (LinkedRenameDialog.LastLines != null) sb.AppendLine("lastLinkedRename=[" + string.Join(" | ", LinkedRenameDialog.LastLines) + "]");
            sb.AppendLine("pills=[" + string.Join(" ", c.Pills.Select(p => (p.IsActive ? "*" : "") + p.Number + ":" + p.Label)) + "]");
            sb.AppendLine("search='" + c.SearchText + "' results=" + c.Results.Count + " inSearch=" + c.InSearch);
            foreach (var r in c.Results.Take(5)) sb.AppendLine("  result " + r.Name + "  (" + r.Folder + ")");
            sb.AppendLine("status=" + c.StatusLine);
            sb.AppendLine("configError=" + c.ConfigErrorLine);
            sb.AppendLine("activeWindow=" + ActiveWindowCaption());
            sb.AppendLine("explorerWindow=" + ExplorerWindowState());
            sb.AppendLine("hiddenEvents=" + ExplorerPackage.ReshowCount);
            sb.AppendLine("shellSelection=" + SelectedItemInShell());
            sb.AppendLine("menuEntries=" + FindMenuEntries());
            try
            {
                var startup = Dte()?.Solution?.SolutionBuild?.StartupProjects as Array;
                sb.AppendLine("startupProject=" + (startup == null || startup.Length == 0 ? "(none)" : string.Join(",", startup.Cast<object>())));
            }
            catch (Exception ex) { sb.AppendLine("startupProject=(error " + ex.Message + ")"); }
            var menu = Shell.OperationsController.LastMenuResult;
            if (menu != null) sb.AppendLine("lastMenu: shown=" + menu.Shown + " kind=" + menu.Kind + " problem=" + menu.Problem + " blockedMs=" + _menuElapsedMs);
            var trace = Shell.RoslynRenamer.LastTrace;
            if (trace.Length > 0) sb.AppendLine("renameTrace:\r\n" + trace);
            return sb.ToString();
        }
    }
}
#endif
