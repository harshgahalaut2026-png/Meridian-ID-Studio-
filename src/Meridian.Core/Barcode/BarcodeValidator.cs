using System.Text;

namespace Meridian.Core.Barcode;

/// <summary>Cheap, dependency-free checks that tell users why a value cannot be encoded, before any image is generated.</summary>
public static class BarcodeValidator
{
    /// <returns>An explanation, or null when the value can be encoded.</returns>
    public static string? Validate(BarcodeSymbology symbology, string? text)
    {
        if (string.IsNullOrEmpty(text)) return "The value is empty.";

        switch (symbology)
        {
            case BarcodeSymbology.Qr:
                return Encoding.UTF8.GetByteCount(text) > 2900 ? "Too much data for a QR code (limit about 2900 bytes)." : null;

            case BarcodeSymbology.Code128:
                if (text.Length > 80) return "Code 128 values are limited to 80 characters.";
                return text.All(c => c < 128) ? null : "Code 128 supports ASCII characters only.";

            case BarcodeSymbology.Code39:
                if (text.Length > 80) return "Code 39 values are limited to 80 characters.";
                return text.All(c => char.IsAsciiDigit(c) || (c >= 'A' && c <= 'Z') || "-. $/+%".Contains(c))
                    ? null : "Code 39 supports digits, capital letters and - . space $ / + % only.";

            case BarcodeSymbology.Ean13:
                return Gs1("EAN-13", text, 12, 13);
            case BarcodeSymbology.Ean8:
                return Gs1("EAN-8", text, 7, 8);
            case BarcodeSymbology.UpcA:
                return Gs1("UPC-A", text, 11, 12);

            case BarcodeSymbology.UpcE:
                return UpcE(text);

            case BarcodeSymbology.Itf:
                if (!text.All(char.IsAsciiDigit)) return "ITF supports digits only.";
                return text.Length % 2 == 0 ? null : "ITF needs an even number of digits.";

            case BarcodeSymbology.DataMatrix:
                return text.Length > 2000 ? "Data Matrix values are limited to 2000 characters." : null;
            case BarcodeSymbology.Pdf417:
                return text.Length > 1800 ? "PDF417 values are limited to 1800 characters." : null;
            case BarcodeSymbology.Aztec:
                return text.Length > 3000 ? "Aztec values are limited to 3000 characters." : null;

            default:
                return null;
        }
    }

    /// <summary>GS1 check digit for the digits without the check digit (EAN-13, EAN-8, UPC-A).</summary>
    public static int CheckDigit(string digitsWithoutCheck)
    {
        var sum = 0;
        var weight = 3;   // the rightmost payload digit has weight 3
        for (var i = digitsWithoutCheck.Length - 1; i >= 0; i--)
        {
            sum += (digitsWithoutCheck[i] - '0') * weight;
            weight = 4 - weight;
        }
        return (10 - sum % 10) % 10;
    }

    /// <summary>Expands a UPC-E code (number system digit + 6 digits) to the 11 digits of the equivalent UPC-A without check digit.</summary>
    public static string UpcEToUpcA(string sevenDigits)
    {
        var sys = sevenDigits[0];
        var d = sevenDigits.Substring(1, 6);
        return d[5] switch
        {
            '0' or '1' or '2' => $"{sys}{d[0]}{d[1]}{d[5]}0000{d[2]}{d[3]}{d[4]}",
            '3' => $"{sys}{d[0]}{d[1]}{d[2]}00000{d[3]}{d[4]}",
            '4' => $"{sys}{d[0]}{d[1]}{d[2]}{d[3]}00000{d[4]}",
            _ => $"{sys}{d[0]}{d[1]}{d[2]}{d[3]}{d[4]}0000{d[5]}"
        };
    }

    private static string? UpcE(string text)
    {
        if (!text.All(char.IsAsciiDigit)) return "UPC-E supports digits only.";
        if (text.Length != 7 && text.Length != 8)
            return "UPC-E needs 7 digits (check digit is added) or 8 digits including the check digit.";
        if (text[0] != '0' && text[0] != '1') return "UPC-E must start with number system 0 or 1.";
        var expected = CheckDigit(UpcEToUpcA(text[..7]));
        if (text.Length == 8 && text[7] - '0' != expected) return $"The UPC-E check digit is wrong (expected {expected}).";
        return null;
    }

    private static string? Gs1(string name, string text, int payloadLength, int fullLength)
    {
        if (!text.All(char.IsAsciiDigit)) return $"{name} supports digits only.";
        if (text.Length != payloadLength && text.Length != fullLength)
            return $"{name} needs {payloadLength} digits (check digit is added) or {fullLength} digits including the check digit.";
        if (text.Length == fullLength && CheckDigit(text[..payloadLength]) != text[^1] - '0')
            return $"The {name} check digit is wrong (expected {CheckDigit(text[..payloadLength])}).";
        return null;
    }
}
