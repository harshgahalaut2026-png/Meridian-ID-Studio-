using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using Meridian.Core.Abstractions;
using Microsoft.Extensions.Logging;

namespace Meridian.Core.Web;

public sealed record ApiResponse(
    int StatusCode, string ReasonPhrase, string Body, TimeSpan Elapsed, IReadOnlyDictionary<string, string> Headers)
{
    public bool IsSuccess => StatusCode is >= 200 and < 300;
}

/// <summary>
/// Generic JSON-over-HTTP client bound to the base URL and bearer token from settings.
/// Requests may only target the configured host, so the token cannot leak to other servers.
/// </summary>
public sealed class ApiClient : IApiClient
{
    private const int MaxGetRetries = 2;
    private readonly HttpClient _http;
    private readonly ISettingsService _settings;
    private readonly ISecretProtector _protector;
    private readonly ILogger<ApiClient> _log;

    public ApiClient(HttpClient http, ISettingsService settings, ISecretProtector protector, ILogger<ApiClient> log)
    {
        _http = http; _settings = settings; _protector = protector; _log = log;
    }

    public async Task<ApiResponse> SendAsync(HttpMethod method, string relativeUrl, string? jsonBody, CancellationToken ct = default)
    {
        var s = _settings.Current;
        if (string.IsNullOrWhiteSpace(s.ApiBaseUrl))
            throw new InvalidOperationException("The API base URL is not configured. Set it in Settings.");
        if (!Uri.TryCreate(s.ApiBaseUrl.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var baseUri)
            || baseUri.Scheme is not ("http" or "https"))
            throw new InvalidOperationException("The API base URL is invalid. It must start with http:// or https://.");

        var uri = new Uri(baseUri, (relativeUrl ?? string.Empty).TrimStart('/'));
        if (!string.Equals(uri.Host, baseUri.Host, StringComparison.OrdinalIgnoreCase)
            || uri.Port != baseUri.Port || uri.Scheme != baseUri.Scheme)
            throw new InvalidOperationException("Requests may only target the configured API host.");

        var token = string.IsNullOrEmpty(s.ApiTokenProtected) ? null : _protector.Unprotect(s.ApiTokenProtected);
        var timeout = TimeSpan.FromSeconds(Math.Clamp(s.ApiTimeoutSeconds, 1, 300));
        var maxAttempts = method == HttpMethod.Get ? MaxGetRetries + 1 : 1;
        var sw = Stopwatch.StartNew();

        for (var attempt = 1; ; attempt++)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            using var request = new HttpRequestMessage(method, uri);
            if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (!string.IsNullOrWhiteSpace(jsonBody))
                request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");

            try
            {
                using var response = await _http.SendAsync(request, cts.Token);
                if ((int)response.StatusCode >= 500 && attempt < maxAttempts)
                {
                    await Task.Delay(300 * attempt, ct);
                    continue;
                }
                var body = await response.Content.ReadAsStringAsync(cts.Token);
                var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var h in response.Headers.Concat(response.Content.Headers))
                    headers[h.Key] = string.Join(", ", h.Value);
                _log.LogInformation("{Method} {Path} -> {Status} in {Ms} ms", method, uri.AbsolutePath, (int)response.StatusCode, sw.ElapsedMilliseconds);
                return new ApiResponse((int)response.StatusCode, response.ReasonPhrase ?? string.Empty, body, sw.Elapsed, headers);
            }
            catch (HttpRequestException) when (attempt < maxAttempts)
            {
                await Task.Delay(300 * attempt, ct);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException($"The request timed out after {timeout.TotalSeconds:0} seconds.");
            }
        }
    }
}
