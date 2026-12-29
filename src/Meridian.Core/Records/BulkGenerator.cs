using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Meridian.Core.Design;
using Meridian.Core.Models;
using Meridian.Core.Projects;

namespace Meridian.Core.Records;

public sealed record BulkRequest(
    CardDesign Design, ColumnMapping Mapping, TabularData Table, IReadOnlyList<int> RecordIndices,
    string? ImageBaseDirectory = null, bool SkipRecordsWithErrors = true);

public sealed record BulkFailure(int RecordIndex, string Reason);

public sealed record BulkProgress(int Done, int Total, int Failed, int CurrentRecord);

public sealed record BulkReport(
    int Total, int Succeeded, int Resumed, IReadOnlyList<BulkFailure> Failed, IReadOnlyList<int> Skipped, bool Cancelled)
{
    public bool IsComplete => !Cancelled && Failed.Count == 0 && Skipped.Count == 0;
}

/// <summary>Receives each finished card (the WPF renderer that writes images/PDF pages plugs in here).</summary>
public interface ICardSink
{
    Task WriteAsync(BoundCard card, CancellationToken ct);

    /// <summary>False when an interrupted run cannot be continued (for example one combined PDF): no resume journal is used then.</summary>
    bool SupportsResume => true;

    /// <summary>Everything about the sink that changes what is produced for a record (folder, format, resolution, file name ...).</summary>
    string DescribeOutput(int recordIndex) => string.Empty;
}

/// <summary>
/// Generates cards for the selected records one by one. Problems with one record never stop the run; they are reported.
/// Progress is journaled to disk so an interrupted run resumes where it stopped instead of starting over.
/// </summary>
public sealed class BulkGenerator
{
    private const int FlushEvery = 25;

    internal sealed record Journal(int Version, string Signature, List<int> Completed);

    public async Task<BulkReport> RunAsync(
        BulkRequest request, ICardSink sink, string? journalPath = null, IProgress<BulkProgress>? progress = null, CancellationToken ct = default)
    {
        if (!sink.SupportsResume) journalPath = null;
        var signature = Signature(request, sink);
        var completed = ReadJournal(journalPath, signature);
        var failed = new List<BulkFailure>();
        var skipped = new List<int>();
        int done = 0, resumed = 0, succeeded = 0, sinceFlush = 0;
        var cancelled = false;
        var total = request.RecordIndices.Count;

        try
        {
            foreach (var index in request.RecordIndices)
            {
                ct.ThrowIfCancellationRequested();

                if (completed.Contains(index))
                {
                    resumed++;
                }
                else
                {
                    try
                    {
                        var record = RecordBinder.GetRecord(request.Table, index);
                        var card = RecordBinder.Bind(request.Design, request.Mapping, record, request.ImageBaseDirectory);
                        if (request.SkipRecordsWithErrors && card.Issues.Count > 0)
                        {
                            skipped.Add(index);
                        }
                        else
                        {
                            await sink.WriteAsync(card, ct);
                            completed.Add(index);
                            succeeded++;
                            sinceFlush++;
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        failed.Add(new BulkFailure(index, ex.Message));
                    }
                }

                done++;
                progress?.Report(new BulkProgress(done, total, failed.Count, index));
                if (sinceFlush >= FlushEvery)
                {
                    WriteJournal(journalPath, signature, completed);
                    sinceFlush = 0;
                }
            }
        }
        catch (OperationCanceledException)
        {
            cancelled = true;
        }
        finally
        {
            WriteJournal(journalPath, signature, completed);
        }

        var report = new BulkReport(total, succeeded + resumed, resumed, failed, skipped, cancelled);
        if (report.IsComplete && journalPath is not null) TryDelete(journalPath);   // nothing left to resume
        return report;
    }

    /// <summary>Identifies a run (design, mapping, output settings and the selected records' data) so a journal is never applied to different input.</summary>
    internal static string Signature(BulkRequest request, ICardSink sink)
    {
        using var sha = SHA256.Create();
        var sb = new StringBuilder();
        sb.Append(ProjectSerializer.ToJson(new MeridianProject { Design = request.Design, CreatedUtc = default, ModifiedUtc = default }));
        foreach (var kv in request.Mapping.Map.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase)) sb.Append('\u001e').Append(kv.Key).Append('=').Append(kv.Value);
        sb.Append('\u001e').Append(request.ImageBaseDirectory ?? string.Empty);
        foreach (var column in request.Table.Columns) sb.Append('\u001f').Append(column);
        foreach (var index in request.RecordIndices)
        {
            sb.Append('\u001e').Append(index).Append('\u001f').Append(sink.DescribeOutput(index));
            if (index >= 0 && index < request.Table.Rows.Count)
                foreach (var cell in request.Table.Rows[index]) sb.Append('\u001f').Append(cell);
        }
        return Convert.ToHexString(sha.ComputeHash(Encoding.UTF8.GetBytes(sb.ToString())))[..24];
    }

    private static HashSet<int> ReadJournal(string? path, string signature)
    {
        if (path is null || !File.Exists(path)) return new HashSet<int>();
        try
        {
            var journal = JsonSerializer.Deserialize<Journal>(File.ReadAllText(path));
            if (journal is { Version: 1 } && journal.Signature == signature) return new HashSet<int>(journal.Completed);
        }
        catch (Exception ex) when (ex is JsonException or IOException) { /* unreadable journal: start fresh */ }
        return new HashSet<int>();
    }

    private static void WriteJournal(string? path, string signature, HashSet<int> completed)
    {
        if (path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new Journal(1, signature, completed.OrderBy(i => i).ToList())));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a journal problem must not abort generation */ }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
