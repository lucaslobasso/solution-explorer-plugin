using System;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace Explorer.Vsix.Shell
{
    /// <summary>
    /// Remembers which editor tab was active before the explorer, so the toggle key can return to it.
    /// A frame counts as an editor tab when it has a document path (tool windows do not).
    /// </summary>
    internal sealed class FrameTracker : IVsWindowFrameEvents
    {
        public IVsWindowFrame? ActiveFrame { get; private set; }
        public IVsWindowFrame? LastDocument { get; private set; }
        public IVsWindowFrame? ExplorerFrame { get; set; }

        public bool IsExplorer(IVsWindowFrame? frame) => frame != null && ExplorerFrame != null && ReferenceEquals(frame, ExplorerFrame);

        public static bool IsDocumentFrame(IVsWindowFrame? frame)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (frame == null) return false;
            return frame.GetProperty((int)__VSFPROPID.VSFPROPID_pszMkDocument, out var doc) == VSConstants.S_OK
                   && doc is string s && s.Length > 0;
        }

        /// <summary>Called right before switching to the explorer, in case no activation event was seen yet.</summary>
        public void RememberCurrentDocument(IVsWindowFrame? current)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (current != null && !IsExplorer(current) && IsDocumentFrame(current)) LastDocument = current;
        }

        public void OnActiveFrameChanged(IVsWindowFrame oldFrame, IVsWindowFrame newFrame)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            ActiveFrame = newFrame;
            if (newFrame != null && !IsExplorer(newFrame) && IsDocumentFrame(newFrame)) LastDocument = newFrame;
        }

        public void OnFrameCreated(IVsWindowFrame frame) { }

        public void OnFrameDestroyed(IVsWindowFrame frame)
        {
            if (ReferenceEquals(frame, LastDocument)) LastDocument = null;
        }

        /// <summary>Raised on the UI thread when the explorer tab was closed or hidden (not merely moved behind another tab).</summary>
        public event Action? ExplorerHidden;

        public void OnFrameIsVisibleChanged(IVsWindowFrame frame, bool newIsVisible)
        {
            if (!newIsVisible && IsExplorer(frame)) ExplorerHidden?.Invoke();
        }
        public void OnFrameIsOnScreenChanged(IVsWindowFrame frame, bool newIsOnScreen) { }
    }
}
