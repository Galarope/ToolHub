using System.IO;
using System.Collections.Concurrent;
using System.IO.Enumeration;

namespace ToolHub.Features.DiskUsage;

public sealed class DirNode
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public DirNode? Parent { get; init; }
    public long Size;
    public long FilesSize;
    public long FileCount;
    public long TotalFiles;
    public List<DirNode> Children { get; } = [];
    /// <summary>Nœud factice regroupant les fichiers posés directement dans le dossier parent.</summary>
    public bool IsFilesBucket { get; init; }
}

public sealed record BigFile(string Path, long Size);
public sealed record ExtStat(string Extension, long Size, long Count);

public sealed class DiskScanResult
{
    public required DirNode Root { get; init; }
    public required List<BigFile> LargestFiles { get; init; }
    public required List<ExtStat> Extensions { get; init; }
    public TimeSpan Duration { get; init; }
}

/// <summary>Parcourt une arborescence (en parallèle sur les premiers niveaux) et calcule la taille de chaque dossier.</summary>
public sealed class DiskScanner
{
    private const int TopFilesCount = 200;
    private long _files, _dirs;
    private readonly ConcurrentDictionary<string, long[]> _ext = new(StringComparer.OrdinalIgnoreCase);
    private readonly PriorityQueue<BigFile, long> _top = new();
    private readonly object _topGate = new();
    private long _topThreshold;

    public long FilesScanned => Interlocked.Read(ref _files);
    public long DirsScanned => Interlocked.Read(ref _dirs);
    public string CurrentPath { get; private set; } = "";

    private static readonly EnumerationOptions Opts = new()
    {
        RecurseSubdirectories = false, IgnoreInaccessible = true, ReturnSpecialDirectories = false,
        AttributesToSkip = FileAttributes.ReparsePoint,
    };

    public async Task<DiskScanResult> ScanAsync(string root, CancellationToken ct)
    {
        var start = DateTime.Now;
        var rootNode = await Task.Run(() => Scan(root, root.TrimEnd('\\').Length == 2 ? root : Path.GetFileName(root.TrimEnd('\\')), null, 0, ct), ct);
        List<BigFile> top;
        lock (_topGate) top = _top.UnorderedItems.Select(i => i.Element).OrderByDescending(f => f.Size).ToList();
        var exts = _ext.Select(kv => new ExtStat(kv.Key, kv.Value[0], kv.Value[1])).OrderByDescending(e => e.Size).ToList();
        return new DiskScanResult { Root = rootNode, LargestFiles = top, Extensions = exts, Duration = DateTime.Now - start };
    }

    private DirNode Scan(string path, string name, DirNode? parent, int depth, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var node = new DirNode { Name = name, FullPath = path, Parent = parent };
        var subdirs = new List<string>();
        Interlocked.Increment(ref _dirs);
        if (depth < 3) CurrentPath = path;
        try
        {
            var e = new FileSystemEnumerable<(bool dir, string name, long len)>(path,
                (ref FileSystemEntry x) => (x.IsDirectory, x.FileName.ToString(), x.IsDirectory ? 0 : x.Length), Opts);
            foreach (var (isDir, n, len) in e)
            {
                if (isDir) { subdirs.Add(n); continue; }
                node.FilesSize += len;
                node.FileCount++;
                var ext = Path.GetExtension(n);
                if (ext.Length == 0 || ext.Length > 12) ext = "(sans extension)";
                var stat = _ext.GetOrAdd(ext.ToLowerInvariant(), _ => new long[2]);
                Interlocked.Add(ref stat[0], len);
                Interlocked.Increment(ref stat[1]);
                if (len > Interlocked.Read(ref _topThreshold)) AddTop(Path.Combine(path, n), len);
            }
        }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }
        Interlocked.Add(ref _files, node.FileCount);

        if (depth < 2 && subdirs.Count > 1)
        {
            var bag = new ConcurrentBag<DirNode>();
            Parallel.ForEach(subdirs, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Environment.ProcessorCount },
                d => bag.Add(Scan(Path.Combine(path, d), d, node, depth + 1, ct)));
            node.Children.AddRange(bag);
        }
        else
        {
            foreach (var d in subdirs) node.Children.Add(Scan(Path.Combine(path, d), d, node, depth + 1, ct));
        }

        node.Children.Sort((a, b) => b.Size.CompareTo(a.Size));
        node.Size = node.FilesSize + node.Children.Sum(c => c.Size);
        node.TotalFiles = node.FileCount + node.Children.Sum(c => c.TotalFiles);
        return node;
    }

    private void AddTop(string path, long size)
    {
        lock (_topGate)
        {
            if (_top.Count < TopFilesCount) _top.Enqueue(new BigFile(path, size), size);
            else if (size > _top.Peek().Size) { _top.Dequeue(); _top.Enqueue(new BigFile(path, size), size); }
            if (_top.Count >= TopFilesCount) Interlocked.Exchange(ref _topThreshold, _top.Peek().Size);
        }
    }
}
