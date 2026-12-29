using Meridian.Core.Records;
using Xunit;

namespace Meridian.Tests;

public sealed class ImageLinkTests
{
    [Fact]
    public void A_link_out_of_the_image_folder_is_refused()
    {
        using var images = new TempDir();
        using var outside = new TempDir();
        Directory.CreateSymbolicLink(Path.Combine(images.Path, "out"), outside.Path);
        Assert.Null(RecordBinder.SafeImagePath(images.Path, "out/a.png"));
        Assert.NotNull(RecordBinder.SafeImagePath(images.Path, "a.png"));
    }
}
