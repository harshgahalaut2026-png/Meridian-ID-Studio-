using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Meridian.Core.Abstractions;
using Meridian.Core.Configuration;
using Meridian.Core.Models;
using Meridian.Desktop.Services;

namespace Meridian.Desktop.ViewModels;

public sealed partial class SettingsViewModel : ViewModelBase
{
    private readonly ISettingsService _settings;
    private readonly ISecretProtector _protector;
    private readonly IThemeService _theme;
    private readonly AppPaths _paths;
    private bool _loading = true;

    public SettingsViewModel(ISettingsService settings, ISecretProtector protector, IThemeService theme, AppPaths paths)
    {
        _settings = settings; _protector = protector; _theme = theme; _paths = paths;
        var s = settings.Current;
        SelectedTheme = s.Theme;
        ApiBaseUrl = s.ApiBaseUrl;
        ApiTimeoutSeconds = s.ApiTimeoutSeconds;
        HasStoredToken = !string.IsNullOrEmpty(s.ApiTokenProtected);
        _loading = false;
    }

    public Array Themes { get; } = Enum.GetValues(typeof(AppTheme));
    public string DataFolder => _paths.Root;

    [ObservableProperty] private AppTheme _selectedTheme;
    [ObservableProperty] private string _apiBaseUrl = string.Empty;
    [ObservableProperty] private int _apiTimeoutSeconds = 30;
    [ObservableProperty] private bool _hasStoredToken;

    /// <summary>New token typed by the user. Set from a PasswordBox; never read back or displayed.</summary>
    public string ApiTokenInput { get; set; } = string.Empty;

    partial void OnSelectedThemeChanged(AppTheme value)
    {
        if (_loading) return;
        _theme.Apply(value);
        _settings.Save(_settings.Current with { Theme = value });
    }

    [RelayCommand]
    private void Save()
    {
        ErrorMessage = null;
        var url = ApiBaseUrl.Trim();
        if (url.Length > 0 && !(Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"))
        {
            ErrorMessage = "The API base URL must start with http:// or https://.";
            return;
        }
        if (ApiTimeoutSeconds is < 1 or > 300)
        {
            ErrorMessage = "The timeout must be between 1 and 300 seconds.";
            return;
        }

        var updated = _settings.Current with { ApiBaseUrl = url, ApiTimeoutSeconds = ApiTimeoutSeconds };
        if (!string.IsNullOrWhiteSpace(ApiTokenInput))
        {
            updated = updated with { ApiTokenProtected = _protector.Protect(ApiTokenInput.Trim()) };
            ApiTokenInput = string.Empty;
            HasStoredToken = true;
        }
        _settings.Save(updated);
        StatusMessage = "Settings saved.";
    }

    [RelayCommand]
    private void ClearToken()
    {
        _settings.Save(_settings.Current with { ApiTokenProtected = null });
        HasStoredToken = false;
        StatusMessage = "Stored token removed.";
    }

    [RelayCommand]
    private void OpenDataFolder() => Process.Start(new ProcessStartInfo(_paths.Root) { UseShellExecute = true });
}
