using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Meridian.Desktop.Helpers;
using Meridian.Desktop.ViewModels;

namespace Meridian.Desktop.Views;

public partial class DesignerView : UserControl
{
    public DesignerView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is not DesignerViewModel vm) return;
        vm.SetViewport(Scroller.ActualWidth, Scroller.ActualHeight);
        vm.EnsureInitialFit();
        Designer.Focus();
    }

    /// <summary>File shortcuts work from anywhere on the page; Enter applies a single-line box.</summary>
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        var modifiers = Keyboard.Modifiers;
        if (e.Key == Key.Enter && e.OriginalSource is TextBox { AcceptsReturn: false })
            FocusCommit.CommitFocusedText();
        else if ((modifiers & ModifierKeys.Control) != 0 && e.Key is Key.S or Key.O or Key.N)
        {
            FocusCommit.CommitFocusedText();
            e.Handled = Designer.HandleShortcut(e.Key, modifiers);
        }
    }

    /// <summary>Editing shortcuts after a toolbar or layer-list click. Text and drop-down boxes keep their own keys.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.OriginalSource is TextBoxBase or ComboBox or ComboBoxItem) return;
        e.Handled = Designer.HandleShortcut(e.Key, Keyboard.Modifiers);
    }

    private void OnScrollerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (DataContext is DesignerViewModel vm) vm.SetViewport(e.NewSize.Width, e.NewSize.Height);
    }
}
