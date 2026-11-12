using Explorer.Core.Operations;
using Microsoft.VisualBasic.FileIO;

namespace Explorer.Vsix.Shell
{
    /// <summary>Deletes go to the Recycle Bin, so a wrong delete can be undone from Windows.</summary>
    internal sealed class RecycleBin : IRecycleBin
    {
        public void Delete(string path, bool isDirectory)
        {
            if (isDirectory)
                FileSystem.DeleteDirectory(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
            else
                FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
        }
    }
}
