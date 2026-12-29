using System.Reflection;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Meridian.Core.Configuration;
using Meridian.Core.Licensing;

namespace Meridian.Desktop.ViewModels;

public sealed partial class AboutViewModel : ViewModelBase
{
    private readonly LicenseService _license;

    public AboutViewModel(AppPaths paths, LicenseService license)
    {
        _license = license;
        var info = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "1.0.0";
        Version = info.Split('+')[0];
        DataFolder = paths.Root;
        RefreshLicense();
    }

    public string AppName => "Meridian";
    public string Tagline => "Temporary project identity - final brand to be decided.";
    public string Version { get; }
    public string Runtime => RuntimeInformation.FrameworkDescription;
    public string OperatingSystem => RuntimeInformation.OSDescription;
    public string DataFolder { get; }

    // ---------- license ----------
    [ObservableProperty] private string _licenseSummary = string.Empty;
    [ObservableProperty] private string _licenseKey = string.Empty;
    public string MachineId => _license.MachineId;

    private void RefreshLicense()
    {
        var status = _license.GetStatus();
        LicenseSummary = status.Message + (_license.IsEnforced ? string.Empty : " (Features are not locked in this build.)");
    }

    [RelayCommand]
    private async Task ActivateAsync()
    {
        await RunSafeAsync(async () =>
        {
            try
            {
                var status = await _license.ActivateAsync(LicenseKey);
                LicenseKey = string.Empty;
                LicenseSummary = status.Message;
                StatusMessage = "License activated.";
            }
            catch (LicenseTokenException ex)
            {
                ErrorMessage = ex.Message;
            }
        }, "Contacting the activation server...");
    }

    [RelayCommand]
    private void Deactivate()
    {
        _license.Deactivate();
        RefreshLicense();
        StatusMessage = "The license was removed from this computer.";
    }
}
