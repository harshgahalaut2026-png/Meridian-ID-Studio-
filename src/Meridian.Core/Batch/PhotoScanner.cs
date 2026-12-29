namespace Meridian.Core.Batch;

public sealed record PhotoScan(IReadOnlyList<string> Files, IReadOnlySet<string> Unreadable, IReadOnlyList<string> SkippedFolders);

/// <summary>Lists photos off the calling thread. A folder or file that cannot be read is reported, not fatal.</summary>
public static class PhotoScanner
{
    public static Task<PhotoScan> ScanAsync(string folder, bool subfolders, IProgress<int>? progress, CancellationToken ct) =>
        Task.Run(() => Scan(folder, subfolders, progress, ct), ct).WaitAsync(ct);   // a hung network call cannot block Cancel

    private static PhotoScan Scan(string root, bool subfolders, IProgress<int>? progress, CancellationToken ct)
    {
        var files = new List<string>();
        var unreadable = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skipped = new List<string>();
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var folder = pending.Pop();
            try
            {
                foreach (var file in Directory.EnumerateFiles(folder))
                {
                    ct.ThrowIfCancellationRequested();
                    var ext = Path.GetExtension(file).ToLowerInvariant();
                    if (ext is not (".jpg" or ".jpeg" or ".png")) continue;
                    files.Add(file);
                    try { using var stream = File.OpenRead(file); if (stream.ReadByte() < 0) unreadable.Add(file); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { unreadable.Add(file); }
                    if (files.Count % 25 == 0) progress?.Report(files.Count);
                }
                if (!subfolders) continue;
                foreach (var child in Directory.EnumerateDirectories(folder))
                    if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0) pending.Push(child);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped.Add(folder); }
        }
        progress?.Report(files.Count);
        return new PhotoScan(files, unreadable, skipped);
    }
}
