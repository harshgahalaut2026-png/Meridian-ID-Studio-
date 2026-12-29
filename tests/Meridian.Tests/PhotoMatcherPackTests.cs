using Meridian.Core.Records;
using Xunit;

namespace Meridian.Tests;

public sealed class PhotoMatcherPackTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("meridian-photos").FullName;

    public PhotoMatcherPackTests()
    {
        for (var i = 1; i <= 10; i++) File.WriteAllBytes(Path.Combine(_dir, $"student_{i:000}.jpg"), new byte[] { 1 });
    }

    [Theory]
    [InlineData("STUDENT_001.JPG")]
    [InlineData("student 001.jpg")]
    [InlineData("student-001")]
    public void Variants_match_only_that_student(string value) =>
        Assert.Equal("student_001.jpg", Path.GetFileName(Assert.Single(PhotoMatcher.Candidates(Path.Combine(_dir, value)))));

    [Theory]
    [InlineData("student_011.jpg")]
    [InlineData("student_01.jpg")]
    [InlineData("student_001.png")]
    public void Wrong_names_match_nothing(string value) =>
        Assert.Empty(PhotoMatcher.Candidates(Path.Combine(_dir, value)));

    public void Dispose() => Directory.Delete(_dir, true);
}
