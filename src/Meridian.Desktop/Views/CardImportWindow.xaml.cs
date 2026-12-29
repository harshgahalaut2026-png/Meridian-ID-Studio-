using System.ComponentModel;
using System.Windows;
using Meridian.Desktop.ViewModels;

namespace Meridian.Desktop.Views;

public partial class CardImportWindow : Window
{
    public CardImportWindow()
    {
        InitializeComponent();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // closing halfway through an import would leave the caller's list out of date
        if (DataContext is CardImportViewModel { IsBusy: true }) e.Cancel = true;
        base.OnClosing(e);
    }
}
