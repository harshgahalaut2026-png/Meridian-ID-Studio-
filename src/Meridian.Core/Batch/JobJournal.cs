using System.Text;
using System.Text.Json;

namespace Meridian.Core.Batch;

public sealed record JournalLine(string Kind, DateTime Utc, string? Text = null, int[]? Selected = null,
    OutputEntry? Output = null, int? Record = null, bool? Success = null);

/// <summary>
/// Append-only record of one job (one JSON object per line). Nothing is rewritten, so an interrupted write can only
/// damage the last line, which is skipped when reading. The file stays locked while the job runs.
/// </summary>
public sealed class JobJournal : IDisposable
{
    private FileStream? _stream;
    private int _synced;
    public string? Error { get; private set; }

    public static JobJournal Create(string? directory, string outputRoot, IReadOnlyList<int> selected)
    {
        var journal = new JobJournal();
        if (directory is null) return journal;
        try
        {
            Directory.CreateDirectory(directory);
            var name = $"{DateTime.UtcNow:yyyyMMdd-HHmmssfff}-{Guid.NewGuid().ToString("N")[..8]}.jsonl";
            journal._stream = new FileStream(Path.Combine(directory, name), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            journal.Write(new JournalLine("start", DateTime.UtcNow, outputRoot, selected.ToArray()));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { journal.Error = ex.Message; }
        return journal;
    }

    public void Temp(string path) => Write(new JournalLine("temp", DateTime.UtcNow, path));
    public void Keep(string path) => Write(new JournalLine("keep", DateTime.UtcNow, path));
    public void Record(int index, bool success) => Write(new JournalLine("record", DateTime.UtcNow, Record: index, Success: success));
    public void End(string outcome) => Write(new JournalLine("end", DateTime.UtcNow, outcome));

    /// <summary>Appends the entries added since the last call.</summary>
    public void Sync(IReadOnlyList<OutputEntry> outputs)
    {
        for (; _synced < outputs.Count; _synced++) Write(new JournalLine("output", DateTime.UtcNow, Output: outputs[_synced]));
    }

    private void Write(JournalLine line)
    {
        if (_stream is null) return;
        try
        {
            var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(line) + "\n");
            _stream.Write(bytes);
            _stream.Flush(flushToDisk: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = ex.Message;   // the job continues; the caller reports that recovery data is incomplete
            try { _stream.Dispose(); } catch (IOException) { }
            _stream = null;
        }
    }

    public void Dispose() => _stream?.Dispose();
}

public sealed record JobState(string JournalPath, string Status, string OutputRoot, IReadOnlyList<int> Selected,
    IReadOnlyDictionary<int, bool> Records, IReadOnlyList<OutputEntry> Outputs, IReadOnlyList<string> Temps, DateTime LastWriteUtc)
{
    public bool IsRunning => Status == "Running";
    public int CompletedCards => Outputs.Where(o => o.Saved && o.Type != OutputType.Report).SelectMany(o => o.RecordIds).Distinct().Count();
    public int FailedCards => Records.Count(r => !r.Value);
    public int UnprocessedCards => Math.Max(0, Selected.Count - CompletedCards - FailedCards);
}

public static class JobRecovery
{
    /// <summary>All readable jobs, newest first.</summary>
    public static IReadOnlyList<JobState> LoadAll(string directory)
    {
        if (!Directory.Exists(directory)) return Array.Empty<JobState>();
        return Directory.GetFiles(directory, "*.jsonl").OrderByDescending(f => Path.GetFileName(f), StringComparer.Ordinal)
            .Select(Read).Where(j => j is not null).Select(j => j!).ToList();
    }

    public static JobState? Read(string path)
    {
        try
        {
            var running = false;
            try { using var probe = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None); }
            catch (IOException) { running = true; }

            var lines = new List<JournalLine>();
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(stream))
                while (reader.ReadLine() is { } text)
                {
                    try { if (JsonSerializer.Deserialize<JournalLine>(text) is { } line) lines.Add(line); }
                    catch (JsonException) { }   // torn final line
                }
            var start = lines.FirstOrDefault(l => l.Kind == "start");
            if (start is null) return null;
            var kept = lines.Where(l => l.Kind == "keep").Select(l => l.Text!).ToHashSet();
            var records = new Dictionary<int, bool>();
            foreach (var l in lines.Where(l => l.Kind == "record")) records[l.Record!.Value] = l.Success == true;
            var temps = lines.Where(l => l.Kind == "temp").Select(l => l.Text!).Distinct()
                .Where(t => !kept.Contains(t) && File.Exists(t)).ToList();
            var status = lines.LastOrDefault(l => l.Kind == "end")?.Text ?? (running ? "Running" : "Interrupted");
            return new JobState(path, status, start.Text ?? string.Empty, start.Selected ?? Array.Empty<int>(), records,
                lines.Where(l => l.Output is not null).Select(l => l.Output!).ToList(), temps, lines[^1].Utc);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Deletes only temporary files this job recorded. Returns the ones that could not be deleted.</summary>
    public static IReadOnlyList<string> DeleteTemps(JobState job)
    {
        var failed = new List<string>();
        if (job.IsRunning) return failed;
        foreach (var temp in job.Temps.Where(t => t.EndsWith(".part", StringComparison.OrdinalIgnoreCase) && File.Exists(t)))
        {
            try
            {
                // a file changed after the job stopped may belong to a newer job that reused the name
                if (File.GetLastWriteTimeUtc(temp) > job.LastWriteUtc.AddMinutes(10)) { failed.Add(temp); continue; }
                File.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed.Add(temp); }
        }
        return failed;
    }
}
