using System.Text.Json;
using Meridian.Core.Design;
using Xunit;

namespace Meridian.Tests;

public sealed class TextBoxStyleTests
{
    [Fact]
    public void Box_style_and_spacing_survive_serialization()
    {
        var text = new TextElement { LineSpacing = 1.5, LetterSpacingPt = 2, BoxFillHex = "#FFEEDD", BoxBorderHex = "#000000", BoxBorderWidthMm = 0.4, BoxCornerRadiusMm = 2 };
        var copy = JsonSerializer.Deserialize<TextElement>(JsonSerializer.Serialize(text))!;
        Assert.Equal(text, copy);
    }
}
