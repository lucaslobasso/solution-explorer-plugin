using System.Runtime.InteropServices;
using Explorer.Vsix.UI;
using Microsoft.VisualStudio.Shell;

namespace Explorer.Vsix
{
    [Guid("a0c4e6b8-2d3f-4a51-8b7c-9e1f3d5a7c02")]
    public sealed class ExplorerToolWindow : ToolWindowPane
    {
        public ExplorerToolWindow() : base(null)
        {
            Caption = "Explorer";
            Control = new ExplorerControl();
            Content = Control;
        }

        internal ExplorerControl Control { get; }

        public override void OnToolWindowCreated()
        {
            base.OnToolWindowCreated();
            (Package as ExplorerPackage)?.WireWindow(this);
        }
    }
}
