using System.Windows.Controls;

namespace Meridian.Desktop.Views;

public partial class CardDataView : UserControl
{
    public CardDataView() => InitializeComponent();

    // Columns are bound as n, c0, c1, ...; show the original header text (underscores escaped for WPF access keys).
    private void OnAutoGeneratingColumn(object? sender, DataGridAutoGeneratingColumnEventArgs e)
    {
        if (sender is DataGrid { ItemsSource: System.Data.DataView view } && view.Table?.Columns[e.PropertyName] is { } column)
            e.Column.Header = column.Caption.Replace("_", "__");
    }

    // Keep the chosen record visible when it changes through Previous / Next / Go to.
    private void OnGridSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RecordsGrid.SelectedItem is not null) RecordsGrid.ScrollIntoView(RecordsGrid.SelectedItem);
    }
}
