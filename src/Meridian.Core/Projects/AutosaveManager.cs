using System.Text.Json;

namespace Meridian.Core.Projects;

public sealed record RecoverableProject(string SessionId, string SnapshotPath, string? OriginalPath, string Name, DateTime SavedUtc);

/// <summary>
/// Crash recovery. The app writes a snapshot of the open project every few minutes and deletes it on a clean close or save.
/// Any snapshot found at start-up therefore belongs to a session that did not end cleanly.
/// </summary>
public sealed class AutosaveManager
{
    internal sealed record Meta(string? OriginalPath, string Name, DateTime SavedUtc);

    private readonly string _directory;

    public AutosaveManager(string directory)
    {
        _directory = directory;
        Directory.CreateDirectory(directory);
    }

    public static string NewSessionId() => Guid.NewGuid().ToString("N");

    public void WriteSnapshot(string sessionId, MeridianProject project, string? originalPath)
    {
        ValidateSessionId(sessionId);
        ProjectFile.Save(project, SnapshotPath(sessionId));
        var meta = new Meta(originalPath, project.Name, DateTime.UtcNow);
        var metaPath = MetaPath(sessionId);
        var temp = metaPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(meta));
        File.Move(temp, metaPath, overwrite: true);
    }

    public IReadOnlyList<RecoverableProject> FindRecoverable()
    {
        var result = new List<RecoverableProject>();
        foreach (var metaFile in Directory.EnumerateFiles(_directory, "*.meta.json"))
        {
            var sessionId = Path.GetFileName(metaFile)[..^".meta.json".Length];
            if (!IsValidSessionId(sessionId) || !File.Exists(SnapshotPath(sessionId))) continue;
            try
            {
                var meta = JsonSerializer.Deserialize<Meta>(File.ReadAllText(metaFile));
                if (meta is not null)
                    result.Add(new RecoverableProject(sessionId, SnapshotPath(sessionId), meta.OriginalPath, meta.Name, meta.SavedUtc));
            }
            catch (Exception ex) when (ex is JsonException or IOException) { /* unreadable metadata: ignore this snapshot */ }
        }
        return result.OrderByDescending(r => r.SavedUtc).ToList();
    }

    public LoadResult Restore(RecoverableProject snapshot, string extractDirectory) =>
        ProjectFile.Load(snapshot.SnapshotPath, extractDirectory);

    public void Discard(string sessionId)
    {
        ValidateSessionId(sessionId);
        foreach (var file in new[] { SnapshotPath(sessionId), MetaPath(sessionId) })
        {
            try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private string SnapshotPath(string sessionId) => Path.Combine(_directory, sessionId + ".snapshot.meridian");
    private string MetaPath(string sessionId) => Path.Combine(_directory, sessionId + ".meta.json");

    private static bool IsValidSessionId(string id) => id.Length is > 0 and <= 64 && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');

    private static void ValidateSessionId(string id)
    {
        if (!IsValidSessionId(id)) throw new ArgumentException("Session id may only contain letters, digits and dashes.", nameof(id));
    }
}
