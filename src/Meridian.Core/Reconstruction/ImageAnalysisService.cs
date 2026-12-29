using Meridian.Core.Barcode;

namespace Meridian.Core.Reconstruction;

public sealed record AnalysisProgress(string Stage, double Fraction);

public sealed record AnalysisRequest(ProcessingMode Mode, CloudAiSettings Cloud);

/// <summary>Merges recognised text with the located text-like regions.</summary>
public static class ElementMerger
{
    public static IReadOnlyList<DetectedElement> MergeText(IReadOnlyList<DetectedElement> geometry, IReadOnlyList<DetectedElement> texts)
    {
        var regions = geometry.Where(e => e.Kind == DetectedKind.TextRegion).ToList();
        var consumed = new HashSet<DetectedElement>();
        var merged = new List<DetectedElement>();

        foreach (var t in texts)
        {
            DetectedElement? bestRegion = null;
            var bestIou = 0.0;
            foreach (var r in regions)
            {
                if (consumed.Contains(r)) continue;
                var value = Iou(t, r);
                if (value >= 0.3 && value > bestIou) { bestIou = value; bestRegion = r; }
            }
            if (bestRegion is not null)
            {
                consumed.Add(bestRegion);
                // The pixel-tight region bounds and measured ink colour are more reliable than a model's rough box.
                merged.Add(t with { X = bestRegion.X, Y = bestRegion.Y, Width = bestRegion.Width, Height = bestRegion.Height,
                                    ColorHex = bestRegion.ColorHex ?? t.ColorHex });
            }
            else merged.Add(t);
        }

        // A region overlapped by text that was not matched one-to-one is still covered by that text: drop it rather than leave a duplicate picture.
        foreach (var r in regions.Where(q => !consumed.Contains(q)).ToList())
            if (texts.Any(tx => Overlap(tx, r) >= 0.4)) consumed.Add(r);

        var result = geometry.Where(e => !consumed.Contains(e)).ToList();
        result.AddRange(merged);
        return result;
    }

    private static double Overlap(DetectedElement a, DetectedElement region)
    {
        var w = Math.Min(a.Right, region.Right) - Math.Max(a.X, region.X);
        var h = Math.Min(a.Bottom, region.Bottom) - Math.Max(a.Y, region.Y);
        if (w <= 0 || h <= 0) return 0;
        return (double)w * h / Math.Max(1, (long)region.Width * region.Height);
    }

    private static double Iou(DetectedElement a, DetectedElement b)
    {
        var w = Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X);
        var h = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y);
        if (w <= 0 || h <= 0) return 0;
        double inter = (double)w * h;
        return inter / ((double)a.Width * a.Height + (double)b.Width * b.Height - inter);
    }
}

/// <summary>
/// Runs the analysis in the requested mode. Offline mode never touches the network. Cloud mode uploads only after
/// <see cref="IUploadConsent"/> says yes, and a failed or declined cloud step is reported, never hidden.
/// </summary>
public sealed class ImageAnalysisService
{
    private readonly GeometryAnalyzer _geometry;
    private readonly IOcrEngine _ocr;
    private readonly ICloudTextProvider _cloud;
    private readonly ICloudCredentials _credentials;
    private readonly IUploadConsent _consent;

    public ImageAnalysisService(GeometryAnalyzer geometry, IOcrEngine ocr, ICloudTextProvider cloud, ICloudCredentials credentials, IUploadConsent consent)
    {
        _geometry = geometry; _ocr = ocr; _cloud = cloud; _credentials = credentials; _consent = consent;
    }

    public EngineStatus OfflineStatus => _ocr.GetStatus();

    public async Task<AnalysisResult> AnalyzeAsync(RawImage image, AnalysisRequest request, IProgress<AnalysisProgress>? progress = null, CancellationToken ct = default)
    {
        ImageOps.Validate(image);
        if (request.Mode != ProcessingMode.Offline)
        {
            var problem = request.Cloud.Validate();
            if (request.Mode == ProcessingMode.Cloud && problem is not null) throw new ReconstructionException("Cloud AI is not configured. " + problem);
        }

        progress?.Report(new AnalysisProgress("Finding shapes, images and codes", 0.02));
        var geo = await Task.Run(() => _geometry.Analyze(image,
            new Progress<double>(f => progress?.Report(new AnalysisProgress("Finding shapes, images and codes", 0.02 + 0.6 * f))), ct), ct).ConfigureAwait(false);

        var warnings = new List<string>(geo.Warnings);
        IReadOnlyList<DetectedElement> elements = geo.Elements;
        string modeUsed;

        var ocr = _ocr.GetStatus();
        switch (request.Mode)
        {
            case ProcessingMode.Offline:
                (elements, modeUsed) = await OfflineTextAsync(image, elements, ocr, warnings, progress, ct).ConfigureAwait(false);
                break;

            case ProcessingMode.Cloud:
                (elements, modeUsed) = await CloudTextAsync(image, elements, request.Cloud, warnings, progress, ct).ConfigureAwait(false);
                break;

            default:   // Automatic: local first; cloud only when local text recognition is unavailable AND the user is configured and agrees.
                if (ocr.Available)
                    (elements, modeUsed) = await OfflineTextAsync(image, elements, ocr, warnings, progress, ct).ConfigureAwait(false);
                else if (request.Cloud.IsConfigured)
                    (elements, modeUsed) = await CloudTextAsync(image, elements, request.Cloud, warnings, progress, ct).ConfigureAwait(false);
                else
                {
                    warnings.Add(ocr.Message);
                    warnings.Add("Cloud AI is not configured, so nothing was uploaded.");
                    modeUsed = "Automatic: offline geometry only (text not read)";
                }
                break;
        }

        progress?.Report(new AnalysisProgress("Done", 1.0));
        return new AnalysisResult(image.Width, image.Height, geo.BackgroundHex, elements, warnings, modeUsed);
    }

    private async Task<(IReadOnlyList<DetectedElement>, string)> OfflineTextAsync(RawImage image, IReadOnlyList<DetectedElement> elements,
        EngineStatus ocr, List<string> warnings, IProgress<AnalysisProgress>? progress, CancellationToken ct)
    {
        if (!ocr.Available)
        {
            warnings.Add(ocr.Message);
            return (elements, "Offline AI: geometry only (text not read)");
        }
        progress?.Report(new AnalysisProgress("Reading text on this PC", 0.7));
        try
        {
            var texts = await _ocr.RecognizeAsync(image, ct).ConfigureAwait(false);
            return (ElementMerger.MergeText(elements, texts), "Offline AI (on this PC)");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            warnings.Add("Offline text recognition failed: " + ex.Message);
            return (elements, "Offline AI: geometry only (text recognition failed)");
        }
    }

    private async Task<(IReadOnlyList<DetectedElement>, string)> CloudTextAsync(RawImage image, IReadOnlyList<DetectedElement> elements,
        CloudAiSettings cloud, List<string> warnings, IProgress<AnalysisProgress>? progress, CancellationToken ct)
    {
        (RawImage Image, byte[] Png) upload;
        try { upload = OpenAiCompatibleVisionClient.PrepareUpload(image, cloud); }
        catch (CloudProviderException ex)
        {
            warnings.Add(ex.Message);
            return (elements, "Cloud AI not used (image could not be prepared)");
        }

        var disclosure = new UploadDisclosure(cloud.Host, cloud.Model, upload.Image.Width, upload.Image.Height, upload.Png.LongLength);
        if (!await _consent.ConfirmUploadAsync(disclosure, ct).ConfigureAwait(false))
        {
            warnings.Add("Cloud upload was declined, so nothing was sent. Text was not read.");
            return (elements, "Cloud AI declined: geometry only (nothing uploaded)");
        }

        progress?.Report(new AnalysisProgress("Waiting for the cloud provider", 0.7));
        try
        {
            var result = await _cloud.ExtractTextAsync(image, cloud, _credentials.GetApiKey(),
                new Progress<string>(m => progress?.Report(new AnalysisProgress(m, 0.75))), ct).ConfigureAwait(false);
            var usage = result.Usage;
            var tokens = usage.PromptTokens is null ? string.Empty : $", {usage.PromptTokens} prompt / {usage.CompletionTokens} completion tokens";
            return (ElementMerger.MergeText(elements, result.Elements), $"Cloud AI ({cloud.Host}, {result.Model}; {usage.Requests} request(s){tokens})");
        }
        catch (CloudProviderException ex)
        {
            warnings.Add("The cloud provider failed: " + ex.Message + " Text was not read.");
            return (elements, "Cloud AI failed: geometry only");
        }
    }
}
