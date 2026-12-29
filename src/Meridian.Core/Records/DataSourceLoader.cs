using Meridian.Core.Models;

namespace Meridian.Core.Records;

/// <summary>A spreadsheet problem with a message that is safe to show to users.</summary>
public sealed class DataSourceException : Exception
{
    public DataSourceException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <param name="Sheets">All worksheets of the file (CSV files have one).</param>
public sealed record LoadedSource(string Path, IReadOnlyList<SheetInfo> Sheets, int SheetIndex, TabularData Table)
{
    public string SheetName => SheetIndex >= 0 && SheetIndex < Sheets.Count ? Sheets[SheetIndex].Name : string.Empty;
}

/// <summary>Loads one worksheet of an XLSX, XLS or CSV file and turns every failure into a <see cref="DataSourceException"/>.</summary>
public static class DataSourceLoader
{
    public static readonly string[] SupportedExtensions = { ".xlsx", ".xls", ".csv" };

    /// <param name="sheetIndex">Zero-based sheet to read.</param>
    /// <param name="preferredSheetName">When the file still has a sheet with this name it wins over <paramref name="sheetIndex"/>.</param>
    public static LoadedSource Load(string? path, int sheetIndex = 0, string? preferredSheetName = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new DataSourceException("No file was chosen.");

        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new DataSourceException($"'{path}' is not a valid file path.", ex);
        }

        var ext = Path.GetExtension(full).ToLowerInvariant();
        if (!SupportedExtensions.Contains(ext))
            throw new DataSourceException($"'{Path.GetFileName(full)}' is not a supported file type. Use .xlsx, .xls or .csv.");
        if (!File.Exists(full))
            throw new DataSourceException($"The file was not found: {full}");

        IReadOnlyList<SheetInfo> sheets;
        try
        {
            sheets = WorkbookReader.ListSheets(full);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw Wrap(full, ex);
        }
        if (sheets.Count == 0) throw new DataSourceException($"'{Path.GetFileName(full)}' contains no worksheets.");

        var index = sheetIndex;
        if (!string.IsNullOrWhiteSpace(preferredSheetName))
        {
            var match = sheets.FirstOrDefault(s => string.Equals(s.Name, preferredSheetName, StringComparison.OrdinalIgnoreCase));
            if (match is not null) index = match.Index;
        }
        if (index < 0 || index >= sheets.Count)
            throw new DataSourceException($"Sheet number {index + 1} does not exist; the file has {sheets.Count} sheet(s).");

        try
        {
            var table = WorkbookReader.ReadSheet(full, index, ct);
            return new LoadedSource(full, sheets, index, table);
        }
        catch (InvalidDataException ex) when (ex.Message.Contains("no data", StringComparison.OrdinalIgnoreCase))
        {
            throw new DataSourceException($"The sheet '{sheets[index].Name}' contains no data. The first row must hold the column names.", ex);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw Wrap(full, ex);
        }
    }

    public static Task<LoadedSource> LoadAsync(string? path, int sheetIndex = 0, string? preferredSheetName = null, CancellationToken ct = default) =>
        Task.Run(() => Load(path, sheetIndex, preferredSheetName, ct), ct);

    private static DataSourceException Wrap(string path, Exception ex)
    {
        var name = Path.GetFileName(path);
        return ex switch
        {
            DataSourceException d => d,
            IOException => new DataSourceException($"'{name}' could not be read. Close it in other programs and try again. ({ex.Message})", ex),
            UnauthorizedAccessException => new DataSourceException($"Meridian is not allowed to read '{name}'.", ex),
            InvalidDataException => new DataSourceException($"'{name}': {ex.Message}", ex),
            _ => new DataSourceException(
                $"'{name}' could not be read as a spreadsheet. It may be damaged, password protected or not really a spreadsheet. ({ex.Message})", ex)
        };
    }
}
