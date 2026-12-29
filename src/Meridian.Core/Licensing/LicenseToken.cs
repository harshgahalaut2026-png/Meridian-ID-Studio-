using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Meridian.Core.Licensing;

public sealed class LicenseTokenException : Exception
{
    public LicenseTokenException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Token format: base64url(payload JSON) + "." + base64url(RSA-SHA256 PKCS#1 signature of the payload bytes).
/// Only the public key is needed to verify; tokens cannot be forged without the vendor's private key.
/// </summary>
public static class LicenseToken
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>Creates a token. Used by the license server and by tests; the application itself never holds a private key.</summary>
    public static string Create(LicensePayload payload, RSA privateKey)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, Json);
        var signature = privateKey.SignData(bytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return B64(bytes) + "." + B64(signature);
    }

    /// <summary>Verifies the signature and returns the payload. Throws <see cref="LicenseTokenException"/> with a user-safe message otherwise.</summary>
    public static LicensePayload Verify(string token, string publicKeyPem)
    {
        if (string.IsNullOrWhiteSpace(token)) throw new LicenseTokenException("The license is empty.");
        var parts = token.Trim().Split('.');
        if (parts.Length != 2) throw new LicenseTokenException("The license is not in the expected format.");

        byte[] payloadBytes, signature;
        try { payloadBytes = FromB64(parts[0]); signature = FromB64(parts[1]); }
        catch (FormatException ex) { throw new LicenseTokenException("The license is damaged (invalid encoding).", ex); }

        using var rsa = RSA.Create();
        try { rsa.ImportFromPem(publicKeyPem); }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        { throw new LicenseTokenException("The configured license public key is not valid.", ex); }

        bool valid;
        try { valid = rsa.VerifyData(payloadBytes, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1); }
        catch (CryptographicException ex) { throw new LicenseTokenException("The license signature could not be checked.", ex); }
        if (!valid) throw new LicenseTokenException("The license signature is not valid. The license was altered or was not issued for this product.");

        try
        {
            return JsonSerializer.Deserialize<LicensePayload>(payloadBytes, Json) ?? throw new LicenseTokenException("The license has no content.");
        }
        catch (JsonException ex) { throw new LicenseTokenException("The license content is damaged.", ex); }
    }

    private static string B64(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromB64(string text)
    {
        var s = text.Replace('-', '+').Replace('_', '/');
        s = s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
        return Convert.FromBase64String(s);
    }
}
