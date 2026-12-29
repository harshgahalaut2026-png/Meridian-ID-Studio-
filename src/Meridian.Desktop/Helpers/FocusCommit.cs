using System.Windows.Controls;
using System.Windows.Input;

namespace Meridian.Desktop.Helpers;

/// <summary>
/// Text boxes write to the view model when they lose focus. Keyboard save and window close do not move focus,
/// so they call this first; otherwise the value just typed would not be saved.
/// </summary>
internal static class FocusCommit
{
    public static void CommitFocusedText()
    {
        if (Keyboard.FocusedElement is not TextBox box) return;
        if (box.TemplatedParent is ComboBox combo) combo.GetBindingExpression(ComboBox.TextProperty)?.UpdateSource();
        else box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
    }
}
