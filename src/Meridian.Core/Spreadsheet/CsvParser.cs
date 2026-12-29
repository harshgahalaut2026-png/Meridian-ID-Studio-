using System.Text;

namespace Meridian.Core.Spreadsheet;

/// <summary>Small RFC 4180 style CSV parser: quoted fields, doubled quotes, embedded newlines, CRLF/LF/CR.</summary>
public static class CsvParser
{
    /// <summary>Parses CSV text. Exceeding a limit throws <see cref="InvalidDataException"/> instead of exhausting memory.</summary>
    public static List<string[]> Parse(string text, char delimiter, int maxRows = int.MaxValue, int maxColumns = int.MaxValue, long maxCells = long.MaxValue)
    {
        long cells = 0;
        void AddRow(List<string[]> target, List<string> source)
        {
            if (target.Count >= maxRows) throw new InvalidDataException($"The file has more than {maxRows - 1:N0} records.");
            cells += source.Count;
            if (cells > maxCells) throw new InvalidDataException($"The file has more than {maxCells:N0} cells. Split it into smaller files.");
            target.Add(source.ToArray());
        }
        void AddField(List<string> target, StringBuilder value)
        {
            if (target.Count >= maxColumns) throw new InvalidDataException($"The file has more than {maxColumns:N0} columns.");
            target.Add(value.ToString());
        }

        var rows = new List<string[]>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                    else inQuotes = false;
                }
                else field.Append(c);
            }
            else if (c == '"' && field.Length == 0) inQuotes = true;
            else if (c == delimiter) { AddField(row, field); field.Clear(); }
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                AddField(row, field); field.Clear();
                AddRow(rows, row); row.Clear();
            }
            else field.Append(c);
        }

        if (field.Length > 0 || row.Count > 0)
        {
            AddField(row, field);
            AddRow(rows, row);
        }
        return rows;
    }

    /// <summary>Picks comma, semicolon or tab by counting them (outside quotes) in the first line.</summary>
    public static char DetectDelimiter(string text)
    {
        int comma = 0, semicolon = 0, tab = 0;
        var inQuotes = false;
        foreach (var c in text.Take(4096))
        {
            if (c == '"') inQuotes = !inQuotes;
            else if (!inQuotes)
            {
                if (c is '\r' or '\n') break;
                if (c == ',') comma++;
                else if (c == ';') semicolon++;
                else if (c == '\t') tab++;
            }
        }
        if (semicolon > comma && semicolon >= tab) return ';';
        if (tab > comma && tab > semicolon) return '\t';
        return ',';
    }
}
