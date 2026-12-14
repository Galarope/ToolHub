using System.IO.Enumeration;
using System.IO.Hashing;

namespace ToolHub.Features.Duplicates;

public sealed record FileEntry(string Path, long Size, DateTime Modified);

public sealed class DuplicateGroup
{
    public required long Size { get; init; }
    public required List<FileEntry> Files { get; init; }
    public long Wasted => Size * (Files.Count - 1);
}

public sealed record ScanProgress(string Phase, long Files, long Done, long Total, string Current);

/// <summary>
/// Recherche de doublons en trois passes : regroupement par taille, empreinte des premiers et derniers Ko,
/// puis empreinte complète (XxHash128) des seuls candidats restants.
/// </summary>
public sealed class DuplicateFinder
{
    private const int PartialBytes = 64 * 1024;

    public long MinSize { get; init; } = 1024 * 1024;
    public bool SkipSystemFolders { get; init; } = true;
    public bool SkipAppData { get; init; } = true;

    // Fichiers cloud « à la demande » (OneDrive, etc.) : les lire déclencherait leur téléchargement.
    private const FileAttributes CloudPlaceholder = (FileAttributes)0x00400000 | (FileAttributes)0x00040000;

    private static readonly string[] SystemNames =
        ["Windows", "Program Files", "Program Files (x86)", "ProgramData", "$Recycle.Bin", "System Volume Information", "Recovery",
         "$WinREAgent", "Windows.old", "$Windows.~BT", "$Windows.~WS", "PerfLogs", "Config.Msi", "$SysReset", "MSOCache", "OneDriveTemp"];

    public async Task<List<DuplicateGroup>> FindAsync(IEnumerable<string> roots, IProgress<ScanProgress> progress, CancellationToken ct)
    {
        return await Task.Run(() =>
        {
            // 1. Inventaire par taille
            var bySize = new Dictionary<long, List<FileEntry>>();
            long count = 0;
            foreach (var root in roots)
            {
                foreach (var f in Enumerate(root, ct))
                {
                    if (!bySize.TryGetValue(f.Size, out var l)) bySize[f.Size] = l = new List<FileEntry>(2);
                    l.Add(f);
                    if (++count % 2000 == 0) progress.Report(new ScanProgress("Inventaire des fichiers", count, 0, 0, Path.GetDirectoryName(f.Path) ?? ""));
                }
            }
            var candidates = bySize.Values.Where(l => l.Count > 1).ToList();
            bySize.Clear();

            // 2. Empreinte partielle, 3. empreinte complète
            long total = candidates.Sum(l => (long)l.Count), done = 0;
            var groups = new List<DuplicateGroup>();
            var gate = new object();
            Parallel.ForEach(candidates, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct }, list =>
            {
                var size = list[0].Size;
                var partial = Bucket(list, f => Hash(f.Path, partialOnly: size > PartialBytes * 2, ct));
                foreach (var p in partial.Where(p => p.Count > 1))
                {
                    var full = size > PartialBytes * 2 ? Bucket(p, f => Hash(f.Path, partialOnly: false, ct)) : [p];
                    foreach (var g in full.Where(g => g.Count > 1))
                        lock (gate) groups.Add(new DuplicateGroup { Size = size, Files = g.OrderBy(f => f.Modified).ToList() });
                }
                long d = Interlocked.Add(ref done, list.Count);
                progress.Report(new ScanProgress("Comparaison du contenu", count, d, total, list[0].Path));
            });
            return groups.OrderByDescending(g => g.Wasted).ToList();
        }, ct);
    }

    private static List<List<FileEntry>> Bucket(List<FileEntry> files, Func<FileEntry, UInt128?> hasher)
    {
        var map = new Dictionary<UInt128, List<FileEntry>>();
        foreach (var f in files)
        {
            var h = hasher(f);
            if (h is null) continue;
            if (!map.TryGetValue(h.Value, out var l)) map[h.Value] = l = [];
            l.Add(f);
        }
        return map.Values.ToList();
    }

    private static UInt128? Hash(string path, bool partialOnly, CancellationToken ct)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
            var h = new XxHash128();
            var buf = new byte[1 << 20];
            if (partialOnly)
            {
                int n = fs.ReadAtLeast(buf.AsSpan(0, PartialBytes), PartialBytes, false);
                h.Append(buf.AsSpan(0, n));
                fs.Seek(-PartialBytes, SeekOrigin.End);
                n = fs.ReadAtLeast(buf.AsSpan(0, PartialBytes), PartialBytes, false);
                h.Append(buf.AsSpan(0, n));
            }
            else
            {
                int n;
                while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    h.Append(buf.AsSpan(0, n));
                }
            }
            return h.GetCurrentHashAsUInt128();
        }
        catch (OperationCanceledException) { throw; }
        catch { return null; }
    }

    private IEnumerable<FileEntry> Enumerate(string root, CancellationToken ct)
    {
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = true, ReturnSpecialDirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.Offline | CloudPlaceholder,
        };
        long min = MinSize;
        bool skipSys = SkipSystemFolders, skipApp = SkipAppData;
        var e = new FileSystemEnumerable<FileEntry>(root,
            (ref FileSystemEntry x) => new FileEntry(x.ToFullPath(), x.Length, x.LastWriteTimeUtc.LocalDateTime), opts)
        {
            ShouldIncludePredicate = (ref FileSystemEntry x) => !x.IsDirectory && x.Length >= min,
            ShouldRecursePredicate = (ref FileSystemEntry x) =>
            {
                ct.ThrowIfCancellationRequested();
                var name = x.FileName;
                if (skipSys && x.Directory.Length <= 3) foreach (var s in SystemNames) if (name.Equals(s, StringComparison.OrdinalIgnoreCase)) return false;
                if (skipApp && name.Equals("AppData", StringComparison.OrdinalIgnoreCase)) return false;
                if (name.Equals("node_modules", StringComparison.OrdinalIgnoreCase) || name.Equals(".git", StringComparison.OrdinalIgnoreCase)) return false;
                return true;
            },
        };
        return e;
    }
}
