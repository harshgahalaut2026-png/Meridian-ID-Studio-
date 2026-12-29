using Meridian.Core.Abstractions;
using ZXing;
using ZXing.Common;
using ZXing.QrCode;
using ZXing.QrCode.Internal;

namespace Meridian.Core.Barcode;

public enum BarcodeSymbology { Qr, Code128, Code39, Ean13, Ean8, UpcA, Itf, DataMatrix, Pdf417, Aztec, UpcE }

public enum QrErrorCorrection { Low, Medium, Quartile, High }

public sealed record BarcodeRequest(
    string Text, BarcodeSymbology Symbology, int Width, int Height,
    int Margin = 4, QrErrorCorrection ErrorCorrection = QrErrorCorrection.Medium);

/// <summary>Platform-neutral raster image: BGRA, 4 bytes per pixel, row-major, no padding.</summary>
public sealed record RawImage(int Width, int Height, byte[] Bgra32);

public sealed record BarcodeScanResult(string Text, string Format);

public sealed class BarcodeException : Exception
{
    public BarcodeException(string message, Exception? inner = null) : base(message, inner) { }
}

public sealed class ZXingBarcodeService : IBarcodeService
{
    public RawImage Generate(BarcodeRequest request)
    {
        if (string.IsNullOrEmpty(request.Text)) throw new BarcodeException("Enter the text or number to encode.");
        if (request.Width is < 16 or > 4096 || request.Height is < 16 or > 4096)
            throw new BarcodeException("Width and height must be between 16 and 4096 pixels.");

        EncodingOptions options = request.Symbology == BarcodeSymbology.Qr
            ? new QrCodeEncodingOptions
            {
                ErrorCorrection = MapEc(request.ErrorCorrection),
                CharacterSet = "UTF-8"
            }
            : new EncodingOptions();
        options.Width = request.Width;
        options.Height = request.Height;
        // Scanners need a quiet zone: at least 4 modules for QR and 10 for linear/other codes.
        var minMargin = request.Symbology == BarcodeSymbology.Qr ? 4 : 10;
        options.Margin = Math.Clamp(Math.Max(request.Margin, minMargin), 0, 50);

        var writer = new BarcodeWriterPixelData { Format = MapFormat(request.Symbology), Options = options };
        try
        {
            var pixels = writer.Write(request.Text);
            return new RawImage(pixels.Width, pixels.Height, pixels.Pixels);
        }
        catch (Exception ex)
        {
            throw new BarcodeException($"Cannot encode this text as {request.Symbology}: {ex.Message}", ex);
        }
    }

    public BarcodeScanResult? Decode(RawImage image)
    {
        var reader = new BarcodeReaderGeneric
        {
            AutoRotate = true,
            Options = new DecodingOptions { TryHarder = true, TryInverted = true }
        };
        var source = new RGBLuminanceSource(image.Bgra32, image.Width, image.Height, RGBLuminanceSource.BitmapFormat.BGRA32);
        var result = reader.Decode(source);
        return result is null ? null : new BarcodeScanResult(result.Text, result.BarcodeFormat.ToString());
    }

    private static BarcodeFormat MapFormat(BarcodeSymbology s) => s switch
    {
        BarcodeSymbology.Qr => BarcodeFormat.QR_CODE,
        BarcodeSymbology.Code128 => BarcodeFormat.CODE_128,
        BarcodeSymbology.Code39 => BarcodeFormat.CODE_39,
        BarcodeSymbology.Ean13 => BarcodeFormat.EAN_13,
        BarcodeSymbology.Ean8 => BarcodeFormat.EAN_8,
        BarcodeSymbology.UpcA => BarcodeFormat.UPC_A,
        BarcodeSymbology.Itf => BarcodeFormat.ITF,
        BarcodeSymbology.DataMatrix => BarcodeFormat.DATA_MATRIX,
        BarcodeSymbology.Pdf417 => BarcodeFormat.PDF_417,
        BarcodeSymbology.Aztec => BarcodeFormat.AZTEC,
        BarcodeSymbology.UpcE => BarcodeFormat.UPC_E,
        _ => throw new ArgumentOutOfRangeException(nameof(s))
    };

    private static ErrorCorrectionLevel MapEc(QrErrorCorrection ec) => ec switch
    {
        QrErrorCorrection.Low => ErrorCorrectionLevel.L,
        QrErrorCorrection.Medium => ErrorCorrectionLevel.M,
        QrErrorCorrection.Quartile => ErrorCorrectionLevel.Q,
        _ => ErrorCorrectionLevel.H
    };
}
