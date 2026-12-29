using System.Windows;
using System.Windows.Controls;
using Meridian.Desktop.ViewModels;

namespace Meridian.Desktop.Views;

public partial class SettingsView : UserControl
{
    public SettingsView() => InitializeComponent();

    private void OnTokenChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is SettingsViewModel vm) vm.ApiTokenInput = ((PasswordBox)sender).Password;
    }
}
