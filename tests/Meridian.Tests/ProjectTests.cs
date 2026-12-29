using System.Collections.Immutable;
using System.IO.Compression;
using System.Text;
using Meridian.Core.Barcode;
using Meridian.Core.Design;
using Meridian.Core.Projects;
using Xunit;

namespace Meridian.Tests;

internal static class ProjectSamples
{
    public static MeridianProject Sample(string? imagePath = null)
    {
        var group = Guid.NewGuid();
        var front = new DesignSurface
        {
            BackgroundColorHex = "#F0F4FF",
            Elements = ImmutableList.Create<DesignElement>(
                new TextElement
                {
                    Name = "Name", X = 5, Y = 5, Width = 40, Height = 8, Text = "Jane Doe - \u00DCn\u00EFcode \u2713", Bold = true, Italic = true,
                    Underline = true, FontFamily = "Arial", FontSizePt = 12.5, ColorHex = "#112233", HorizontalAlign = HorizontalAlign.Center,
                    VerticalAlign = VerticalAlign.Middle, RotationDeg = 15, BoundField = "FullName", GroupId = group
                },
                new ShapeElement { Name = "Badge", Shape = ShapeKind.Ellipse, X = 50, Y = 5, Width = 20, Height = 20, FillColorHex = "#DDEEFF", StrokeWidthMm = 0.5, Locked = true, GroupId = group },
                new BarcodeElement { Name = "QR", Symbology = BarcodeSymbology.Qr, ErrorCorrection = QrErrorCorrection.High, Content = "HELLO", X = 5, Y = 20, Width = 20, Height = 20 },
                new ImageElement { Name = "Photo", AssetPath = imagePath, Fit = ImageFit.Fill, CropLeft = 0.1, BorderColorHex = "#FF0000", BorderWidthMm = 0.4, X = 30, Y = 30, Width = 25, Height = 30 })
        };
        var back = new DesignSurface
        {
            Elements = ImmutableList.Create<DesignElement>(
                new BarcodeElement { Name = "Code", Symbology = BarcodeSymbology.Code128, Content = "ABC-123", X = 5, Y = 5, Width = 50, Height = 15, ShowText = false },
                new TextElement { Name = "Terms", Text = "Property of ACME", X = 5, Y = 30, Width = 50, Height = 10 })
        };
        return new MeridianProject
        {
            Name = "Sample ID",
            Design = new CardDesign { Size = CardSize.Cr100.WithOrientation(CardOrientation.Portrait), Front = front, Back = back }
        };
    }

    public static MeridianProject WithImages(params string[] paths)
    {
        var elements = paths.Select((p, i) => (DesignElement)new ImageElement { AssetPath = p, X = i, Y = 0, Width = 10, Height = 10 }).ToImmutableList();
        return new MeridianProject { Design = CardDesign.Create(CardSize.Cr80) with { Front = new DesignSurface { Elements = elements } } };
    }

    public static string WriteZip(string path, string manifestJson, params (string Name, byte[] Data)[] extra)
    {
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        using (var w = new StreamWriter(zip.CreateEntry("project.json").Open(), new UTF8Encoding(false))) w.Write(manifestJson);
        foreach (var (name, data) in extra)
        {
            using var s = zip.CreateEntry(name).Open();
            s.Write(data, 0, data.Length);
        }
        return path;
    }
}

public class ProjectSerializerTests
{
    [Fact]
    public void Json_round_trip_is_lossless_and_keeps_element_types_and_ids()
    {
        var original = ProjectSamples.Sample();
        var json = ProjectSerializer.ToJson(original);
        var back = ProjectSerializer.FromJson(json);

        Assert.Equal(json, ProjectSerializer.ToJson(back));
        Assert.Equal(CardOrientation.Portrait, back.Design.Size.Orientation);
        Assert.Equal(67.0, back.Design.Size.WidthMm, 6);
        Assert.Equal(98.5, back.Design.Size.HeightMm, 6);
        Assert.Equal(4, back.Design.Front.Elements.Count);
        Assert.Equal(2, back.Design.Back.Elements.Count);
        Assert.Equal("#F0F4FF", back.Design.Front.BackgroundColorHex);

        var text = Assert.IsType<TextElement>(back.Design.Front.Elements[0]);
        Assert.Equal(original.Design.Front.Elements[0].Id, text.Id);
        Assert.Equal("Jane Doe - \u00DCn\u00EFcode \u2713", text.Text);
        Assert.True(text.Bold && text.Italic && text.Underline);
        Assert.Equal(12.5, text.FontSizePt, 6);
        Assert.Equal(HorizontalAlign.Center, text.HorizontalAlign);
        Assert.Equal("FullName", text.BoundField);
        Assert.Equal(15, text.RotationDeg, 6);

        var shape = Assert.IsType<ShapeElement>(back.Design.Front.Elements[1]);
        Assert.True(shape.Locked);
        Assert.Equal(text.GroupId, shape.GroupId);
        Assert.NotNull(text.GroupId);

        var qr = Assert.IsType<BarcodeElement>(back.Design.Front.Elements[2]);
        Assert.Equal(BarcodeSymbology.Qr, qr.Symbology);
        Assert.Equal(QrErrorCorrection.High, qr.ErrorCorrection);

        var image = Assert.IsType<ImageElement>(back.Design.Front.Elements[3]);
        Assert.Equal(ImageFit.Fill, image.Fit);
        Assert.Equal(0.1, image.CropLeft, 6);

        var code = Assert.IsType<BarcodeElement>(back.Design.Back.Elements[0]);
        Assert.False(code.ShowText);
    }

    [Fact]
    public void Json_is_readable_and_has_no_computed_noise()
    {
        var json = ProjectSerializer.ToJson(ProjectSamples.Sample());
        Assert.Contains("\"formatVersion\": 1", json);
        Assert.Contains("\"kind\": \"text\"", json);
        Assert.Contains("\"kind\": \"barcode\"", json);
        Assert.Contains("\"symbology\": \"qr\"", json);
        Assert.DoesNotContain("isValid", json);
        Assert.DoesNotContain("\"orientation\"", json);
    }

    [Fact]
    public void Newer_format_versions_are_rejected_with_a_helpful_message()
    {
        var json = ProjectSerializer.ToJson(ProjectSamples.Sample()).Replace("\"formatVersion\": 1", "\"formatVersion\": 99");
        var ex = Assert.Throws<ProjectFormatException>(() => ProjectSerializer.FromJson(json));
        Assert.Contains("newer version", ex.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json at all")]
    [InlineData("[1,2,3]")]
    [InlineData("{}")]
    [InlineData("{\"formatVersion\": \"abc\"}")]
    [InlineData("{\"formatVersion\": 0}")]
    public void Garbage_is_rejected_cleanly(string json) =>
        Assert.Throws<ProjectFormatException>(() => ProjectSerializer.FromJson(json));

    [Fact]
    public void Unknown_element_kinds_are_rejected_cleanly()
    {
        var json = ProjectSerializer.ToJson(ProjectSamples.Sample()).Replace("\"kind\": \"shape\"", "\"kind\": \"hologram\"");
        Assert.Throws<ProjectFormatException>(() => ProjectSerializer.FromJson(json));
    }
}

public class ProjectFileTests
{
    [Fact]
    public void Save_then_load_round_trips_the_whole_design()
    {
        using var dir = new TempDir();
        var path = dir.File("card.meridian");
        var project = ProjectSamples.Sample();
        var saved = ProjectFile.Save(project, path);
        Assert.Empty(saved.MissingAssets);

        var loaded = ProjectFile.Load(path, dir.File("assets"));
        Assert.Empty(loaded.Warnings);
        Assert.Equal(project.Design.Front.Elements.Select(e => e.Id), loaded.Project.Design.Front.Elements.Select(e => e.Id));
        Assert.Equal("Sample ID", loaded.Project.Name);
        Assert.Equal(project.Design.Size, loaded.Project.Design.Size);
        Assert.Equal(2, loaded.Project.Design.Back.Elements.Count);
    }

    [Fact]
    public void Images_are_embedded_deduplicated_and_survive_deleting_the_originals()
    {
        using var dir = new TempDir();
        var a = dir.File("a.png"); var b = dir.File("copy-of-a.png"); var c = dir.File("c.jpg");
        File.WriteAllBytes(a, new byte[] { 1, 2, 3, 4, 5 });
        File.WriteAllBytes(b, new byte[] { 1, 2, 3, 4, 5 });
        File.WriteAllBytes(c, new byte[] { 9, 9, 9 });

        var path = dir.File("p.meridian");
        var saved = ProjectFile.Save(ProjectSamples.WithImages(a, b, c), path);
        Assert.Equal(2, saved.EmbeddedAssets);   // a and its copy share one entry

        using (var zip = ZipFile.OpenRead(path))
            Assert.Equal(2, zip.Entries.Count(e => e.FullName.StartsWith("assets/")));

        File.Delete(a); File.Delete(b); File.Delete(c);
        var loaded = ProjectFile.Load(path, dir.File("extracted"));
        var images = loaded.Project.Design.Front.Elements.OfType<ImageElement>().ToList();
        Assert.Equal(3, images.Count);
        Assert.All(images, i => Assert.True(File.Exists(i.AssetPath)));
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, File.ReadAllBytes(images[0].AssetPath!));
        Assert.Equal(images[0].AssetPath, images[1].AssetPath);
        Assert.Equal(new byte[] { 9, 9, 9 }, File.ReadAllBytes(images[2].AssetPath!));
        Assert.Empty(loaded.Warnings);
    }

    [Fact]
    public void Missing_images_are_reported_and_the_reference_is_kept()
    {
        using var dir = new TempDir();
        var missing = dir.File("gone.png");
        var path = dir.File("p.meridian");
        var saved = ProjectFile.Save(ProjectSamples.WithImages(missing), path);
        Assert.Equal(new[] { missing }, saved.MissingAssets);
        Assert.Equal(0, saved.EmbeddedAssets);

        var loaded = ProjectFile.Load(path, dir.File("x"));
        var image = loaded.Project.Design.Front.Elements.OfType<ImageElement>().Single();
        Assert.Equal(missing, image.AssetPath);
        Assert.Contains(loaded.Issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("not found"));
    }

    [Fact]
    public void Overwriting_replaces_the_file_atomically_and_leaves_no_temp_files()
    {
        using var dir = new TempDir();
        var path = dir.File("p.meridian");
        ProjectFile.Save(ProjectSamples.Sample(), path);
        ProjectFile.Save(ProjectSamples.Sample() with { Name = "Second" }, path);
        Assert.Equal("Second", ProjectFile.Load(path, dir.File("x")).Project.Name);
        Assert.Empty(Directory.GetFiles(dir.Path, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void Non_archives_and_archives_without_a_manifest_are_rejected()
    {
        using var dir = new TempDir();
        var notZip = dir.File("fake.meridian");
        File.WriteAllText(notZip, "this is not a zip file");
        Assert.Throws<ProjectFormatException>(() => ProjectFile.Load(notZip, dir.File("x")));

        var noManifest = dir.File("empty.meridian");
        using (var fs = File.Create(noManifest))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            zip.CreateEntry("readme.txt");
        var ex = Assert.Throws<ProjectFormatException>(() => ProjectFile.Load(noManifest, dir.File("x")));
        Assert.Contains("project.json", ex.Message);

        Assert.Throws<FileNotFoundException>(() => ProjectFile.Load(dir.File("nope.meridian"), dir.File("x")));
    }

    [Fact]
    public void Newer_version_inside_a_container_is_rejected()
    {
        using var dir = new TempDir();
        var json = ProjectSerializer.ToJson(ProjectSamples.Sample()).Replace("\"formatVersion\": 1", "\"formatVersion\": 7");
        var path = ProjectSamples.WriteZip(dir.File("future.meridian"), json);
        Assert.Throws<ProjectFormatException>(() => ProjectFile.Load(path, dir.File("x")));
    }

    [Fact]
    public void Path_traversal_in_image_references_is_ignored()
    {
        using var dir = new TempDir();
        var project = ProjectSamples.WithImages("asset:assets/../../evil.png", "asset:C:/windows/evil.png", "asset:assets/sub/dir.png");
        var json = ProjectSerializer.ToJson(project);
        var path = ProjectSamples.WriteZip(dir.File("evil.meridian"), json,
            ("assets/../../evil.png", new byte[] { 6, 6, 6 }), ("assets/sub/dir.png", new byte[] { 7 }));

        var extractDir = Path.Combine(dir.Path, "inner", "extracted");
        var loaded = ProjectFile.Load(path, extractDir);

        Assert.Equal(3, loaded.Warnings.Count);
        Assert.All(loaded.Project.Design.Front.Elements.OfType<ImageElement>(), i => Assert.Null(i.AssetPath));
        Assert.False(File.Exists(Path.Combine(dir.Path, "evil.png")));
        Assert.False(File.Exists(Path.Combine(dir.Path, "inner", "evil.png")));
        Assert.Empty(Directory.GetFiles(extractDir));
    }

    [Fact]
    public void A_reference_to_an_asset_that_is_not_in_the_archive_becomes_a_warning()
    {
        using var dir = new TempDir();
        var json = ProjectSerializer.ToJson(ProjectSamples.WithImages("asset:assets/0123456789abcdef.png"));
        var path = ProjectSamples.WriteZip(dir.File("p.meridian"), json);
        var loaded = ProjectFile.Load(path, dir.File("x"));
        Assert.Single(loaded.Warnings);
        Assert.Null(loaded.Project.Design.Front.Elements.OfType<ImageElement>().Single().AssetPath);
    }
}

public class ProjectValidatorTests
{
    [Fact]
    public void A_clean_sample_has_no_errors()
    {
        var issues = ProjectValidator.Validate(ProjectSamples.Sample(), _ => true);
        Assert.DoesNotContain(issues, i => i.Severity == IssueSeverity.Error);
    }

    [Fact]
    public void Broken_values_are_reported_as_errors()
    {
        var bad = new MeridianProject
        {
            Design = new CardDesign
            {
                Size = new CardSize(5, 900),
                Front = new DesignSurface
                {
                    BackgroundColorHex = "blue",
                    Elements = ImmutableList.Create<DesignElement>(
                        new TextElement { Width = 0.1, ColorHex = "nope", FontSizePt = 0 },
                        new ImageElement { CropLeft = 0.6, CropRight = 0.6 },
                        new ShapeElement { X = double.NaN })
                }
            }
        };
        var errors = ProjectValidator.Validate(bad, _ => true).Where(i => i.Severity == IssueSeverity.Error).Select(i => i.Message).ToList();
        Assert.Contains(errors, m => m.Contains("Card size"));
        Assert.Contains(errors, m => m.Contains("background colour"));
        Assert.Contains(errors, m => m.Contains("smaller than"));
        Assert.Contains(errors, m => m.Contains("text colour"));
        Assert.Contains(errors, m => m.Contains("font size"));
        Assert.Contains(errors, m => m.Contains("crop"));
        Assert.Contains(errors, m => m.Contains("not a valid number"));
    }

    [Fact]
    public void Duplicate_ids_across_both_sides_are_errors()
    {
        var id = Guid.NewGuid();
        var project = new MeridianProject
        {
            Design = new CardDesign
            {
                Front = new DesignSurface { Elements = ImmutableList.Create<DesignElement>(new ShapeElement { Id = id }) },
                Back = new DesignSurface { Elements = ImmutableList.Create<DesignElement>(new ShapeElement { Id = id }) }
            }
        };
        Assert.Contains(ProjectValidator.Validate(project), i => i.Severity == IssueSeverity.Error && i.Message.Contains("more than one"));
    }

    [Fact]
    public void Warnings_cover_overflow_lonely_groups_missing_images_and_empty_barcodes()
    {
        var group = Guid.NewGuid();
        var project = new MeridianProject
        {
            Design = new CardDesign
            {
                Size = new CardSize(50, 30),
                Front = new DesignSurface
                {
                    Elements = ImmutableList.Create<DesignElement>(
                        new ShapeElement { X = 45, Y = 0, Width = 20, Height = 10, GroupId = group },
                        new ImageElement { AssetPath = "C:/missing.png" },
                        new BarcodeElement { Content = "" })
                }
            }
        };
        var warnings = ProjectValidator.Validate(project, _ => false).Where(i => i.Severity == IssueSeverity.Warning).Select(i => i.Message).ToList();
        Assert.Contains(warnings, m => m.Contains("extend beyond"));
        Assert.Contains(warnings, m => m.Contains("only one object"));
        Assert.Contains(warnings, m => m.Contains("not found"));
        Assert.Contains(warnings, m => m.Contains("no value"));
    }
}

public class AutosaveAndRecentTests
{
    [Fact]
    public void Snapshot_is_found_restored_and_discarded()
    {
        using var dir = new TempDir();
        var manager = new AutosaveManager(dir.File("recovery"));
        var session = AutosaveManager.NewSessionId();
        var project = ProjectSamples.Sample();

        Assert.Empty(manager.FindRecoverable());
        manager.WriteSnapshot(session, project, @"C:\cards\sample.meridian");

        var found = Assert.Single(manager.FindRecoverable());
        Assert.Equal(session, found.SessionId);
        Assert.Equal(@"C:\cards\sample.meridian", found.OriginalPath);
        Assert.Equal("Sample ID", found.Name);

        var restored = manager.Restore(found, dir.File("restore"));
        Assert.Equal(project.Design.Front.Elements.Select(e => e.Id), restored.Project.Design.Front.Elements.Select(e => e.Id));

        manager.Discard(session);
        Assert.Empty(manager.FindRecoverable());
        manager.Discard(session);   // discarding twice is harmless
    }

    [Fact]
    public void A_newer_snapshot_overwrites_the_older_one_of_the_same_session()
    {
        using var dir = new TempDir();
        var manager = new AutosaveManager(dir.File("recovery"));
        var session = AutosaveManager.NewSessionId();
        manager.WriteSnapshot(session, ProjectSamples.Sample() with { Name = "v1" }, null);
        manager.WriteSnapshot(session, ProjectSamples.Sample() with { Name = "v2" }, null);
        Assert.Equal("v2", Assert.Single(manager.FindRecoverable()).Name);
    }

    [Theory]
    [InlineData("../evil")]
    [InlineData("a/b")]
    [InlineData("")]
    public void Unsafe_session_ids_are_rejected(string id)
    {
        using var dir = new TempDir();
        var manager = new AutosaveManager(dir.File("recovery"));
        Assert.Throws<ArgumentException>(() => manager.WriteSnapshot(id, ProjectSamples.Sample(), null));
        Assert.Throws<ArgumentException>(() => manager.Discard(id));
    }

    [Fact]
    public void Corrupt_metadata_is_ignored()
    {
        using var dir = new TempDir();
        var folder = dir.File("recovery");
        var manager = new AutosaveManager(folder);
        var session = AutosaveManager.NewSessionId();
        manager.WriteSnapshot(session, ProjectSamples.Sample(), null);
        File.WriteAllText(Path.Combine(folder, session + ".meta.json"), "{ broken");
        Assert.Empty(manager.FindRecoverable());
    }

    [Fact]
    public void Recent_list_keeps_newest_first_without_duplicates_and_caps_the_length()
    {
        using var dir = new TempDir();
        var time = new ManualTime();
        var store = new RecentProjectsStore(dir.File("recent.json"), max: 3, time);
        var files = Enumerable.Range(1, 5).Select(i => dir.File($"p{i}.meridian")).ToList();
        foreach (var f in files) { File.WriteAllText(f, "x"); store.Add(f, Path.GetFileNameWithoutExtension(f)); time.Now = time.Now.AddMinutes(1); }

        Assert.Equal(new[] { files[4], files[3], files[2] }, store.GetAll().Select(r => r.Path));

        store.Add(files[2], "again");   // re-adding moves it to the front
        Assert.Equal(files[2], store.GetAll()[0].Path);
        Assert.Equal(3, store.GetAll().Count);
        Assert.Equal(1, store.GetAll().Count(r => r.Path == files[2]));
    }

    [Fact]
    public void Recent_list_prunes_missing_files_removes_and_survives_corruption()
    {
        using var dir = new TempDir();
        var store = new RecentProjectsStore(dir.File("recent.json"));
        var keep = dir.File("keep.meridian"); var gone = dir.File("gone.meridian");
        File.WriteAllText(keep, "x"); File.WriteAllText(gone, "x");
        store.Add(keep, "keep"); store.Add(gone, "gone");

        File.Delete(gone);
        Assert.Equal(new[] { keep }, store.GetAll().Select(r => r.Path));
        Assert.Equal(2, store.GetAll(pruneMissing: false).Count);

        store.Remove(keep);
        Assert.Empty(store.GetAll());

        File.WriteAllText(dir.File("recent.json"), "{ not json");
        Assert.Empty(store.GetAll());
        store.Add(keep, "keep");   // recovers by overwriting the corrupt file
        Assert.Single(store.GetAll());
    }
}
