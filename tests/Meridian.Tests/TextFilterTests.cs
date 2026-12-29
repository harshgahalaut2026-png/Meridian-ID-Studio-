using Meridian.Core.Records;
using Xunit;

namespace Meridian.Tests;

public sealed class TextFilterTests
{
    [Theory]
    [InlineData("{{V|prefix:ID-}}", "7", "ID-7")]
    [InlineData("{{V|prefix:\"No. \"}}", "7", "No. 7")]
    [InlineData("{{V|suffix: yrs}}", "7", "7 yrs")]
    [InlineData("{{V|prefix:ID-}}", "", "")]
    [InlineData("{{V|if:s=STAFF}}", " S ", "STAFF")]
    [InlineData("{{V|if:S=STAFF}}", "T", "T")]
    [InlineData("{{V|if:=N/A}}", "", "N/A")]
    public void Filters_apply(string template, string value, string expected) =>
        Assert.Equal(expected, TextTemplate.Resolve(template, _ => value));
}
