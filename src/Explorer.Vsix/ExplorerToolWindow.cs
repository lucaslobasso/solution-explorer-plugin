using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Shell;

namespace Explorer.Vsix
{
    [Guid("a0c4e6b8-2d3f-4a51-8b7c-9e1f3d5a7c02")]
    public sealed class ExplorerToolWindow : ToolWindowPane
    {
        public ExplorerToolWindow() : base(null)
        {
            Caption = "Explorer";
            Content = new SpikePanel(this);
        }
    }
}
