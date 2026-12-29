using Meridian.Core.Batch;
using Meridian.Core.Models;
using Xunit;

namespace Meridian.Tests;

public class OverrideTests
{
    private static readonly string[] Columns = { "Roll", "Name" };

    [Fact]
    public void A_correction_follows_its_row_persists_and_leaves_the_source_alone()
    {
        using var dir = new TempDir();
        var asha = new[] { "1", "Asha" };
        var ravi = new[] { "2", "Ravi" };
        new RecordOverrides(dir.File("o.json")).Set(Columns, ravi, new Dictionary<string, string> { ["Name"] = "Ravi K" });

        var sorted = new TabularData(Columns, new[] { ravi, asha });
        var applied = new RecordOverrides(dir.File("o.json")).Apply(sorted);

        Assert.Equal("Ravi K", applied.Rows[0][1]);
        Assert.Equal("Asha", applied.Rows[1][1]);
        Assert.Equal("Ravi", ravi[1]);
    }

    [Fact]
    public void Setting_the_original_values_removes_the_correction()
    {
        var overrides = new RecordOverrides();
        var row = new[] { "1", "Asha" };
        overrides.Set(Columns, row, new Dictionary<string, string> { ["Name"] = "X" });
        overrides.Set(Columns, row, new Dictionary<string, string> { ["Name"] = "Asha" });
        Assert.Null(overrides.For(row));
    }

    [Fact]
    public void Mapping_profiles_survive_a_reload()
    {
        using var dir = new TempDir();
        new MappingProfiles(dir.File("p.json")).Save("School", new Dictionary<string, string> { ["Name"] = "Student Name" });
        Assert.Equal("Student Name", new MappingProfiles(dir.File("p.json")).Get("School")!["Name"]);
    }
}
