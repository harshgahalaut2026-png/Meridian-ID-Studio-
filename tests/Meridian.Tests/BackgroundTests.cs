using Meridian.Core.Design;
using Xunit;

namespace Meridian.Tests;

public sealed class BackgroundTests
{
    [Fact]
    public void Background_keeps_proportions_sits_behind_and_undoes_in_one_step()
    {
        var editor = new DesignEditor(CardDesign.Create(new CardSize(80, 50)));
        editor.Add(new TextElement { Width = 20, Height = 8 });

        var bg = editor.AddBackground("card.png", 1000, 1000);

        Assert.Equal((50d, 50d, 15d, 0d), (bg.Width, bg.Height, bg.X, bg.Y));
        Assert.True(bg.Locked);
        Assert.Equal(bg.Id, editor.ActiveSurface.Elements[0].Id);
        editor.Undo();
        Assert.Single(editor.ActiveSurface.Elements);
    }
}
