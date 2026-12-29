using Meridian.Core.Design;
using Meridian.Core.Projects;
using Xunit;

namespace Meridian.Tests;

public class ProjectSessionTests
{
    private static ProjectSession Make(TempDir dir) => new(
        new DesignEditor(),
        new AutosaveManager(dir.File("recovery")),
        new RecentProjectsStore(dir.File("recent.json")),
        dir.File("assets"),
        "1.2.3");

    private static TextElement Text(string name) => new() { Name = name, X = 5, Y = 5, Width = 30, Height = 8 };

    [Fact]
    public void A_new_session_is_clean_becomes_dirty_on_edit_and_clean_again_on_undo()
    {
        using var dir = new TempDir();
        var s = Make(dir);
        Assert.False(s.IsDirty);
        Assert.Equal(ProjectSession.DefaultName, s.Name);
        Assert.Null(s.FilePath);

        s.Editor.Add(Text("A"));
        Assert.True(s.IsDirty);
        s.Editor.Undo();
        Assert.False(s.IsDirty);
    }

    [Fact]
    public void Save_without_a_path_is_refused_and_SaveAs_appends_the_extension()
    {
        using var dir = new TempDir();
        var s = Make(dir);
        Assert.Throws<InvalidOperationException>(() => s.Save());

        s.Editor.Add(Text("A"));
        s.SaveAs(dir.File("badge"));
        Assert.Equal(dir.File("badge.meridian"), s.FilePath);
        Assert.True(File.Exists(dir.File("badge.meridian")));
        Assert.Equal("badge", s.Name);
        Assert.False(s.IsDirty);
        Assert.Equal(new[] { dir.File("badge.meridian") }, s.Recent.Select(r => r.Path));
    }

    [Fact]
    public void Edits_after_saving_make_it_dirty_and_Save_writes_them()
    {
        using var dir = new TempDir();
        var s = Make(dir);
        s.Editor.Add(Text("A"));
        s.SaveAs(dir.File("p.meridian"));

        s.Editor.Add(Text("B"));
        Assert.True(s.IsDirty);
        s.Save();
        Assert.False(s.IsDirty);

        var reopened = Make(dir);
        reopened.Open(dir.File("p.meridian"));
        Assert.Equal(new[] { "A", "B" }, reopened.Editor.ActiveSurface.Elements.Select(e => e.Name));
    }

    [Fact]
    public void Open_loads_design_sets_path_clean_state_and_recent_entry()
    {
        using var dir = new TempDir();
        var writer = Make(dir);
        writer.Editor.Add(Text("A"));
        writer.Editor.SwitchSide(CardSide.Back);
        writer.Editor.Add(Text("Back"));
        writer.Editor.SetOrientation(CardOrientation.Portrait);
        writer.SaveAs(dir.File("p.meridian"));

        var s = Make(dir);
        var result = s.Open(dir.File("p.meridian"));
        Assert.Empty(result.Warnings);
        Assert.Equal(dir.File("p.meridian"), s.FilePath);
        Assert.False(s.IsDirty);
        Assert.Equal(CardOrientation.Portrait, s.Editor.Design.Size.Orientation);
        Assert.Single(s.Editor.Design.Front.Elements);
        Assert.Single(s.Editor.Design.Back.Elements);
        Assert.False(s.Editor.CanUndo);
    }

    [Fact]
    public void Opening_a_bad_file_leaves_the_current_project_untouched()
    {
        using var dir = new TempDir();
        var s = Make(dir);
        s.Editor.Add(Text("keep me"));
        File.WriteAllText(dir.File("bad.meridian"), "garbage");
        Assert.Throws<ProjectFormatException>(() => s.Open(dir.File("bad.meridian")));
        Assert.Single(s.Editor.ActiveSurface.Elements);
        Assert.True(s.IsDirty);
        Assert.Null(s.FilePath);
    }

    [Fact]
    public void NewProject_resets_everything()
    {
        using var dir = new TempDir();
        var s = Make(dir);
        s.Editor.Add(Text("A"));
        s.SaveAs(dir.File("p.meridian"));
        s.NewProject(CardSize.A7);
        Assert.Null(s.FilePath);
        Assert.Equal(ProjectSession.DefaultName, s.Name);
        Assert.False(s.IsDirty);
        Assert.Equal(CardSize.A7, s.Editor.Design.Size);
        Assert.Empty(s.Editor.Design.Front.Elements);
    }

    [Fact]
    public void Embedded_images_survive_save_delete_original_and_reopen_in_a_fresh_session()
    {
        using var dir = new TempDir();
        var image = dir.File("photo.png");
        File.WriteAllBytes(image, new byte[] { 1, 2, 3 });
        var s = Make(dir);
        s.Editor.Add(new ImageElement { AssetPath = image, Width = 20, Height = 20 });
        s.SaveAs(dir.File("p.meridian"));
        File.Delete(image);

        var fresh = Make(dir);
        fresh.Open(dir.File("p.meridian"));
        var loaded = Assert.IsType<ImageElement>(fresh.Editor.ActiveSurface.Elements.Single());
        Assert.True(File.Exists(loaded.AssetPath));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(loaded.AssetPath!));
        Assert.False(fresh.IsDirty);

        fresh.SaveAs(dir.File("copy.meridian"));   // saving again from the extracted cache must keep the image
        var third = Make(dir);
        third.Open(dir.File("copy.meridian"));
        Assert.True(File.Exists(((ImageElement)third.Editor.ActiveSurface.Elements.Single()).AssetPath));
    }

    [Fact]
    public void Autosave_only_writes_when_dirty_and_cleans_up_after_saving_or_ending_the_session()
    {
        using var dir = new TempDir();
        var s = Make(dir);
        Assert.False(s.AutosaveIfDirty());

        s.Editor.Add(Text("A"));
        Assert.True(s.AutosaveIfDirty());
        Assert.Single(Directory.GetFiles(dir.File("recovery"), "*.snapshot.meridian"));

        s.SaveAs(dir.File("p.meridian"));   // saving removes the snapshot
        Assert.Empty(Directory.GetFiles(dir.File("recovery"), "*.snapshot.meridian"));

        s.Editor.Add(Text("B"));
        s.AutosaveIfDirty();
        s.EndSession();                      // clean exit removes it too
        Assert.Empty(Directory.GetFiles(dir.File("recovery"), "*.snapshot.meridian"));
    }

    [Fact]
    public void A_crashed_session_can_be_recovered_by_a_later_session()
    {
        using var dir = new TempDir();
        var crashed = Make(dir);
        crashed.Editor.Add(Text("saved part"));
        crashed.SaveAs(dir.File("work.meridian"));
        crashed.Editor.Add(Text("unsaved part"));
        Assert.True(crashed.AutosaveIfDirty());
        // ... the application crashes here: no EndSession()

        Assert.Empty(crashed.FindRecoverable());   // a session never offers its own snapshot

        var next = Make(dir);
        var found = Assert.Single(next.FindRecoverable());
        Assert.Equal(dir.File("work.meridian"), found.OriginalPath);

        var result = next.Recover(found);
        Assert.Empty(result.Warnings);
        Assert.Equal(new[] { "saved part", "unsaved part" }, next.Editor.ActiveSurface.Elements.Select(e => e.Name));
        Assert.Equal(dir.File("work.meridian"), next.FilePath);
        Assert.True(next.IsDirty);

        // the old snapshot is gone, but the recovered work is protected again under the new session
        var third = Make(dir);
        var again = Assert.Single(third.FindRecoverable());
        Assert.Equal(next.SessionId, again.SessionId);

        next.Save();
        Assert.False(next.IsDirty);
        Assert.Empty(Make(dir).FindRecoverable());
    }

    [Fact]
    public void Discarding_a_recoverable_snapshot_removes_it()
    {
        using var dir = new TempDir();
        var crashed = Make(dir);
        crashed.Editor.Add(Text("A"));
        crashed.AutosaveIfDirty();

        var next = Make(dir);
        next.DiscardRecoverable(Assert.Single(next.FindRecoverable()));
        Assert.Empty(next.FindRecoverable());
    }
}
