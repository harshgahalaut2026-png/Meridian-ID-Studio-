using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Meridian.Core.Abstractions;
using Meridian.Desktop.Services;

namespace Meridian.Desktop.ViewModels;

public sealed record ActivityRow(string Time, string User, string Action, string Details);

public sealed partial class DashboardViewModel : ViewModelBase
{
    private readonly IDatasetRepository _datasets;
    private readonly IUserRepository _users;
    private readonly IAuditRepository _audit;
    private readonly INavigationService _navigation;

    public DashboardViewModel(IDatasetRepository datasets, IUserRepository users, IAuditRepository audit,
        INavigationService navigation, ISessionContext session)
    {
        _datasets = datasets; _users = users; _audit = audit; _navigation = navigation;
        Greeting = "Welcome back";
    }

    public string Greeting { get; }
    public ObservableCollection<ActivityRow> RecentActivity { get; } = new();

    [ObservableProperty] private string _datasetCount = "-";
    [ObservableProperty] private string _rowCount = "-";
    [ObservableProperty] private string _userCount = "-";

    public override Task InitializeAsync() => RunSafeAsync(async () =>
    {
        var stats = await _datasets.GetStatsAsync();
        DatasetCount = stats.DatasetCount.ToString("N0");
        RowCount = stats.RowCount.ToString("N0");
        UserCount = (await _users.CountAsync()).ToString("N0");

        RecentActivity.Clear();
        foreach (var e in await _audit.RecentAsync(12))
            RecentActivity.Add(new ActivityRow(e.TimestampUtc.ToLocalTime().ToString("g"), e.Username ?? "-", e.Action, e.Details ?? string.Empty));
    });

    [RelayCommand] private void GoToProduction() => _navigation.NavigateTo<BulkGenerationViewModel>();
    [RelayCommand] private void GoToDesigner() => _navigation.NavigateTo<DesignerViewModel>();
    [RelayCommand] private void GoToCardData() => _navigation.NavigateTo<CardDataViewModel>();
    [RelayCommand] private void GoToData() => _navigation.NavigateTo<DataViewModel>();
    [RelayCommand] private void GoToBarcodes() => _navigation.NavigateTo<BarcodeViewModel>();
    [RelayCommand] private void GoToImages() => _navigation.NavigateTo<ImageViewModel>();
    [RelayCommand] private void GoToWeb() => _navigation.NavigateTo<WebServicesViewModel>();
}
