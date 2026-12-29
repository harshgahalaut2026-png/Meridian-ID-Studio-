using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Meridian.Core.Abstractions;
using Meridian.Desktop.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Meridian.Desktop.ViewModels;

public sealed partial class NavItemViewModel : ObservableObject
{
    public NavItemViewModel(string title, string glyph, Type viewModelType)
    {
        Title = title; Glyph = glyph; ViewModelType = viewModelType;
    }

    public string Title { get; }
    public string Glyph { get; }
    public Type ViewModelType { get; }
    [ObservableProperty] private bool _isActive;
}

public sealed partial class MainViewModel : ViewModelBase
{
    private readonly INavigationService _navigation;
    private readonly IThemeService _theme;
    private readonly IDialogService _dialogs;
    private readonly IServiceProvider _services;
    private bool _confirming;

    /// <summary>True once unsaved work has been dealt with and the window may close.</summary>
    public bool LeaveConfirmed { get; private set; }

    public async Task<bool> ConfirmLeaveAsync()
    {
        if (LeaveConfirmed) return true;
        if (_confirming) return false;
        _confirming = true;
        try
        {
            // the cardholder form first: the designer ends its recovery session once it agrees
            if (!await _services.GetRequiredService<CardholdersViewModel>().ResolveUnsavedAsync()) return false;
            if (!_services.GetRequiredService<DesignerViewModel>().ConfirmLeave()) return false;
            return LeaveConfirmed = true;
        }
        finally { _confirming = false; }
    }

    public MainViewModel(INavigationService navigation, ISessionContext session, IThemeService theme, IDialogService dialogs,
        IServiceProvider services)
    {
        _services = services;
        _navigation = navigation; _theme = theme; _dialogs = dialogs;

        var user = session.CurrentUser;
        UserName = user?.DisplayName ?? "Guest";
        UserRole = user?.Role.ToString() ?? string.Empty;
        UserInitials = string.Concat(UserName.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(2).Select(p => char.ToUpperInvariant(p[0])));

        NavItems = new ObservableCollection<NavItemViewModel>
        {
            new("Dashboard", "\uE80F", typeof(DashboardViewModel)),
            new("Bulk production", "\uE8B7", typeof(BulkGenerationViewModel)),
            new("Card designer", "\uE70F", typeof(DesignerViewModel)),
            new("Data", "\uE8FD", typeof(DataViewModel)),
            new("Cardholders", "\uE716", typeof(CardholdersViewModel)),
            new("Card data", "\uE8A5", typeof(CardDataViewModel)),
            new("Barcodes & QR", "\uE8EC", typeof(BarcodeViewModel)),
            new("Images", "\uE91B", typeof(ImageViewModel)),
            new("Image to design", "\uE722", typeof(ImageToDesignViewModel)),
            new("Web services", "\uE774", typeof(WebServicesViewModel)),
            new("Settings", "\uE713", typeof(SettingsViewModel)),
            new("About", "\uE946", typeof(AboutViewModel)),
        };
        _navigation.Navigated += OnNavigated;
    }

    public ObservableCollection<NavItemViewModel> NavItems { get; }
    public string UserName { get; }
    public string UserRole { get; }
    public string UserInitials { get; }

    [ObservableProperty] private ViewModelBase? _currentViewModel;
    [ObservableProperty] private string _currentTitle = string.Empty;

    private void OnNavigated()
    {
        CurrentViewModel = _navigation.Current;
        foreach (var item in NavItems)
            item.IsActive = item.ViewModelType == CurrentViewModel?.GetType();
        CurrentTitle = NavItems.FirstOrDefault(i => i.IsActive)?.Title ?? string.Empty;
    }

    [RelayCommand]
    private void Navigate(NavItemViewModel? item)
    {
        if (item is not null) _navigation.NavigateTo(item.ViewModelType);
    }

    [RelayCommand]
    private void ToggleTheme() => _theme.Toggle();
}
