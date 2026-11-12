using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace Explorer.Core.Indexing
{
    /// <summary>
    /// Remembers what each C# file declares, keyed by path, size and write time, so nothing is scanned twice: not when the
    /// index is rebuilt after a file change, and not the next time Visual Studio starts (PLAN.md 4.2, cached on disk).
    /// A file that was edited has a new size or time, so its entry no longer matches and it is scanned again.
    /// </summary>
    public sealed class KindStore
    {
        private const int Magic = 0x4B4E4431; // "KND1": a different value (a future format) is simply ignored
        private readonly Dictionary<string, (long ticks, int size, CodeKind kind)> _map =
            new Dictionary<string, (long, int, CodeKind)>(StringComparer.OrdinalIgnoreCase);
        private readonly object _gate = new object();

        public int Count { get { lock (_gate) return _map.Count; } }

        public bool TryGet(string path, long ticks, int size, out CodeKind kind)
        {
            lock (_gate)
            {
                if (_map.TryGetValue(path, out var e) && e.ticks == ticks && e.size == size) { kind = e.kind; return true; }
            }
            kind = CodeKind.Unknown;
            return false;
        }

        public void Set(string path, long ticks, int size, CodeKind kind)
        {
            lock (_gate) _map[path] = (ticks, size, kind);
        }

        /// <summary>Loads a saved store. A missing, old or damaged file just gives an empty store.</summary>
        public static KindStore Load(string file)
        {
            var store = new KindStore();
            try
            {
                if (!File.Exists(file)) return store;
                using (var r = new BinaryReader(File.OpenRead(file), Encoding.UTF8))
                {
                    if (r.ReadInt32() != Magic) return store;
                    var count = r.ReadInt32();
                    for (var i = 0; i < count; i++)
                    {
                        var path = r.ReadString();
                        var ticks = r.ReadInt64();
                        var size = r.ReadInt32();
                        var kind = (CodeKind)r.ReadByte();
                        store._map[path] = (ticks, size, kind);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is EndOfStreamException || ex is UnauthorizedAccessException || ex is ArgumentException)
            {
                return new KindStore(); // damaged: start over, it only costs a rescan
            }
            return store;
        }

        public void Save(string file)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                var temp = file + ".tmp";
                using (var w = new BinaryWriter(File.Create(temp), Encoding.UTF8))
                {
                    lock (_gate)
                    {
                        w.Write(Magic);
                        w.Write(_map.Count);
                        foreach (var kv in _map) { w.Write(kv.Key); w.Write(kv.Value.ticks); w.Write(kv.Value.size); w.Write((byte)kv.Value.kind); }
                    }
                }
                if (File.Exists(file)) File.Delete(file);
                File.Move(temp, file);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { /* losing the cache only costs a rescan */ }
        }

        /// <summary>
        /// Fills in the kind of every .cs file of the index from the cache and scans the rest on two low-priority
        /// background threads. Calls <paramref name="done"/> once at the end if anything was scanned.
        /// </summary>
        public void Apply(FileIndex index, CancellationToken ct, Action? done)
        {
            var pending = new List<int>();
            for (var f = 0; f < index.FileCount; f++)
            {
                var name = index.FileName(f);
                if (!name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) continue;
                if (TryGet(index.FilePath(f), index.ModifiedTicks(f), index.Size(f), out var kind)) index.SetKind(f, kind);
                else pending.Add(f);
            }
            if (pending.Count == 0) return;

            var next = -1;
            var running = 2;
            ThreadStart work = () =>
            {
                try
                {
                    while (!ct.IsCancellationRequested)
                    {
                        var i = Interlocked.Increment(ref next);
                        if (i >= pending.Count) break;
                        var f = pending[i];
                        var path = index.FilePath(f);
                        var kind = ScanFile(path);
                        if (kind == CodeKind.Unknown) continue; // unreadable right now; try again next time
                        index.SetKind(f, kind);
                        Set(path, index.ModifiedTicks(f), index.Size(f), kind);
                    }
                }
                finally
                {
                    if (Interlocked.Decrement(ref running) == 0 && !ct.IsCancellationRequested) done?.Invoke();
                }
            };
            for (var t = 0; t < 2; t++)
                new Thread(work) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "SolutionExplorerPlus.KindScan" }.Start();
        }

        /// <summary>Reads at most the first 32 KB of the file and scans it.</summary>
        public static CodeKind ScanFile(string path)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    var buffer = new byte[Math.Min(fs.Length, KindScanner.MaxChars * 2)]; // 2 bytes/char is the worst case for UTF-8 text we care about
                    var read = 0;
                    while (read < buffer.Length)
                    {
                        var n = fs.Read(buffer, read, buffer.Length - read);
                        if (n <= 0) break;
                        read += n;
                    }
                    return KindScanner.Scan(Encoding.UTF8.GetString(buffer, 0, read));
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return CodeKind.Unknown; }
        }
    }
}
