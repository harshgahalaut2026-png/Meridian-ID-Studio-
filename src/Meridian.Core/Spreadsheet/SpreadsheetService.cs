using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using ExcelDataReader;
using Meridian.Core.Abstractions;
using Meridian.Core.Models;

namespace Meridian.Core.Spreadsheet;

public static class HeaderNormalizer
{
    /// <summary>Blank headers become "Column N"; duplicates get " (2)", " (3)" suffixes.</summary>
    public static List<string> Normalize(IEnumerable<string?> raw)
    {
        var result = new List<string>();
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var i = 0;
        foreach (var item in raw)
        {
            i++;
            var name = string.IsNullOrWhiteSpace(item) ? $"Column {i}" : item.Trim();
            if (seen.TryGetValue(name, out var n))
            {
                seen[name] = n + 1;
                name = $"{name} ({n + 1})";
            }
            else seen[name] = 1;
            // A generated suffix can collide with a real header ("A", "A", "A (2)"); a duplicate would silently hide a column's values.
            var candidate = name;
            for (var k = 2; !used.Add(candidate); k++) candidate = $"{name} ({k})";
            result.Add(candidate);
        }
        return result;
    }
}

public sealed class SpreadsheetService : ISpreadsheetService
{
    public const int MaxRows = 500_000;

    static SpreadsheetService() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public Task<TabularData> ImportAsync(string path, CancellationToken ct = default) =>
        Task.Run(() => Import(path, ct), ct);

    public Task ExportAsync(TabularData data, string path, CancellationToken ct = default) =>
        Task.Run(() => Export(data, path, ct), ct);

    private static TabularData Import(string path, CancellationToken ct)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".xlsx" or ".xls" or ".csv"))
            throw new NotSupportedException($"Unsupported file type '{ext}'. Use .xlsx, .xls or .csv.");

        ImportLimits.CheckFile(path);
        var raw = ext == ".csv" ? ReadCsv(path, ct) : ReadExcel(path, ct);
        return Build(raw);
    }

    // CSV is parsed by our own parser so every value stays exactly as written (e.g. "007" keeps its zeros).
    private static List<string[]> ReadCsv(string path, CancellationToken ct)
    {
        var text = CsvText.Read(path);
        ct.ThrowIfCancellationRequested();
        return CsvParser.Parse(text, CsvParser.DetectDelimiter(text), MaxRows + 1, ImportLimits.MaxColumns, ImportLimits.MaxCells);
    }

    private static List<string[]> ReadExcel(string path, CancellationToken ct)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = ExcelReaderFactory.CreateReader(stream);
        var raw = new List<string[]>();
        long cells = 0;
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (raw.Count > MaxRows) throw new InvalidDataException($"File exceeds the {MaxRows:N0} row limit.");
            ImportLimits.CheckRowShape(reader.FieldCount, ref cells);
            var row = new string[reader.FieldCount];
            for (var i = 0; i < row.Length; i++) row[i] = FormatCell(reader.GetValue(i));
            raw.Add(row);
        }
        return raw;
    }

    private static TabularData Build(List<string[]> all)
    {
        var raw = all.Where(r => !r.All(string.IsNullOrWhiteSpace)).ToList();
        if (raw.Count == 0) throw new InvalidDataException("The file contains no data.");
        if (raw.Count - 1 > MaxRows) throw new InvalidDataException($"File exceeds the {MaxRows:N0} row limit.");

        var width = raw.Max(r => r.Length);
        if ((long)width * raw.Count > ImportLimits.MaxCells)
            throw new InvalidDataException($"The file has more than {ImportLimits.MaxCells:N0} cells. Split it into smaller files.");
        var columns = HeaderNormalizer.Normalize(Pad(raw[0], width));
        var rows = raw.Skip(1).Select(r => Pad(r, width)).ToList();
        return new TabularData(columns, rows);
    }

    private static string[] Pad(string[] row, int width)
    {
        if (row.Length == width) return row;
        var padded = new string[width];
        for (var i = 0; i < width; i++) padded[i] = i < row.Length ? row[i] : string.Empty;
        return padded;
    }

    private static string FormatCell(object? value) => value switch
    {
        null => string.Empty,
        DateTime dt => dt.TimeOfDay == TimeSpan.Zero
            ? dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        bool b => b ? "TRUE" : "FALSE",
        double d => FormatDouble(d),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty
    };

    private static string FormatDouble(double d)
    {
        // Whole numbers print without exponent (barcodes/IDs); others use the shortest round-trip form.
        if (d == Math.Floor(d) && Math.Abs(d) < 1e15) return ((long)d).ToString(CultureInfo.InvariantCulture);
        return d.ToString("R", CultureInfo.InvariantCulture);
    }

    private static void Export(TabularData data, string path, CancellationToken ct)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        switch (ext)
        {
            case ".xlsx": ExportXlsx(data, path, ct); break;
            case ".csv": ExportCsv(data, path, ct); break;
            default: throw new NotSupportedException($"Unsupported export type '{ext}'. Use .xlsx or .csv.");
        }
    }

    private static void ExportXlsx(TabularData data, string path, CancellationToken ct)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("Data");
        for (var c = 0; c < data.Columns.Count; c++)
        {
            var cell = ws.Cell(1, c + 1);
            cell.Value = data.Columns[c];
            cell.Style.Font.Bold = true;
        }
        for (var r = 0; r < data.Rows.Count; r++)
        {
            ct.ThrowIfCancellationRequested();
            var row = data.Rows[r];
            for (var c = 0; c < row.Length; c++) ws.Cell(r + 2, c + 1).Value = row[c];
        }
        ws.SheetView.FreezeRows(1);
        ws.Columns().AdjustToContents(1, Math.Min(data.Rows.Count + 1, 500));
        wb.SaveAs(path);
    }

    private static void ExportCsv(TabularData data, string path, CancellationToken ct)
    {
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true)) { NewLine = "\r\n" };
        writer.WriteLine(string.Join(",", data.Columns.Select(CsvEscape)));
        foreach (var row in data.Rows)
        {
            ct.ThrowIfCancellationRequested();
            writer.WriteLine(string.Join(",", row.Select(CsvEscape)));
        }
    }

    /// <summary>Quotes as needed and neutralises spreadsheet-formula injection (=, +, @, -text).</summary>
    public static string CsvEscape(string? value)
    {
        var v = value ?? string.Empty;
        if (v.Length > 0)
        {
            var first = v[0];
            var risky = first is '=' or '+' or '@' or '\t' or '\r'
                        || (first == '-' && v.Length > 1 && !char.IsDigit(v[1]) && v[1] != '.');
            if (risky) v = "'" + v;
        }
        return v.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0
            ? "\"" + v.Replace("\"", "\"\"") + "\""
            : v;
    }
}
