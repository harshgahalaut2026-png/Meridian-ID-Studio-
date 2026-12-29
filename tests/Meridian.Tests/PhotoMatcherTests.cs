using Meridian.Core.Batch;
using Xunit;

namespace Meridian.Tests;

public class PhotoMatcherTests
{
    [Fact]
    public void Assigns_only_unambiguous_matches()
    {
        var plan = PhotoMatcher.Plan(new[] { "A1", "a2", "A3", "A4", "A4", "" },
            new[] { "a1.JPG", "A2.png", "A2.jpg", "A4.jpg", "zz.png", "notes.txt" });

        Assert.Equal(new[]
        {
            PhotoMatchStatus.Matched, PhotoMatchStatus.SeveralPhotos, PhotoMatchStatus.NoPhoto,
            PhotoMatchStatus.DuplicateIdentifier, PhotoMatchStatus.DuplicateIdentifier, PhotoMatchStatus.EmptyIdentifier
        }, plan.Matches.Select(m => m.Status));
        Assert.Equal("a1.JPG", plan.Matches[0].File);
        Assert.All(plan.Matches.Skip(1), m => Assert.Null(m.File));
        Assert.Equal(new[] { "zz.png" }, plan.UnusedFiles);
    }
}
