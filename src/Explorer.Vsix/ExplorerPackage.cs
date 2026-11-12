using System;
using System.ComponentModel.Design;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Task = System.Threading.Tasks.Task;

namespace Explorer.Vsix
{
    /// <summary>
    /// Package entry point. Loads in the background so Visual Studio startup and solution load are
    /// never blocked (spec section 9).
    /// </summary>
    [PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
    [InstalledProductRegistration("Solution Explorer Plus", "Full-screen, keyboard-first Solution Explorer replacement.", "0.0.1")]
    [ProvideMenuResource("Menus.ctmenu", 1)]
    // Style = MDI + the document-well window puts the tool window in the editor area, like a document tab.
    [ProvideToolWindow(typeof(ExplorerToolWindow),
        Style = VsDockStyle.MDI,
        Window = DocumentWellGuid,
        MultiInstances = false)]
    [Guid(PackageGuidString)]
    public sealed class ExplorerPackage : AsyncPackage
    {
        public const string PackageGuidString = "b3a2f8d1-6c0e-4d57-9a1b-2e7c4f9d8a30";
        public const string CommandSetGuidString = "5e9d4c72-1a38-4f6b-b0d2-8c3a7e1f6b94";
        public const int ShowExplorerCommandId = 0x0100;
        private const string DocumentWellGuid = "3ae79031-e1bc-11d0-8f78-00a0c9110057";

        protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
        {
            await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            if (await GetServiceAsync(typeof(IMenuCommandService)) is OleMenuCommandService commands)
            {
                var id = new CommandID(new Guid(CommandSetGuidString), ShowExplorerCommandId);
                commands.AddCommand(new MenuCommand((s, e) => ShowExplorer(), id));
            }
        }

        private void ShowExplorer()
        {
            JoinableTaskFactory.RunAsync(async () =>
            {
                var window = await ShowToolWindowAsync(typeof(ExplorerToolWindow), 0, create: true, cancellationToken: DisposalToken);
                await JoinableTaskFactory.SwitchToMainThreadAsync(DisposalToken);
                if (window?.Frame is IVsWindowFrame frame)
                {
                    Microsoft.VisualStudio.ErrorHandler.ThrowOnFailure(frame.Show());
                }
            }).FileAndForget("explorer/show");
        }
    }
}
