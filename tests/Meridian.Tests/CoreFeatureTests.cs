using Meridian.Core.Barcode;
using Meridian.Core.Imaging;
using Meridian.Core.Models;
using Meridian.Core.Spreadsheet;
using Xunit;

namespace Meridian.Tests;

public class ImageMathTests
{
    [Fact] public void No_bounds_keeps_size() => Assert.Equal((800, 600), ImageMath.ComputeTargetSize(800, 600, null, null, true));
    [Fact] public void Width_only_keeps_aspect() => Assert.Equal((400, 300), ImageMath.ComputeTargetSize(800, 600, 400, null, true));
    [Fact] public void Height_only_keeps_aspect() => Assert.Equal((400, 300), ImageMath.ComputeTargetSize(800, 600, null, 300, true));
    [Fact] public void Both_bounds_fit_inside() => Assert.Equal((200, 150), ImageMath.ComputeTargetSize(800, 600, 200, 200, true));
    [Fact] public void Without_aspect_uses_exact_values() => Assert.Equal((200, 200), ImageMath.ComputeTargetSize(800, 600, 200, 200, false));
    [Fact] public void Oversize_is_rejected() => Assert.Throws<ArgumentException>(() => ImageMath.ComputeTargetSize(100, 100, 20000, null, true));
    [Fact] public void Non_positive_is_rejected() => Assert.Throws<ArgumentException>(() => ImageMath.ComputeTargetSize(100, 100, 0, null, true));

    [Theory]
    [InlineData(0, 0)] [InlineData(90, 90)] [InlineData(-90, 270)] [InlineData(450, 90)]
    public void Rotation_normalises(int input, int expected) => Assert.Equal(expected, ImageMath.NormalizeRotation(input));

    [Fact] public void Odd_rotation_is_rejected() => Assert.Throws<ArgumentException>(() => ImageMath.NormalizeRotation(45));
}

public class BarcodeServiceTests
{
    private readonly ZXingBarcodeService _svc = new();

    [Fact]
    public void Qr_round_trips_unicode_text()
    {
        var image = _svc.Generate(new BarcodeRequest("Meridian ✓ 12345", BarcodeSymbology.Qr, 300, 300));
        var result = _svc.Decode(image);
        Assert.NotNull(result);
        Assert.Equal("Meridian ✓ 12345", result!.Text);
        Assert.Equal("QR_CODE", result.Format);
    }

    [Fact]
    public void Code128_round_trips()
    {
        var image = _svc.Generate(new BarcodeRequest("ABC-123456", BarcodeSymbology.Code128, 400, 120));
        Assert.Equal("ABC-123456", _svc.Decode(image)?.Text);
    }

    [Fact]
    public void Ean13_round_trips()
    {
        var image = _svc.Generate(new BarcodeRequest("5901234123457", BarcodeSymbology.Ean13, 400, 120));
        Assert.Equal("5901234123457", _svc.Decode(image)?.Text);
    }

    [Fact]
    public void Invalid_ean_throws_friendly_exception() =>
        Assert.Throws<BarcodeException>(() => _svc.Generate(new BarcodeRequest("not digits", BarcodeSymbology.Ean13, 300, 100)));

    [Fact]
    public void Empty_text_and_bad_size_are_rejected()
    {
        Assert.Throws<BarcodeException>(() => _svc.Generate(new BarcodeRequest("", BarcodeSymbology.Qr, 200, 200)));
        Assert.Throws<BarcodeException>(() => _svc.Generate(new BarcodeRequest("x", BarcodeSymbology.Qr, 5, 200)));
    }

    [Fact]
    public void Blank_image_decodes_to_null()
    {
        var blank = new RawImage(64, 64, Enumerable.Repeat((byte)255, 64 * 64 * 4).ToArray());
        Assert.Null(_svc.Decode(blank));
    }
}

public class SpreadsheetTests
{
    private readonly SpreadsheetService _svc = new();

    [Fact]
    public void Header_normalizer_fills_blanks_and_dedupes() =>
        Assert.Equal(new[] { "Name", "Column 2", "name (2)" }, HeaderNormalizer.Normalize(new[] { "Name", "", "name" }));

    [Fact]
    public async Task Csv_import_handles_quotes_blank_rows_and_ragged_lines()
    {
        using var dir = new TempDir();
        var path = dir.File("in.csv");
        await File.WriteAllTextAsync(path, "Name,Note,Qty\r\nAnn,\"Hello, world\",3\r\n\r\nBob,\"say \"\"hi\"\"\"\r\n");
        var data = await _svc.ImportAsync(path);
        Assert.Equal(new[] { "Name", "Note", "Qty" }, data.Columns);
        Assert.Equal(2, data.Rows.Count);
        Assert.Equal("Hello, world", data.Rows[0][1]);
        Assert.Equal("say \"hi\"", data.Rows[1][1]);
        Assert.Equal("", data.Rows[1][2]);
    }

    [Fact]
    public async Task Csv_import_preserves_leading_zeros_and_long_numbers_exactly()
    {
        using var dir = new TempDir();
        var path = dir.File("ids.csv");
        await File.WriteAllTextAsync(path, "Code,Ean\n007,5901234123457\n0001,12345678901234567890\n");
        var data = await _svc.ImportAsync(path);
        Assert.Equal("007", data.Rows[0][0]);
        Assert.Equal("5901234123457", data.Rows[0][1]);
        Assert.Equal("12345678901234567890", data.Rows[1][1]);
    }

    [Fact]
    public async Task Csv_import_detects_semicolons_bom_and_embedded_newlines()
    {
        using var dir = new TempDir();
        var path = dir.File("semi.csv");
        await File.WriteAllTextAsync(path, "A;B\r\n1;\"line1\r\nline2\"\r\n", new System.Text.UTF8Encoding(true));
        var data = await _svc.ImportAsync(path);
        Assert.Equal(new[] { "A", "B" }, data.Columns);
        Assert.Single(data.Rows);
        Assert.Equal("line1\r\nline2", data.Rows[0][1]);
    }

    [Fact]
    public void Csv_parser_handles_quotes_and_trailing_line_without_newline()
    {
        var rows = CsvParser.Parse("a,\"b,c\",\"d\"\"e\"\nx,y,z", ',');
        Assert.Equal(2, rows.Count);
        Assert.Equal(new[] { "a", "b,c", "d\"e" }, rows[0]);
        Assert.Equal(new[] { "x", "y", "z" }, rows[1]);
    }

    [Fact]
    public async Task Xlsx_export_then_import_round_trips()
    {
        using var dir = new TempDir();
        var path = dir.File("out.xlsx");
        var table = new TabularData(new[] { "Id", "Text" }, new List<string[]> { new[] { "1", "alpha" }, new[] { "2", "=SUM(A1)" } });
        await _svc.ExportAsync(table, path);
        var back = await _svc.ImportAsync(path);
        Assert.Equal(table.Columns, back.Columns);
        Assert.Equal("alpha", back.Rows[0][1]);
        Assert.Equal("=SUM(A1)", back.Rows[1][1]); // stays text, not a formula
    }

    [Fact]
    public async Task Csv_export_quotes_and_neutralises_formulas()
    {
        using var dir = new TempDir();
        var path = dir.File("out.csv");
        var table = new TabularData(new[] { "A", "B" }, new List<string[]> { new[] { "x,y", "=cmd" }, new[] { "-5", "-abc" } });
        await _svc.ExportAsync(table, path);
        var text = await File.ReadAllTextAsync(path);
        Assert.Contains("\"x,y\",'=cmd", text);
        Assert.Contains("-5,'-abc", text);
    }

    [Fact]
    public async Task Unsupported_extension_and_empty_file_fail_clearly()
    {
        using var dir = new TempDir();
        var txt = dir.File("a.txt"); await File.WriteAllTextAsync(txt, "x");
        await Assert.ThrowsAsync<NotSupportedException>(() => _svc.ImportAsync(txt));
        var empty = dir.File("e.csv"); await File.WriteAllTextAsync(empty, "");
        await Assert.ThrowsAsync<InvalidDataException>(() => _svc.ImportAsync(empty));
    }
}
