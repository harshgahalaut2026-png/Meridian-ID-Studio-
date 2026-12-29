using Meridian.Core.Barcode;

namespace Meridian.Core.Reconstruction;

public sealed record EngineStatus(bool Available, string Message);

/// <summary>Local text recognition. Implementations must never use the network.</summary>
public interface IOcrEngine
{
    string Name { get; }
    EngineStatus GetStatus();
    /// <summary>Returns text elements (Kind = Text) with pixel bounds in the coordinates of <paramref name="image"/>.</summary>
    Task<IReadOnlyList<DetectedElement>> RecognizeAsync(RawImage image, CancellationToken ct);
}

/// <summary>Placeholder used until an offline OCR engine and its models are installed. It reports honestly and returns nothing.</summary>
public sealed class UnavailableOcrEngine : IOcrEngine
{
    public string Name => "Offline text recognition";

    public EngineStatus GetStatus() => new(false,
        "Offline text recognition is not installed. Text regions are located but not read. " +
        "Use Cloud AI for text (the image is uploaded only after you confirm), or retype the text on the canvas.");

    public Task<IReadOnlyList<DetectedElement>> RecognizeAsync(RawImage image, CancellationToken ct) =>
        throw new ReconstructionException(GetStatus().Message);
}

public sealed record UsageInfo(int Requests, int? PromptTokens, int? CompletionTokens);

public sealed record CloudTextResult(IReadOnlyList<DetectedElement> Elements, UsageInfo Usage, string Model);

public interface ICloudTextProvider
{
    Task<CloudTextResult> ExtractTextAsync(RawImage image, CloudAiSettings settings, string? apiKey, IProgress<string>? status, CancellationToken ct);
}

public interface ICloudCredentials
{
    string? GetApiKey();
}

/// <summary>What the user is told before any image leaves the PC.</summary>
public sealed record UploadDisclosure(string EndpointHost, string Model, int WidthPx, int HeightPx, long ApproximateBytes);

public interface IUploadConsent
{
    /// <summary>Returns true only if the user explicitly agreed to upload this image. Called once per upload.</summary>
    Task<bool> ConfirmUploadAsync(UploadDisclosure disclosure, CancellationToken ct);
}

public sealed class ConsentDeclinedException : Exception
{
    public ConsentDeclinedException() : base("The upload was not confirmed, so nothing was sent.") { }
}

public sealed class CloudProviderException : Exception
{
    public int? StatusCode { get; }
    public bool Retryable { get; }
    public CloudProviderException(string message, int? statusCode = null, bool retryable = false, Exception? inner = null) : base(message, inner)
    {
        StatusCode = statusCode;
        Retryable = retryable;
    }
}

/// <summary>Cloud provider settings. The API key is NOT part of this record; it lives in <see cref="CloudCredentialStore"/>.</summary>
public sealed record CloudAiSettings
{
    /// <summary>Full URL of an OpenAI-compatible chat-completions endpoint that accepts image input.</summary>
    public string Endpoint { get; init; } = string.Empty;
    public string Model { get; init; } = string.Empty;
    public int TimeoutSeconds { get; init; } = 60;
    public int MaxRetries { get; init; } = 2;
    /// <summary>Longest side of the uploaded image in pixels (larger images are reduced first).</summary>
    public int MaxImageSidePx { get; init; } = 1600;
    public int MaxUploadKb { get; init; } = 4096;

    /// <summary>Null when the settings are usable; otherwise a message that says what to fix.</summary>
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Endpoint)) return "Enter the provider endpoint (the full chat-completions URL).";
        if (!Uri.TryCreate(Endpoint.Trim(), UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            return "The endpoint must be a full http(s) address.";
        if (uri.Scheme == Uri.UriSchemeHttp && !uri.IsLoopback) return "Unencrypted http is only allowed for a server on this PC (localhost). Use https.";
        if (string.IsNullOrWhiteSpace(Model)) return "Enter the model name to use.";
        if (TimeoutSeconds is < 5 or > 600) return "The timeout must be between 5 and 600 seconds.";
        if (MaxRetries is < 0 or > 5) return "Retries must be between 0 and 5.";
        if (MaxImageSidePx is < 256 or > 4096) return "The maximum image side must be between 256 and 4096 pixels.";
        if (MaxUploadKb is < 64 or > 20480) return "The upload limit must be between 64 KB and 20 MB.";
        return null;
    }

    public bool IsConfigured => Validate() is null;
    public string Host => Uri.TryCreate(Endpoint.Trim(), UriKind.Absolute, out var u) ? u.Host : string.Empty;
}
