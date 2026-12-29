using Meridian.Core.Design;
using Meridian.Core.Rendering;
using Xunit;

namespace Meridian.Tests;

public sealed class TextEstimateTests
{
    [Fact]
    public void Long_text_is_reported_and_fits_when_scaled_down()
    {
        var text = new TextElement { Text = "A very long employee name", Width = 25, Height = 5, Wrap = false };
        Assert.False(SvgCardWriter.EstimateFits(text));
        Assert.True(SvgCardWriter.EstimateFits(text, 0.4));
    }
}
