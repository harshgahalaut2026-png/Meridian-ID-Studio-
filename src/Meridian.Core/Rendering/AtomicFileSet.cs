namespace Meridian.Core.Rendering;

/// <summary>
/// Writes the files of one card (for example front and back) so that either all of them are replaced or none is. Every file is
/// produced as a temporary file first; existing files are set aside while the new ones are moved in and restored if anything fails.
/// </summary>
internal static class AtomicFileSet
{
    public static async Task WriteAsync(IReadOnlyList<string> paths, Func<int, Task<byte[]>> produce, bool overwrite, CancellationToken ct, Action<string>? onTemp = null)
    {
        var tag = "." + Guid.NewGuid().ToString("N")[..8];
        var temps = paths.Select(p => p + tag + ".part").ToList();
        var backups = paths.Select(p => p + tag + ".bak").ToList();
        var backedUp = new bool[paths.Count];
        var moved = new bool[paths.Count];
        try
        {
            for (var i = 0; i < paths.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var bytes = await produce(i).ConfigureAwait(true);
                onTemp?.Invoke(temps[i]);
                await File.WriteAllBytesAsync(temps[i], bytes, ct).ConfigureAwait(true);
            }

            try
            {
                for (var i = 0; i < paths.Count; i++)
                {
                    if (overwrite && File.Exists(paths[i]))
                    {
                        File.Move(paths[i], backups[i]);
                        backedUp[i] = true;
                    }
                    File.Move(temps[i], paths[i]);
                    moved[i] = true;
                }
            }
            catch
            {
                for (var i = 0; i < paths.Count; i++)
                {
                    if (moved[i]) TryDelete(paths[i]);
                    if (backedUp[i]) TryRestore(backups[i], paths[i]);
                    backedUp[i] = false;   // never delete a backup that could not be restored: it is the only copy
                }
                throw;
            }

            for (var i = 0; i < paths.Count; i++)
                if (backedUp[i]) TryDelete(backups[i]);
        }
        finally
        {
            foreach (var temp in temps) TryDelete(temp);
        }
    }

    private static void TryRestore(string backup, string path)
    {
        try { File.Move(backup, path, overwrite: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
