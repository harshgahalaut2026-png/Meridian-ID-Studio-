using System.Security.Cryptography;
using System.Text.Json;
using Meridian.Core.Abstractions;
using Meridian.Core.Configuration;
using Meridian.Core.Design;
using Meridian.Core.Licensing;
using Meridian.Core.Printing;
using Meridian.Core.Projects;
using Meridian.Core.Rendering;
using Xunit;

namespace Meridian.Tests;

internal sealed class IdentityProtector : ISecretProtector
{
    public string Protect(string plainText) => "P:" + plainText;
    public string? Unprotect(string protectedValue) => protectedValue.StartsWith("P:", StringComparison.Ordinal) ? protectedValue[2..] : null;
}

internal sealed class FixedMachine : IMachineIdProvider
{
    public string Id { get; set; } = "machine-A";
    public string GetMachineId() => Id;
}

internal sealed class FixedKey : ILicensePublicKeyProvider
{
    public string? Pem { get; set; }
    public string? GetPublicKeyPem() => Pem;
}

/// <summary>Plays the activation server: signs a token with a test-only private key.</summary>
internal sealed class SigningServer : ILicenseServer
{
    public RSA Key { get; } = RSA.Create(2048);
    public Func<string, string, LicensePayload?>? Issue { get; set; }
    public string? Error { get; set; }
    public Exception? Throw { get; set; }
    public int Calls { get; private set; }

    public string PublicPem => Key.ExportSubjectPublicKeyInfoPem();

    public Task<ActivationResult> ActivateAsync(string licenseKey, string machineId, CancellationToken ct = default)
    {
        Calls++;
        if (Throw is not null) throw Throw;
        if (Error is not null) return Task.FromResult(ActivationResult.Fail(Error));
        var payload = Issue?.Invoke(licenseKey, machineId) ?? new LicensePayload
        {
            LicenseId = "L-1", Licensee = "Test User", Edition = "Professional", MachineId = machineId, IssuedUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
        };
        return Task.FromResult(ActivationResult.Ok(LicenseToken.Create(payload, Key)));
    }
}

public class LicenseTests
{
    private sealed class Fixture : IDisposable
    {
        public TempDir Dir = new();
        public ManualTime Time = new();
        public FixedMachine Machine = new();
        public SigningServer Server = new();
        public FixedKey Key = new();
        public Fixture() => Key.Pem = Server.PublicPem;
        public LicenseService Create(Func<bool>? enforced = null) =>
            new(new AppPaths(Dir.Path), new IdentityProtector(), Server, Machine, Key, Time, enforced);
        public void Dispose() { Server.Key.Dispose(); Dir.Dispose(); }
    }

    [Fact]
    public void First_use_starts_a_thirty_day_trial_that_counts_down_and_then_expires()
    {
        using var f = new Fixture();
        var service = f.Create();
        var s = service.GetStatus();
        Assert.Equal(LicenseState.Trial, s.State);
        Assert.Equal(30, s.TrialDaysLeft);
        Assert.True(s.AllowsFullFeatures);

        f.Time.Now = f.Time.Now.AddDays(10);
        Assert.Equal(20, service.GetStatus().TrialDaysLeft);

        f.Time.Now = f.Time.Now.AddDays(25);
        var expired = service.GetStatus();
        Assert.Equal(LicenseState.TrialExpired, expired.State);
        Assert.False(expired.AllowsFullFeatures);
    }

    [Fact]
    public void The_trial_start_survives_a_restart_and_a_clock_set_back_does_not_extend_it()
    {
        using var f = new Fixture();
        f.Create().GetStatus();
        f.Time.Now = f.Time.Now.AddDays(5);
        Assert.Equal(25, f.Create().GetStatus().TrialDaysLeft);   // new service instance reads the stored start
        f.Time.Now = f.Time.Now.AddDays(-20);                      // clock moved back before the start
        Assert.Equal(30, f.Create().GetStatus().TrialDaysLeft);    // capped, never more than the full trial
    }

    [Fact]
    public void Features_are_only_locked_when_enforcement_is_switched_on()
    {
        using var f = new Fixture();
        f.Create().GetStatus();
        f.Time.Now = f.Time.Now.AddDays(60);
        Assert.True(f.Create(() => false).CanUseFullFeatures);     // default: never locks
        Assert.False(f.Create(() => true).CanUseFullFeatures);
    }

    [Fact]
    public async Task Activation_stores_a_verified_token_and_reports_the_licensee()
    {
        using var f = new Fixture();
        var service = f.Create();
        var status = await service.ActivateAsync("  KEY-123 ");
        Assert.Equal(LicenseState.Licensed, status.State);
        Assert.Equal("Test User", status.Licensee);
        Assert.Equal(LicenseState.Licensed, f.Create().GetStatus().State);   // persisted
        Assert.True(f.Create(() => true).CanUseFullFeatures);
    }

    [Fact]
    public async Task The_state_file_does_not_contain_the_token_in_plain_text()
    {
        using var f = new Fixture();
        await f.Create().ActivateAsync("KEY");
        var raw = File.ReadAllText(Path.Combine(f.Dir.Path, "license.dat"));
        Assert.StartsWith("P:", raw);   // went through the secret protector
    }

    [Fact]
    public async Task Server_errors_are_surfaced_and_nothing_is_stored()
    {
        using var f = new Fixture();
        f.Server.Error = "That key has already been used on 3 computers.";
        var service = f.Create();
        var ex = await Assert.ThrowsAsync<LicenseTokenException>(() => service.ActivateAsync("KEY"));
        Assert.Contains("3 computers", ex.Message);
        Assert.Equal(LicenseState.Trial, service.GetStatus().State);
    }

    [Fact]
    public async Task An_unreachable_server_gives_a_connection_message()
    {
        using var f = new Fixture();
        f.Server.Throw = new HttpRequestException("no route");
        var ex = await Assert.ThrowsAsync<LicenseTokenException>(() => f.Create().ActivateAsync("KEY"));
        Assert.Contains("could not be reached", ex.Message);
    }

    [Fact]
    public async Task A_token_signed_with_the_wrong_key_is_rejected_and_not_stored()
    {
        using var f = new Fixture();
        using var other = RSA.Create(2048);
        f.Key.Pem = other.ExportSubjectPublicKeyInfoPem();   // the app trusts a different vendor key than the server signs with
        var service = f.Create();
        var ex = await Assert.ThrowsAsync<LicenseTokenException>(() => service.ActivateAsync("KEY"));
        Assert.Contains("signature", ex.Message);
        Assert.Equal(LicenseState.Trial, service.GetStatus().State);
    }

    [Fact]
    public async Task A_token_for_another_machine_is_rejected()
    {
        using var f = new Fixture();
        f.Server.Issue = (_, _) => new LicensePayload { Licensee = "X", MachineId = "someone-else" };
        var ex = await Assert.ThrowsAsync<LicenseTokenException>(() => f.Create().ActivateAsync("KEY"));
        Assert.Contains("different computer", ex.Message);
    }

    [Fact]
    public async Task An_already_expired_license_is_not_accepted()
    {
        using var f = new Fixture();
        f.Server.Issue = (_, m) => new LicensePayload { Licensee = "X", MachineId = m, ExpiresUtc = f.Time.Now.UtcDateTime.AddDays(-1) };
        var ex = await Assert.ThrowsAsync<LicenseTokenException>(() => f.Create().ActivateAsync("KEY"));
        Assert.Contains("expired", ex.Message);
    }

    [Fact]
    public async Task A_stored_license_becomes_invalid_when_it_expires_or_the_machine_changes()
    {
        using var f = new Fixture();
        f.Server.Issue = (_, m) => new LicensePayload { Licensee = "X", MachineId = m, ExpiresUtc = f.Time.Now.UtcDateTime.AddDays(30) };
        var service = f.Create();
        await service.ActivateAsync("KEY");
        Assert.Equal(LicenseState.Licensed, service.GetStatus().State);

        f.Time.Now = f.Time.Now.AddDays(31);
        var expired = service.GetStatus();
        Assert.Equal(LicenseState.Invalid, expired.State);
        Assert.Contains("expired", expired.Message);

        f.Time.Now = f.Time.Now.AddDays(-31);
        f.Machine.Id = "machine-B";
        Assert.Contains("different computer", service.GetStatus().Message);
    }

    [Fact]
    public async Task Without_a_public_key_activation_is_unavailable_and_says_why()
    {
        using var f = new Fixture();
        f.Key.Pem = null;
        var ex = await Assert.ThrowsAsync<LicenseTokenException>(() => f.Create().ActivateAsync("KEY"));
        Assert.Contains("public key", ex.Message);
        Assert.Equal(0, f.Server.Calls);
    }

    [Fact]
    public async Task An_empty_key_is_rejected_before_contacting_the_server()
    {
        using var f = new Fixture();
        await Assert.ThrowsAsync<LicenseTokenException>(() => f.Create().ActivateAsync("   "));
        Assert.Equal(0, f.Server.Calls);
    }

    [Fact]
    public async Task Deactivation_returns_to_the_trial_and_keeps_its_start_date()
    {
        using var f = new Fixture();
        var service = f.Create();
        service.GetStatus();
        f.Time.Now = f.Time.Now.AddDays(3);
        await service.ActivateAsync("KEY");
        service.Deactivate();
        var s = service.GetStatus();
        Assert.Equal(LicenseState.Trial, s.State);
        Assert.Equal(27, s.TrialDaysLeft);
    }

    [Fact]
    public void A_damaged_state_file_does_not_crash_or_reset_to_a_fresh_trial()
    {
        using var f = new Fixture();
        File.WriteAllText(Path.Combine(f.Dir.Path, "license.dat"), "garbage");
        File.SetLastWriteTimeUtc(Path.Combine(f.Dir.Path, "license.dat"), f.Time.Now.UtcDateTime.AddDays(-40));
        Assert.Equal(LicenseState.TrialExpired, f.Create().GetStatus().State);
    }

    [Fact]
    public void Tampering_with_the_payload_invalidates_the_signature()
    {
        using var rsa = RSA.Create(2048);
        var token = LicenseToken.Create(new LicensePayload { Licensee = "Real", MachineId = "m" }, rsa);
        var parts = token.Split('.');
        var forged = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("{\"licensee\":\"Forged\",\"machineId\":\"m\"}")).TrimEnd('=').Replace('+', '-').Replace('/', '_') + "." + parts[1];
        Assert.Throws<LicenseTokenException>(() => LicenseToken.Verify(forged, rsa.ExportSubjectPublicKeyInfoPem()));
        Assert.Equal("Real", LicenseToken.Verify(token, rsa.ExportSubjectPublicKeyInfoPem()).Licensee);
    }

    [Theory]
    [InlineData("")]
    [InlineData("nodots")]
    [InlineData("a.b.c")]
    [InlineData("!!!.???")]
    public void Malformed_tokens_raise_a_license_error_not_a_crash(string token)
    {
        using var rsa = RSA.Create(2048);
        Assert.Throws<LicenseTokenException>(() => LicenseToken.Verify(token, rsa.ExportSubjectPublicKeyInfoPem()));
    }

    [Fact]
    public async Task The_default_server_answers_with_an_explanation()
    {
        var r = await new UnconfiguredLicenseServer().ActivateAsync("k", "m");
        Assert.False(r.Success);
        Assert.Contains("No activation server", r.Message);
    }

    [Fact]
    public void The_machine_id_is_stable_and_does_not_expose_the_raw_machine_name()
    {
        var provider = new WindowsMachineIdProvider();
        var id = provider.GetMachineId();
        Assert.Equal(id, provider.GetMachineId());
        Assert.Equal(32, id.Length);
        Assert.Matches("^[0-9A-F]{32}$", id);
    }

    [Fact]
    public void Public_key_file_provider_reads_the_pem_next_to_the_application()
    {
        using var dir = new TempDir();
        Assert.Null(new FileLicensePublicKeyProvider(dir.Path).GetPublicKeyPem());
        File.WriteAllText(dir.File("license-public-key.pem"), "PEM");
        Assert.Equal("PEM", new FileLicensePublicKeyProvider(dir.Path).GetPublicKeyPem());
    }
}

public class ProjectOutputSettingsTests
{
    private static ProjectSession Make(TempDir dir) => new(
        new DesignEditor(), new AutosaveManager(dir.File("recovery")), new RecentProjectsStore(dir.File("recent.json")), dir.File("assets"), "1.0.0");

    private static OutputSettings Sample() => new()
    {
        Format = CardImageFormat.Pdf, Dpi = 600, Sides = ExportSides.FrontAndBack, JpegQuality = 80, CombinePdf = false,
        OutputFolder = @"C:\out", NameColumn = "Name",
        Sheet = new SheetSettings { Paper = PaperSize.Letter, Orientation = PaperOrientation.Landscape, BleedMm = 3, CropMarks = true, PrintBacks = true, Duplex = DuplexMode.ShortEdge, Dpi = 600 }
    };

    [Fact]
    public void Output_settings_are_saved_with_the_project_and_restored_exactly()
    {
        using var dir = new TempDir();
        var s = Make(dir);
        s.Editor.Add(new TextElement { Text = "x", Width = 20, Height = 8 });
        s.SetOutput(Sample());
        s.SaveAs(dir.File("job"));

        var reopened = Make(dir);
        reopened.Open(dir.File("job.meridian"));
        Assert.Equal(Sample(), reopened.Output);
        Assert.False(reopened.IsDirty);
    }

    [Fact]
    public void Changing_output_settings_marks_the_project_changed_until_it_is_saved()
    {
        using var dir = new TempDir();
        var s = Make(dir);
        s.SaveAs(dir.File("job"));
        Assert.False(s.IsDirty);
        var raised = 0;
        s.OutputChanged += (_, _) => raised++;
        s.SetOutput(new OutputSettings { Dpi = 150 });
        Assert.True(s.IsDirty);
        Assert.Equal(1, raised);
        s.SetOutput(new OutputSettings { Dpi = 150 });   // same value: no change event
        Assert.Equal(1, raised);
        s.Save();
        Assert.False(s.IsDirty);
    }

    [Fact]
    public void Projects_without_output_settings_open_unchanged()
    {
        using var dir = new TempDir();
        var s = Make(dir);
        s.SaveAs(dir.File("old"));
        var json = File.ReadAllText(dir.File("old.meridian"));
        Assert.True(json.Contains("\"output\": null") || !json.Contains("\"output\""));
        var reopened = Make(dir);
        reopened.Open(dir.File("old.meridian"));
        Assert.Null(reopened.Output);
    }

    [Fact]
    public void New_project_and_recovery_handle_output_settings()
    {
        using var dir = new TempDir();
        var s = Make(dir);
        s.SetOutput(Sample());
        Assert.True(s.AutosaveIfDirty());
        var snapshot = Assert.Single(Make(dir).FindRecoverable());

        var other = Make(dir);
        other.Recover(snapshot);
        Assert.Equal(Sample(), other.Output);
        Assert.True(other.IsDirty);

        other.NewProject();
        Assert.Null(other.Output);
    }
}

public class DesignModelCompatibilityTests
{
    [Fact]
    public void Designs_written_before_1_0_load_with_opaque_objects_default_barcode_colours_and_no_rich_text()
    {
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        // Simulate a pre-1.0 file: serialise, then drop the properties that did not exist back then (independent of property order).
        var node = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(new TextElement { Text = "hi" }, options))!.AsObject();
        Assert.True(node.Remove("opacity"));
        Assert.True(node.Remove("richText"));
        var json = node.ToJsonString();
        Assert.DoesNotContain("opacity", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("richText", json, StringComparison.OrdinalIgnoreCase);
        var loaded = JsonSerializer.Deserialize<TextElement>(json, options)!;
        Assert.Equal("hi", loaded.Text);
        Assert.Equal(1.0, loaded.Opacity);
        Assert.False(loaded.RichText);
        Assert.Equal("#000000", new BarcodeElement().ForegroundHex);
        Assert.Equal("#FFFFFF", new BarcodeElement().BackgroundHex);
    }

    [Fact]
    public void Opacity_rich_text_and_barcode_colours_survive_project_save_and_load()
    {
        using var dir = new TempDir();
        var editor = new DesignEditor();
        editor.Add(new TextElement { Text = "<b>x</b>", RichText = true, Opacity = 0.4, Width = 20, Height = 8 });
        editor.Add(new BarcodeElement { ForegroundHex = "#112233", BackgroundHex = "", Width = 20, Height = 10 });
        var session = new ProjectSession(editor, new AutosaveManager(dir.File("r")), new RecentProjectsStore(dir.File("rc.json")), dir.File("a"), "1.0.0");
        session.SaveAs(dir.File("p"));

        var loaded = new ProjectSession(new DesignEditor(), new AutosaveManager(dir.File("r2")), new RecentProjectsStore(dir.File("rc2.json")), dir.File("a2"), "1.0.0");
        loaded.Open(dir.File("p.meridian"));
        var text = Assert.IsType<TextElement>(loaded.Editor.Design.Front.Elements[0]);
        var code = Assert.IsType<BarcodeElement>(loaded.Editor.Design.Front.Elements[1]);
        Assert.Equal(0.4, text.Opacity);
        Assert.True(text.RichText);
        Assert.Equal("#112233", code.ForegroundHex);
        Assert.Equal(string.Empty, code.BackgroundHex);
    }

    [Fact]
    public void Application_settings_files_from_older_versions_load_with_defaults()
    {
        using var dir = new TempDir();
        var paths = new AppPaths(dir.Path);
        File.WriteAllText(paths.SettingsFile, "{ \"theme\": \"Dark\" }");
        var service = new JsonSettingsService(paths, Microsoft.Extensions.Logging.Abstractions.NullLogger<JsonSettingsService>.Instance);
        Assert.Equal(Meridian.Core.Models.AppTheme.Dark, service.Current.Theme);
        Assert.Equal(300, service.Current.ExportDpi);
        Assert.False(service.Current.EnforceLicense);
        Assert.Equal(PaperSize.A4, service.Current.Sheet.Paper);
    }

    [Fact]
    public void New_application_settings_persist_across_restarts()
    {
        using var dir = new TempDir();
        var paths = new AppPaths(dir.Path);
        var log = Microsoft.Extensions.Logging.Abstractions.NullLogger<JsonSettingsService>.Instance;
        var first = new JsonSettingsService(paths, log);
        first.Save(first.Current with
        {
            ExportFormat = CardImageFormat.Pdf, ExportDpi = 600, JpegQuality = 70, LastOutputFolder = @"D:\cards",
            Sheet = new SheetSettings { Paper = PaperSize.Letter, CropMarks = true, BleedMm = 2.5 }, LicenseServerUrl = "https://license.example/activate"
        });
        var second = new JsonSettingsService(paths, log);
        Assert.Equal(CardImageFormat.Pdf, second.Current.ExportFormat);
        Assert.Equal(600, second.Current.ExportDpi);
        Assert.Equal(@"D:\cards", second.Current.LastOutputFolder);
        Assert.Equal(PaperSize.Letter, second.Current.Sheet.Paper);
        Assert.True(second.Current.Sheet.CropMarks);
        Assert.Equal(2.5, second.Current.Sheet.BleedMm);
        Assert.Equal("https://license.example/activate", second.Current.LicenseServerUrl);
    }
}
