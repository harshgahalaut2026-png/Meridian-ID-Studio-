using Meridian.Core.Design;
using Meridian.Core.Projects;
using Meridian.Core.Records;
using Xunit;

namespace Meridian.Tests;

public sealed class TenStudentWorkflowTests
{
    private static readonly string[] Names =
        { "Aarav Mehta", "Diya Sharma", "Kabir Verma", "Anaya Singh", "Ishaan Gupta", "Meera Patel", "Reyansh Kumar", "Sara Khan", "Advik Joshi", "Aadhya Rao" };

    [Fact]
    public async Task Front_and_back_bind_each_student_and_follow_mapping_changes()
    {
        var root = Directory.CreateTempSubdirectory("meridian-ten").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "Photos"));
            var csv = "RollNo,Name,Photo\n";
            for (var i = 0; i < 10; i++)
            {
                File.WriteAllBytes(Path.Combine(root, "Photos", $"student_{i + 1:000}.jpg"), new byte[] { 1 });
                csv += $"TEST{101 + i},{Names[i]},Photos/student_{i + 1:000}.jpg\n";
            }
            var file = Path.Combine(root, "students.csv");
            File.WriteAllText(file, csv);

            var editor = new DesignEditor();
            var project = new ProjectSession(editor, new AutosaveManager(Path.Combine(root, "recovery")),
                new RecentProjectsStore(Path.Combine(root, "recent.json")), Path.Combine(root, "assets"), "1.2.3");
            var data = new CardDataSession(project);
            await data.LoadFileAsync(file);

            Assert.True(data.AddColumnToCard("Name"));
            Assert.True(data.AddColumnToCard("Photo"));
            Assert.False(data.AddColumnToCard("Name"));
            data.AutoSetup();   // fields already exist, so nothing is added
            Assert.Equal(2, editor.Design.Front.Elements.Count);

            editor.SwitchSide(CardSide.Back);
            editor.Add(new TextElement { Name = "Roll", Text = "{{RollNo}}", Width = 30, Height = 8 });

            // A field added to the design appears in the mapping plan used by Bulk Production.
            Assert.Equal(new[] { "Name", "Photo", "RollNo" }, data.GetPlan().Entries.Select(e => e.Field).OrderBy(f => f));

            for (var i = 0; i < 10; i++)
            {
                data.SelectRecord(i);
                var card = data.GetPreview().Card!.Design;
                Assert.Equal(Names[i], card.Front.Elements.OfType<TextElement>().Single().Text);
                Assert.Equal($"student_{i + 1:000}.jpg", Path.GetFileName(card.Front.Elements.OfType<ImageElement>().Single().AssetPath));
                Assert.Equal($"TEST{101 + i}", card.Back.Elements.OfType<TextElement>().Single().Text);
            }

            // A mapping changed from Bulk Production changes what the Designer preview shows.
            data.SetColumn("Name", "RollNo");
            Assert.Equal("TEST110", data.GetPreview().Card!.Design.Front.Elements.OfType<TextElement>().Single().Text);
        }
        finally { Directory.Delete(root, true); }
    }
}
