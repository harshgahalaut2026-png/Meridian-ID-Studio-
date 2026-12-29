using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Meridian.Core.Abstractions;
using Meridian.Core.Barcode;

namespace Meridian.Core.Reconstruction;

/// <summary>API key kept in a DPAPI-protected file next to the settings. The key is never written to settings.json, logs or source.</summary>
public sealed class CloudCredentialStore : ICloudCredentials
{
    private readonly string _file;
    private readonly ISecretProtector _protector;

    public CloudCredentialStore(string file, ISecretProtector protector)
    {
        _file = file;
        _protector = protector;
    }

    public bool HasKey => GetApiKey() is not null;

    public void Save(string apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey)) throw new ArgumentException("The API key is empty.", nameof(apiKey));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_file))!);
        var tmp = _file + ".tmp";
        File.WriteAllText(tmp, _protector.Protect(apiKey.Trim()));
        File.Move(tmp, _file, overwrite: true);
    }

    public string? GetApiKey()
    {
        try
        {
            return File.Exists(_file) ? _protector.Unprotect(File.ReadAllText(_file).Trim()) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public void Clear()
    {
        try { if (File.Exists(_file)) File.Delete(_file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new IOException("The stored API key could not be removed: " + ex.Message, ex);
        }
    }
}

/// <summary>Turns the JSON a vision model returns into text elements. Pure and testable; never trusts the model's numbers.</summary>
public static class CloudResponseParser
{
    public static IReadOnlyList<DetectedElement> ParseTexts(string modelContent, int imageWidth, int imageHeight, int sentWidth, int sentHeight)
    {
        var json = ExtractJsonObject(modelContent) ?? throw new CloudProviderException("The provider did not return the expected JSON.");
        JsonNode? root;
        try { root = JsonNode.Parse(json); }
        catch (JsonException ex) { throw new CloudProviderException("The provider returned JSON that could not be read.", inner: ex); }
        var array = root?["texts"] as JsonArray ?? throw new CloudProviderException("The provider's answer has no 'texts' list.");

        var result = new List<DetectedElement>();
        foreach (var node in array)
        {
            if (node is not JsonObject o) continue;
            var text = o["text"]?.GetValue<string>();
            if (string.IsNullOrWhiteSpace(text)) continue;
            if (!TryNumber(o["x"], out var x) || !TryNumber(o["y"], out var y) || !TryNumber(o["width"], out var w) || !TryNumber(o["height"], out var h)) continue;

            // Normalised (0..1) is what we ask for; accept pixels of the uploaded image as well.
            var normalised = x <= 1.5 && y <= 1.5 && w <= 1.5 && h <= 1.5;
            double fx = normalised ? imageWidth : (double)imageWidth / sentWidth;
            double fy = normalised ? imageHeight : (double)imageHeight / sentHeight;
            var px = (int)Math.Round(x * fx); var py = (int)Math.Round(y * fy);
            var pw = (int)Math.Round(w * fx); var ph = (int)Math.Round(h * fy);
            px = Math.Clamp(px, 0, imageWidth - 1); py = Math.Clamp(py, 0, imageHeight - 1);
            pw = Math.Clamp(pw, 1, imageWidth - px); ph = Math.Clamp(ph, 1, imageHeight - py);

            var colour = o["color"]?.GetValue<string>();
            var align = (o["align"]?.GetValue<string>() ?? "left").ToLowerInvariant();
            var confidence = TryNumber(o["confidence"], out var c) ? Math.Clamp(c, 0, 1) : 0.6;
            result.Add(new DetectedElement
            {
                Kind = DetectedKind.Text, X = px, Y = py, Width = pw, Height = ph, Text = text, Method = "cloud-text",
                Confidence = Math.Min(confidence, 0.85),    // model-reported, never presented as certain
                ColorHex = ImageOps.TryParseHex(colour, out _, out _, out _) ? colour!.Substring(0, 7).ToUpperInvariant() : null,
                Bold = o["bold"] is JsonValue bv && bv.TryGetValue<bool>(out var b) && b,
                Italic = o["italic"] is JsonValue iv && iv.TryGetValue<bool>(out var it) && it,
                Alignment = align is "left" or "center" or "right" ? align : "left",
                NeedsReview = confidence < 0.6,
                Note = "Read by a cloud vision model; check spelling."
            });
        }
        return result;
    }

    public static (int? Prompt, int? Completion) ParseUsage(JsonNode? root)
    {
        var u = root?["usage"];
        int? Get(string name) => u?[name] is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;
        return (Get("prompt_tokens"), Get("completion_tokens"));
    }

    private static bool TryNumber(JsonNode? node, out double value)
    {
        value = 0;
        if (node is not JsonValue v) return false;
        if (v.TryGetValue<double>(out value)) return !double.IsNaN(value) && !double.IsInfinity(value) && value >= 0;
        if (v.TryGetValue<string>(out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return value >= 0;
        return false;
    }

    /// <summary>Finds the first balanced {...} object, so answers wrapped in text or ``` fences still parse.</summary>
    public static string? ExtractJsonObject(string content)
    {
        var start = content.IndexOf('{');
        if (start < 0) return null;
        var depth = 0; var inString = false; var escape = false;
        for (var i = start; i < content.Length; i++)
        {
            var ch = content[i];
            if (inString)
            {
                if (escape) escape = false;
                else if (ch == '\\') escape = true;
                else if (ch == '"') inString = false;
                continue;
            }
            if (ch == '"') inString = true;
            else if (ch == '{') depth++;
            else if (ch == '}' && --depth == 0) return content.Substring(start, i - start + 1);
        }
        return null;
    }
}

/// <summary>
/// Talks to an OpenAI-compatible chat-completions endpoint that accepts images. It is stateless: the caller supplies the settings and key,
/// and must obtain the user's consent BEFORE calling it. It never logs the image or the key.
/// </summary>
public sealed class OpenAiCompatibleVisionClient : ICloudTextProvider
{
    internal const string Prompt =
        "Read every piece of text visible in this image of a card or printed design. Return ONLY a JSON object: " +
        "{\"texts\":[{\"text\":\"...\",\"x\":0.0,\"y\":0.0,\"width\":0.0,\"height\":0.0,\"color\":\"#RRGGBB\",\"bold\":false,\"italic\":false,\"align\":\"left\",\"confidence\":0.0}]}. " +
        "x, y, width and height are fractions (0 to 1) of the image width/height for the box around each text line or block. " +
        "Copy the text exactly as printed, in its original language and characters. Do not guess unreadable text; skip it. Do not describe the image.";

    private readonly HttpClient _http;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public OpenAiCompatibleVisionClient(HttpClient http, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _http = http;
        _delay = delay ?? ((t, ct) => Task.Delay(t, ct));
    }

    /// <summary>The image as it would be uploaded: reduced to the configured limits. Used both for the request and for the pre-upload disclosure.</summary>
    public static (RawImage Image, byte[] Png) PrepareUpload(RawImage image, CloudAiSettings s)
    {
        var current = ImageOps.Downscale(image, s.MaxImageSidePx, out _);
        var png = ImageOps.ToPng(current);
        var limit = (long)s.MaxUploadKb * 1024;
        for (var guard = 0; png.LongLength > limit && guard < 4; guard++)
        {
            var side = Math.Max(current.Width, current.Height) * 2 / 3;
            if (side < 128) break;
            current = ImageOps.Downscale(current, side, out _);
            png = ImageOps.ToPng(current);
        }
        if (png.LongLength > limit)
            throw new CloudProviderException($"The image is still larger than the upload limit ({s.MaxUploadKb} KB) after reducing it. Raise the limit or use a simpler image.");
        return (current, png);
    }

    public async Task<CloudTextResult> ExtractTextAsync(RawImage image, CloudAiSettings settings, string? apiKey, IProgress<string>? status, CancellationToken ct)
    {
        var problem = settings.Validate();
        if (problem is not null) throw new CloudProviderException(problem);

        var (sent, png) = PrepareUpload(image, settings);
        var body = new JsonObject
        {
            ["model"] = settings.Model,
            ["temperature"] = 0,
            ["messages"] = new JsonArray
            {
                new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonArray
                    {
                        new JsonObject { ["type"] = "text", ["text"] = Prompt },
                        new JsonObject
                        {
                            ["type"] = "image_url",
                            ["image_url"] = new JsonObject { ["url"] = "data:image/png;base64," + Convert.ToBase64String(png) }
                        }
                    }
                }
            }
        }.ToJsonString();

        var requests = 0;
        for (var attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            status?.Report(attempt == 0 ? "Waiting for the cloud provider..." : $"Retrying ({attempt} of {settings.MaxRetries})...");
            requests++;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
                using var request = new HttpRequestMessage(HttpMethod.Post, settings.Endpoint.Trim())
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json")
                };
                if (!string.IsNullOrWhiteSpace(apiKey)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
                using var response = await _http.SendAsync(request, timeout.Token).ConfigureAwait(false);
                var text = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);

                if (response.IsSuccessStatusCode)
                    return ReadSuccess(text, image, sent, requests, settings.Model);

                var code = (int)response.StatusCode;
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    throw new CloudProviderException("The provider rejected the API key (HTTP " + code + "). Check the key and your access.", code);
                var retryable = code == 429 || code >= 500;
                throw new CloudProviderException($"The provider returned HTTP {code}. {Truncate(ErrorMessage(text), 200)}".Trim(), code, retryable);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException ex)
            {
                if (attempt >= settings.MaxRetries) throw new CloudProviderException($"The provider did not answer within {settings.TimeoutSeconds} seconds.", retryable: true, inner: ex);
            }
            catch (HttpRequestException ex)
            {
                if (attempt >= settings.MaxRetries) throw new CloudProviderException("The provider could not be reached: " + ex.Message, retryable: true, inner: ex);
            }
            catch (CloudProviderException ex) when (ex.Retryable && attempt < settings.MaxRetries)
            {
                // fall through to the wait below
            }
            await _delay(TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, attempt))), ct).ConfigureAwait(false);
        }
    }

    private static CloudTextResult ReadSuccess(string responseText, RawImage original, RawImage sent, int requests, string model)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(responseText); }
        catch (JsonException ex) { throw new CloudProviderException("The provider's response was not valid JSON.", inner: ex); }
        var content = root?["choices"]?[0]?["message"]?["content"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(content)) throw new CloudProviderException("The provider's response contained no answer.");
        var elements = CloudResponseParser.ParseTexts(content, original.Width, original.Height, sent.Width, sent.Height);
        var (p, c) = CloudResponseParser.ParseUsage(root);
        return new CloudTextResult(elements, new UsageInfo(requests, p, c), model);
    }

    private static string ErrorMessage(string body)
    {
        try { return JsonNode.Parse(body)?["error"]?["message"]?.GetValue<string>() ?? string.Empty; }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return string.Empty; }
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max] + "...";
}
