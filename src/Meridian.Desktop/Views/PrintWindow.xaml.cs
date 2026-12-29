using System.Windows;
using Meridian.Desktop.ViewModels;

namespace Meridian.Desktop.Views;

public partial class PrintWindow : Window
{
    public PrintWindow(PrintViewModel vm)
    {
        InitializeComponent();
        DataContext = vm;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();
}
