using Meridian.Core.Design;
using Meridian.Core.Printing;
using Xunit;

namespace Meridian.Tests;

public sealed class CalibrationTests
{
    [Fact]
    public void Each_side_has_its_own_offset()
    {
        var s = new SheetSettings { FrontOffsetXMm = 1, BackOffsetYMm = -2 };
        Assert.Equal((1d, 0d), s.OffsetFor(CardSide.Front));
        Assert.Equal((0d, -2d), s.OffsetFor(CardSide.Back));
    }
}
