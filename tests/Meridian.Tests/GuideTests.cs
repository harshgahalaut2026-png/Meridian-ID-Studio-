using Meridian.Core.Design;
using Xunit;

namespace Meridian.Tests;

public sealed class GuideTests
{
    [Fact]
    public void Guides_can_be_added_snapped_to_removed_and_undone()
    {
        var editor = new DesignEditor(CardDesign.Create(new CardSize(80, 50)));
        editor.SetGuide(vertical: true, -1, 23);
        var snap = SnapEngine.Snap(new RectD(22.5, 10, 5, 5), Array.Empty<RectD>(), editor.Design.Size,
            new SnapOptions(false, false, false, 1, 1) { GuidesX = editor.ActiveSurface.VerticalGuidesMm });
        Assert.Equal(0.5, snap.Dx, 6);

        editor.SetGuide(vertical: true, 0, -5);   // dragged off the card
        Assert.Empty(editor.ActiveSurface.VerticalGuidesMm);
        editor.Undo();
        Assert.Equal(new[] { 23.0 }, editor.ActiveSurface.VerticalGuidesMm);
    }
}
