using Meridian.Core.Design;
using Xunit;

namespace Meridian.Tests;

public sealed class EditorRegressionTests
{
    private static DesignEditor NewEditor() => new(CardDesign.Create(new CardSize(80, 50)));

    [Fact]
    public void Copying_nothing_keeps_the_clipboard()
    {
        var editor = NewEditor();
        var a = editor.Add(new TextElement());
        editor.Copy(new[] { a.Id });
        Assert.Equal(0, editor.Copy(Array.Empty<Guid>()));
        Assert.Equal(1, editor.ClipboardCount);
    }

    [Fact]
    public void Undo_is_ignored_during_a_drag_batch()
    {
        var editor = NewEditor();
        editor.Add(new TextElement());
        using (editor.BeginBatch()) Assert.False(editor.Undo());
        Assert.True(editor.Undo());
    }

    [Fact]
    public void Shrinking_the_card_drops_outside_guides_in_one_step()
    {
        var editor = NewEditor();
        editor.SetGuide(true, -1, 70);
        editor.SetCardSize(new CardSize(60, 50));
        Assert.Empty(editor.ActiveSurface.VerticalGuidesMm);
        editor.Undo();
        Assert.Single(editor.ActiveSurface.VerticalGuidesMm);
    }
}
