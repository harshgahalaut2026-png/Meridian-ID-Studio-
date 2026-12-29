using System.IO.Compression;
using System.Text;

namespace Meridian.Core.Spreadsheet;

/// <summary>Bounds on spreadsheet imports, so a huge or hostile file gives a clear error instead of exhausting memory.</summary>
public static class ImportLimits
{
    public const long MaxFileBytes = 100L * 1024 * 1024;
    /// <summary>XLSX files are ZIP archives: total size of their parts once unpacked.</summary>
    public const long MaxUnpackedBytes = 600L * 1024 * 1024;
    public const int MaxColumns = 1_000;
    public const long MaxCells = 5_000_000;

    public static void CheckFile(string path) => CheckFile(path, MaxFileBytes, MaxUnpackedBytes);

    public static void CheckFile(string path, long maxFileBytes, long maxUnpackedBytes)
    {
        var info = new FileInfo(path);
        if (!info.Exists) return;   // the caller reports missing files
        if (info.Length > maxFileBytes)
            throw new InvalidDataException($"The file is larger than the {maxFileBytes / (1024 * 1024)} MB import limit.");
        if (!string.Equals(info.Extension, ".xlsx", StringComparison.OrdinalIgnoreCase)) return;

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        Span<byte> head = stackalloc byte[2];
        if (stream.Read(head) < 2 || head[0] != 'P' || head[1] != 'K') return;   // not a ZIP (for example password protected): the reader explains
        stream.Position = 0;
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        long total = 0;
        foreach (var entry in zip.Entries)
        {
            total += entry.Length;
            if (total > maxUnpackedBytes)
                throw new InvalidDataException($"The workbook unpacks to more than {maxUnpackedBytes / (1024 * 1024)} MB and was not opened.");
        }
    }

    public static void CheckRowShape(int columns, ref long cells)
    {
        if (columns > MaxColumns) throw new InvalidDataException($"The sheet has more than {MaxColumns:N0} columns.");
        cells += columns;
        if (cells > MaxCells) throw new InvalidDataException($"The sheet has more than {MaxCells:N0} cells. Split it into smaller files.");
    }
}

/// <summary>Reads CSV text: a byte-order mark wins, then strict UTF-8, then Windows-1252 (what Excel writes for "CSV" on many PCs).</summary>
public static class CsvText
{
    static CsvText() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static string Read(string path)
    {
        try { return ReadAs(path, new UTF8Encoding(false, throwOnInvalidBytes: true)); }
        catch (DecoderFallbackException) { return ReadAs(path, Encoding.GetEncoding(1252)); }
    }

    private static string ReadAs(string path, Encoding encoding)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream, encoding, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }
}
