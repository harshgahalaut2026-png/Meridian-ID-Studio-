using Meridian.Core.Design;
using Xunit;

namespace Meridian.Tests;

public sealed class TextFitTests
{
    [Fact]
    public void Scale_shrinks_only_as_needed()
    {
        Assert.Equal(1, TextFit.Scale(12, _ => true));
        Assert.InRange(TextFit.Scale(12, s => s <= 0.5), 0.49, 0.5);
        Assert.Equal(TextFit.MinFontPt / 12, TextFit.Scale(12, _ => false), 6);
    }
}
