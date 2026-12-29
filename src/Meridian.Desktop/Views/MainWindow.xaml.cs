using System.ComponentModel;
using System.Windows;
using Meridian.Desktop.ViewModels;

namespace Meridian.Desktop.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;

    public MainWindow(MainViewModel vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _vm.LeaveConfirmed) return;
        e.Cancel = true;   // saving is asynchronous: decide first, then close again
        Dispatcher.BeginInvoke(new Action(async () =>
        {
            try { if (await _vm.ConfirmLeaveAsync()) Close(); }
            catch (Exception ex)
            {
                Serilog.Log.Error(ex, "Closing failed");
                MessageBox.Show("Meridian could not finish closing: " + ex.Message, "Meridian");
            }
        }));
    }
}
