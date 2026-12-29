using System.Collections.ObjectModel;
using System.Data;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Meridian.Core.Abstractions;
using Meridian.Core.Models;
using Meridian.Desktop.Helpers;
using Meridian.Desktop.Services;

namespace Meridian.Desktop.ViewModels;

public sealed partial class DataViewModel : ViewModelBase
{
    private const int MaxDisplayedRows = 5000;
    private readonly IDatasetRepository _datasets;
    private readonly ISpreadsheetService _spreadsheets;
    private readonly IAuditRepository _audit;
    private readonly ISessionContext _session;
    private readonly IDialogService _dialogs;
    private TabularData? _table;
    private bool _suppressLoad;

    public DataViewModel(IDatasetRepository datasets, ISpreadsheetService spreadsheets, IAuditRepository audit,
        ISessionContext session, IDialogService dialogs)
    {
        _datasets = datasets; _spreadsheets = spreadsheets; _audit = audit; _session = session; _dialogs = dialogs;
    }

    public ObservableCollection<DatasetInfo> Datasets { get; } = new();

    [ObservableProperty] private DatasetInfo? _selectedDataset;
    [ObservableProperty] private string _searchText = string.Empty;
    [ObservableProperty] private DataView? _tableView;
    [ObservableProperty] private string _countText = "No dataset selected";

    public override Task InitializeAsync() => RunSafeAsync(() => ReloadAsync(null));

    private async Task ReloadAsync(long? selectId)
    {
        var list = await _datasets.ListAsync();
        Datasets.Clear();
        foreach (var d in list) Datasets.Add(d);
        _suppressLoad = true; // we load explicitly below; the change handler is only for user selection
        SelectedDataset = Datasets.FirstOrDefault(d => d.Id == selectId) ?? Datasets.FirstOrDefault();
        _suppressLoad = false;
        if (SelectedDataset is null) { _table = null; TableView = null; CountText = "No datasets yet. Import a spreadsheet to begin."; return; }
        await LoadTableAsync(SelectedDataset);
    }

    private async Task LoadTableAsync(DatasetInfo dataset)
    {
        var table = await _datasets.GetTableAsync(dataset.Id);
        if (SelectedDataset?.Id != dataset.Id) return; // the user picked another dataset while this one loaded
        _table = table;
        ApplyFilter();
    }

    partial void OnSelectedDatasetChanged(DatasetInfo? value)
    {
        if (_suppressLoad || value is null) return;
        _table = null; // never show or export the previous dataset's rows under the new name
        TableView = null;
        _ = LoadSelectedAsync(value);
    }

    // not RunSafeAsync: it ignores calls while busy, which would drop this selection
    private async Task LoadSelectedAsync(DatasetInfo dataset)
    {
        try
        {
            ErrorMessage = null;
            await LoadTableAsync(dataset);
        }
        catch (Exception ex)
        {
            Serilog.Log.Error(ex, "Loading a dataset failed");
            ErrorMessage = ex.Message;
        }
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    private void ApplyFilter()
    {
        if (_table is null) return;
        var term = SearchText.Trim();
        var rows = term.Length == 0
            ? _table.Rows
            : _table.Rows.Where(r => r.Any(c => c.Contains(term, StringComparison.OrdinalIgnoreCase))).ToList();
        TableView = DataTableBuilder.Build(_table.Columns, rows.Take(MaxDisplayedRows)).DefaultView;
        CountText = rows.Count > MaxDisplayedRows
            ? $"Showing first {MaxDisplayedRows:N0} of {rows.Count:N0} matching rows ({_table.Rows.Count:N0} total)"
            : $"{rows.Count:N0} of {_table.Rows.Count:N0} rows";
    }

    [RelayCommand]
    private Task ImportAsync()
    {
        var path = _dialogs.PickOpenFile("Spreadsheets (*.xlsx;*.xls;*.csv)|*.xlsx;*.xls;*.csv|All files (*.*)|*.*");
        if (path is null) return Task.CompletedTask;
        return RunSafeAsync(async () =>
        {
            var data = await _spreadsheets.ImportAsync(path);
            var id = await _datasets.CreateAsync(Path.GetFileNameWithoutExtension(path), Path.GetFileName(path), data.Columns, data.Rows);
            await _audit.AddAsync(_session.CurrentUser?.Username, "data.import", $"{Path.GetFileName(path)}: {data.Rows.Count} rows");
            await ReloadAsync(id);
            StatusMessage = $"Imported {data.Rows.Count:N0} rows.";
        }, "Importing...");
    }

    [RelayCommand]
    private Task ExportAsync()
    {
        if (SelectedDataset is null || _table is null) return Task.CompletedTask;
        var path = _dialogs.PickSaveFile("Excel workbook (*.xlsx)|*.xlsx|CSV (*.csv)|*.csv", SelectedDataset.Name);
        if (path is null) return Task.CompletedTask;
        var table = _table;
        var name = SelectedDataset.Name;
        return RunSafeAsync(async () =>
        {
            await _spreadsheets.ExportAsync(table, path);
            await _audit.AddAsync(_session.CurrentUser?.Username, "data.export", $"{name} -> {Path.GetFileName(path)}");
            StatusMessage = "Export complete.";
        }, "Exporting...");
    }

    [RelayCommand]
    private Task DeleteAsync()
    {
        if (SelectedDataset is null) return Task.CompletedTask;
        var dataset = SelectedDataset;
        if (!_dialogs.Confirm("Delete dataset", $"Delete '{dataset.Name}' and all of its rows? This cannot be undone.")) return Task.CompletedTask;
        return RunSafeAsync(async () =>
        {
            await _datasets.DeleteAsync(dataset.Id);
            await _audit.AddAsync(_session.CurrentUser?.Username, "data.delete", dataset.Name);
            await ReloadAsync(null);
        });
    }
}
