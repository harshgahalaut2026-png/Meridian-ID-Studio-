using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using Meridian.Core.Abstractions;
using Meridian.Core.Models;
using Microsoft.Win32;
using Serilog;

namespace Meridian.Desktop.Services;

public interface IDialogService
{
    string? PickOpenFile(string filter);
    string? PickSaveFile(string filter, string defaultFileName);
    string? PickFolder(string title);
    bool Confirm(string title, string message);
    SavePromptResult AskSave(string title, string message);
    void ShowError(string message);
}

public sealed class DialogService : IDialogService
{
    public string? PickOpenFile(string filter)
    {
        var dialog = new OpenFileDialog { Filter = filter, CheckFileExists = true };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public string? PickSaveFile(string filter, string defaultFileName)
    {
        var dialog = new SaveFileDialog { Filter = filter, FileName = defaultFileName, OverwritePrompt = true, AddExtension = true };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public string? PickFolder(string title)
    {
        var dialog = new OpenFolderDialog { Title = title };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    public bool Confirm(string title, string message) =>
        MessageBox.Show(message, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    public SavePromptResult AskSave(string title, string message) =>
        MessageBox.Show(message, title, MessageBoxButton.YesNoCancel, MessageBoxImage.Question) switch
        {
            MessageBoxResult.Yes => SavePromptResult.Save,
            MessageBoxResult.No => SavePromptResult.Discard,
            _ => SavePromptResult.Cancel
        };

    public void ShowError(string message) =>
        MessageBox.Show(message, "Meridian", MessageBoxButton.OK, MessageBoxImage.Error);
}

/// <summary>Protects secrets with Windows DPAPI, scoped to the current Windows user.</summary>
public sealed class DpapiSecretProtector : ISecretProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Meridian.Secrets.v1");

    public string Protect(string plainText) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plainText), Entropy, DataProtectionScope.CurrentUser));

    public string? Unprotect(string protectedValue)
    {
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(protectedValue), Entropy, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            Log.Warning("A stored secret could not be decrypted (different Windows user or machine?)");
            return null;
        }
    }
}

public interface IThemeService
{
    AppTheme Selected { get; }
    AppTheme Effective { get; }
    void Apply(AppTheme theme);
    void Toggle();
}

public sealed class ThemeService : IThemeService
{
    private readonly ISettingsService _settings;

    public ThemeService(ISettingsService settings) => _settings = settings;

    public AppTheme Selected { get; private set; } = AppTheme.System;
    public AppTheme Effective { get; private set; } = AppTheme.Light;

    public void Apply(AppTheme theme)
    {
        Selected = theme;
        Effective = theme == AppTheme.System ? DetectSystemTheme() : theme;
        var dictionary = new ResourceDictionary { Source = new Uri($"Themes/{Effective}.xaml", UriKind.Relative) };
        Application.Current.Resources.MergedDictionaries[0] = dictionary; // index 0 is the theme dictionary
    }

    public void Toggle()
    {
        var next = Effective == AppTheme.Dark ? AppTheme.Light : AppTheme.Dark;
        Apply(next);
        _settings.Save(_settings.Current with { Theme = next });
    }

    private static AppTheme DetectSystemTheme()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int v && v == 0 ? AppTheme.Dark : AppTheme.Light;
    }
}
