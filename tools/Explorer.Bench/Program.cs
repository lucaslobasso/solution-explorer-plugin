using System;
using System.Diagnostics;
using System.Linq;
using Explorer.Core.Indexing;
using Explorer.Core.Search;

// Benchmark tool (PLAN.md sections 3 and 4.9). Usage: Explorer.Bench <folder> [<folder> ...]
// Indexes real folders and prints build time, memory held by the index, and search timings.
// "<solution> --session": open the solution the way the extension does (views, index, git for every repo) and report
// managed memory, time until ready and git status time. Read-only: git status only, and the session is not disposed so
// nothing is written into the solution's .vs folder.
if (args.Length == 2 && args[1] == "--session")
{
    GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
    var memBefore = GC.GetTotalMemory(true);
    var swOpen = Stopwatch.StartNew();
    var noConfig = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "slnexp-bench-none", "config.json");
    var session = Explorer.Core.ExplorerSession.Open(args[0], noConfig);
    var openMs = swOpen.ElapsedMilliseconds;
    while (!session.IndexReady && swOpen.Elapsed.TotalSeconds < 120) System.Threading.Thread.Sleep(10);
    var indexMs = swOpen.ElapsedMilliseconds;
    var git = session.Git;
    while (git != null && git.Repositories.Any(r => r.State == null) && swOpen.Elapsed.TotalSeconds < 120) System.Threading.Thread.Sleep(10);
    var gitMs = swOpen.ElapsedMilliseconds;
    System.Threading.Thread.Sleep(500);
    GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
    var memAfter = GC.GetTotalMemory(true);

    Console.WriteLine($"Session opened in {openMs} ms; index ready after {indexMs} ms; git status for all repos after {gitMs} ms");
    Console.WriteLine($"Views: {session.Views.Count}   Files: {session.Index.FileCount:N0}   Managed memory added: {(memAfter - memBefore) / 1048576.0:F2} MB");
    if (git == null) Console.WriteLine("Git: not installed");
    else foreach (var r in git.Repositories)
        Console.WriteLine($"Repo {r.Name,-28} branch {r.Branch,-24} {r.State?.Status.Files.Count ?? -1} changed");
    if (git != null && git.Repositories.Count > 0)
    {
        var swCmp = Stopwatch.StartNew();
        var cmp = git.CompareWithBase(git.Repositories[0]);
        Console.WriteLine($"Branch comparison for {git.Repositories[0].Name}: base {cmp.BaseRef ?? "(none)"}, {cmp.Files.Count} files, {swCmp.ElapsedMilliseconds} ms");
    }
    return;
}

// A .sln/.slnx argument prints the solution structure and indexes the folder it lives in.
if (args.Length == 1 && (args[0].EndsWith(".sln", StringComparison.OrdinalIgnoreCase) || args[0].EndsWith(".slnx", StringComparison.OrdinalIgnoreCase)))
{
    var lister = new Explorer.Core.Model.DirectoryLister(IndexBuilder.DefaultNoise);
    var t0 = Stopwatch.StartNew();
    var sln = Explorer.Core.Model.SolutionReader.Load(args[0], lister);
    t0.Stop();
    Console.WriteLine($"Solution {sln.Name}: {sln.Roots.Count} top-level nodes, {sln.Projects.Count} projects, read in {t0.ElapsedMilliseconds} ms");
    void Print(Explorer.Core.Model.ExplorerNode n, int depth)
    {
        if (depth > 1) return;
        Console.WriteLine($"{new string(' ', depth * 2)}[{n.Kind}] {n.Name}" + (n.Kind == Explorer.Core.Model.NodeKind.SolutionFolder ? $" ({n.GetChildren().Count})" : ""));
        if (n.Kind == Explorer.Core.Model.NodeKind.SolutionFolder) foreach (var c in n.GetChildren()) Print(c, depth + 1);
    }
    foreach (var r in sln.Roots) Print(r, 0);
    args = new[] { sln.Directory };
}
var roots = args.Length > 0 ? args : new[] { Environment.CurrentDirectory };

GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
var before = GC.GetTotalMemory(true);
var sw = Stopwatch.StartNew();
var index = new IndexBuilder().Build(roots);
sw.Stop();
GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
var after = GC.GetTotalMemory(true);

Console.WriteLine($"Roots:        {string.Join("; ", roots)}");
Console.WriteLine($"Files:        {index.FileCount:N0}   Directories: {index.DirectoryCount:N0}");
Console.WriteLine($"Build time:   {sw.ElapsedMilliseconds:N0} ms (cold-ish, includes disk walk)");
var bytes = after - before;
Console.WriteLine($"Index memory: {bytes / 1048576.0:F2} MB ({(index.FileCount == 0 ? 0 : bytes / index.FileCount)} bytes/file)");

// Kind scan (interface / enum / class): time one pass over every .cs file, single-threaded, cold-ish disk cache.
{
    var store = new KindStore();
    var csFiles = Enumerable.Range(0, index.FileCount).Where(f => index.FileName(f).EndsWith(".cs", StringComparison.OrdinalIgnoreCase)).ToList();
    var scan = Stopwatch.StartNew();
    var byKind = new System.Collections.Generic.Dictionary<CodeKind, int>();
    foreach (var f in csFiles)
    {
        var kind = KindStore.ScanFile(index.FilePath(f));
        byKind[kind] = byKind.TryGetValue(kind, out var c) ? c + 1 : 1;
    }
    scan.Stop();
    Console.WriteLine();
    Console.WriteLine($"Kind scan:    {csFiles.Count:N0} .cs files in {scan.ElapsedMilliseconds:N0} ms ({(csFiles.Count == 0 ? 0 : scan.Elapsed.TotalMilliseconds / csFiles.Count):F2} ms/file, one thread)");
    Console.WriteLine("              " + string.Join(", ", byKind.OrderByDescending(kv => kv.Value).Select(kv => kv.Key + " " + kv.Value)));

    // Same pass again with the files now in the OS cache: what is left is the scanner's own CPU cost.
    var warm = Stopwatch.StartNew();
    foreach (var f in csFiles) KindStore.ScanFile(index.FilePath(f));
    warm.Stop();
    Console.WriteLine($"              second pass (files cached by the OS): {warm.ElapsedMilliseconds:N0} ms ({(csFiles.Count == 0 ? 0 : warm.Elapsed.TotalMilliseconds / csFiles.Count):F3} ms/file)");
}

var search = new SearchService();
var queries = new[] { "c", "cs", "contr", "customer", "custsvc", "index.cshtml", "views/home", "svc", "zzzqq" };
// Warm up the JIT, then time each query repeatedly.
foreach (var q in queries) search.Search(index, q);
Console.WriteLine();
Console.WriteLine("Query            hits   median ms   p95 ms");
foreach (var q in queries)
{
    var times = new double[40];
    var hits = 0;
    for (var i = 0; i < times.Length; i++)
    {
        var t = Stopwatch.StartNew();
        hits = search.Search(index, q).Count;
        t.Stop();
        times[i] = t.Elapsed.TotalMilliseconds;
    }
    Array.Sort(times);
    Console.WriteLine($"{q,-16} {hits,5}   {times[times.Length / 2],9:F2}   {times[(int)(times.Length * 0.95)],6:F2}");
}

// Scale check: the plan's target is p95 < 15 ms at 100,000 entries. Repeat the index 4x if it is smaller.
if (index.FileCount > 0 && index.FileCount < 100_000)
{
    var factor = (int)Math.Ceiling(100_000.0 / index.FileCount);
    var big = new IndexBuilder().Build(Enumerable.Repeat(roots[0], factor));
    var t = new double[20];
    search.Search(big, "customer");
    for (var i = 0; i < t.Length; i++)
    {
        var s = Stopwatch.StartNew();
        search.Search(big, "customer");
        s.Stop();
        t[i] = s.Elapsed.TotalMilliseconds;
    }
    Array.Sort(t);
    Console.WriteLine();
    Console.WriteLine($"Scale check: {big.FileCount:N0} files, query 'customer': median {t[t.Length / 2]:F2} ms, p95 {t[(int)(t.Length * 0.95)]:F2} ms");
}
