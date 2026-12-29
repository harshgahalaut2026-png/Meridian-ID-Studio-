using System.Net.Http;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Meridian.Core.Abstractions;

namespace Meridian.Desktop.ViewModels;

public sealed partial class WebServicesViewModel : ViewModelBase
{
    private const int MaxDisplayChars = 500_000;
    private readonly IApiClient _api;
    private readonly ISettingsService _settings;

    public WebServicesViewModel(IApiClient api, ISettingsService settings)
    {
        _api = api; _settings = settings;
    }

    public string[] Methods { get; } = { "GET", "POST", "PUT", "PATCH", "DELETE" };
    public string BaseUrl => string.IsNullOrWhiteSpace(_settings.Current.ApiBaseUrl)
        ? "Not configured - set it in Settings" : _settings.Current.ApiBaseUrl;

    [ObservableProperty] private string _selectedMethod = "GET";
    [ObservableProperty] private string _relativeUrl = string.Empty;
    [ObservableProperty] private string _body = string.Empty;
    [ObservableProperty] private string _responseStatus = string.Empty;
    [ObservableProperty] private string _responseBody = string.Empty;
    [ObservableProperty] private string _responseHeaders = string.Empty;

    [RelayCommand]
    private Task SendAsync() => RunSafeAsync(async () =>
    {
        var response = await _api.SendAsync(new HttpMethod(SelectedMethod), RelativeUrl, Body);
        ResponseStatus = $"{response.StatusCode} {response.ReasonPhrase} - {response.Elapsed.TotalMilliseconds:N0} ms";
        ResponseHeaders = string.Join(Environment.NewLine, response.Headers.Select(h => $"{h.Key}: {h.Value}"));
        ResponseBody = Truncate(Pretty(response.Body));
    }, "Sending...");

    private static string Pretty(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (JsonException) { return body; }
    }

    private static string Truncate(string s) => s.Length <= MaxDisplayChars ? s : s[..MaxDisplayChars] + "\n... (truncated)";
}
