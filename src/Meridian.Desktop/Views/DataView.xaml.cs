using System.Windows.Controls;

namespace Meridian.Desktop.Views;

public partial class DataView : UserControl
{
    public DataView() => InitializeComponent();

    // Columns are bound as c0, c1, ...; show the original header text (underscores escaped for WPF access keys).
    private void OnAutoGeneratingColumn(object? sender, DataGridAutoGeneratingColumnEventArgs e)
    {
        if (sender is DataGrid { ItemsSource: System.Data.DataView view } && view.Table?.Columns[e.PropertyName] is { } column)
            e.Column.Header = column.Caption.Replace("_", "__");
    }
}
