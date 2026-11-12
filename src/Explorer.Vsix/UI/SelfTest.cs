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
    /// Script lines:  wait MS | key NAME | ctrlL | search TEXT | clearsearch | shot NAME | dump NAME | done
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
                        case "ctrlL": c.SimulateCtrlL(); await Task.Delay(150); break;
                        case "search": c.SimulateSearch(arg); await Task.Delay(700); break;
                        case "clearsearch": c.SimulateKey(Key.Escape); await Task.Delay(250); break;
                        case "shot": await Task.Delay(300); Shot(c, Path.Combine(dir, arg + ".png")); break;
                        case "dump": File.WriteAllText(Path.Combine(dir, arg + ".txt"), Dump(c)); break;
                        case "toggle": RunVsCommand("View.SolutionExplorerPlus"); await Task.Delay(1200); break;
                        case "closeall": RunVsCommand("Window.CloseAllDocuments"); await Task.Delay(1800); break;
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
                    if (w.Caption == "Explorer") return "visible=" + w.Visible + " linkable=" + w.Linkable;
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
            var vm = c.Columns;
            if (vm == null) return "no session\n";
            sb.AppendLine("active=" + vm.ActiveColumn);
            for (var i = 0; i < vm.Columns.Count; i++)
            {
                var col = vm.Columns[i];
                sb.AppendLine($"col{i} owner={(col.Owner?.Name ?? "(root)")} items={col.Items.Count} selected={(col.Selected?.Name ?? "-")} active={col.IsActive}");
            }
            sb.AppendLine("search='" + c.SearchText + "' results=" + c.Results.Count + " inSearch=" + c.InSearch);
            foreach (var r in c.Results.Take(5)) sb.AppendLine("  result " + r.Name + "  (" + r.Folder + ")");
            sb.AppendLine("status=" + c.StatusLine);
            sb.AppendLine("activeWindow=" + ActiveWindowCaption());
            sb.AppendLine("explorerWindow=" + ExplorerWindowState());
            sb.AppendLine("hiddenEvents=" + ExplorerPackage.ReshowCount);
            return sb.ToString();
        }
    }
}
#endif
