using System.Globalization;
using System.Text;
using ExcelDataReader;
using Meridian.Core.Models;
using Meridian.Core.Spreadsheet;

namespace Meridian.Core.Records;

public sealed record SheetInfo(int Index, string Name, int RowCount);

/// <summary>Reads a chosen worksheet. CSV files have exactly one "sheet".</summary>
public static class WorkbookReader
{
    static WorkbookReader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static IReadOnlyList<SheetInfo> ListSheets(string path)
    {
        var ext = Extension(path);
        if (ext == ".csv") return new[] { new SheetInfo(0, "CSV data", -1) };

        ImportLimits.CheckFile(path);
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = ExcelReaderFactory.CreateReader(stream);
        var sheets = new List<SheetInfo>();
        var index = 0;
        do
        {
            sheets.Add(new SheetInfo(index++, reader.Name, reader.RowCount));
        } while (reader.NextResult());
        return sheets;
    }

    public static TabularData ReadSheet(string path, int sheetIndex = 0, CancellationToken ct = default)
    {
        if (sheetIndex < 0) throw new ArgumentOutOfRangeException(nameof(sheetIndex));
        var ext = Extension(path);
        ImportLimits.CheckFile(path);
        var raw = ext == ".csv"
            ? (sheetIndex == 0 ? ReadCsv(path, ct) : throw new ArgumentOutOfRangeException(nameof(sheetIndex), "CSV files have only one sheet."))
            : ReadExcel(path, sheetIndex, ct);
        return TableBuilder.Build(raw);
    }

    private static string Extension(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".xlsx" or ".xls" or ".csv"))
            throw new NotSupportedException($"Unsupported file type '{ext}'. Use .xlsx, .xls or .csv.");
        return ext;
    }

    private static List<string[]> ReadCsv(string path, CancellationToken ct)
    {
        var text = CsvText.Read(path);
        ct.ThrowIfCancellationRequested();
        return CsvParser.Parse(text, CsvParser.DetectDelimiter(text), SpreadsheetService.MaxRows + 1, ImportLimits.MaxColumns, ImportLimits.MaxCells);
    }

    private static List<string[]> ReadExcel(string path, int sheetIndex, CancellationToken ct)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = ExcelReaderFactory.CreateReader(stream);
        for (var i = 0; i < sheetIndex; i++)
            if (!reader.NextResult()) throw new ArgumentOutOfRangeException(nameof(sheetIndex), $"The workbook has only {i + 1} sheet(s).");

        var raw = new List<string[]>();
        long cells = 0;
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (raw.Count > SpreadsheetService.MaxRows) throw new InvalidDataException($"The sheet exceeds the {SpreadsheetService.MaxRows:N0} row limit.");
            ImportLimits.CheckRowShape(reader.FieldCount, ref cells);
            var row = new string[reader.FieldCount];
            for (var c = 0; c < row.Length; c++) row[c] = TableBuilder.FormatCell(reader.GetValue(c));
            raw.Add(row);
        }
        return raw;
    }
}

/// <summary>Shared table-building rules (same behaviour as SpreadsheetService: blank rows dropped, headers normalised, rows padded).</summary>
internal static class TableBuilder
{
    public static TabularData Build(List<string[]> all)
    {
        var raw = all.Where(r => !r.All(string.IsNullOrWhiteSpace)).ToList();
        if (raw.Count == 0) throw new InvalidDataException("The sheet contains no data.");
        var width = raw.Max(r => r.Length);
        if ((long)width * raw.Count > ImportLimits.MaxCells)
            throw new InvalidDataException($"The sheet has more than {ImportLimits.MaxCells:N0} cells. Split it into smaller files.");
        var columns = HeaderNormalizer.Normalize(Pad(raw[0], width));
        return new TabularData(columns, raw.Skip(1).Select(r => Pad(r, width)).ToList());
    }

    private static string[] Pad(string[] row, int width)
    {
        if (row.Length == width) return row;
        var padded = new string[width];
        for (var i = 0; i < width; i++) padded[i] = i < row.Length ? row[i] : string.Empty;
        return padded;
    }

    public static string FormatCell(object? value) => value switch
    {
        null => string.Empty,
        DateTime dt => dt.TimeOfDay == TimeSpan.Zero
            ? dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        bool b => b ? "TRUE" : "FALSE",
        double d => d == Math.Floor(d) && Math.Abs(d) < 1e15 ? ((long)d).ToString(CultureInfo.InvariantCulture) : d.ToString("R", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty
    };
}
