using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Meridian.Core.Abstractions;
using Meridian.Core.Configuration;

namespace Meridian.Core.Licensing;

/// <summary>What is kept on disk. Protected with <see cref="ISecretProtector"/> (Windows DPAPI in the desktop app).</summary>
internal sealed record LicenseRecord(DateTime TrialStartUtc, string? Token);

/// <summary>
/// Local license state: a 30-day trial that starts at first use, and activation through <see cref="ILicenseServer"/>.
/// No secret is embedded in the application: tokens are verified with a public key. NOTE: a purely local trial/licence check can be
/// bypassed by a determined user (for example by deleting the state file); real enforcement needs the server side described in
/// docs/LICENSING.md. By default the application does not lock features when the trial ends (see <see cref="IsEnforced"/>).
/// </summary>
public sealed class LicenseService
{
    public const int DefaultTrialDays = 30;

    private readonly string _file;
    private readonly ISecretProtector _protector;
    private readonly ILicenseServer _server;
    private readonly IMachineIdProvider _machine;
    private readonly ILicensePublicKeyProvider _keys;
    private readonly TimeProvider _time;
    private readonly Func<bool> _enforced;
    private readonly int _trialDays;
    private readonly object _gate = new();

    public LicenseService(
        AppPaths paths, ISecretProtector protector, ILicenseServer server, IMachineIdProvider machine,
        ILicensePublicKeyProvider keys, TimeProvider time, Func<bool>? enforced = null, int trialDays = DefaultTrialDays)
    {
        _file = Path.Combine(paths.Root, "license.dat");
        _protector = protector; _server = server; _machine = machine; _keys = keys; _time = time;
        _enforced = enforced ?? (() => false);
        _trialDays = trialDays;
    }

    /// <summary>Whether an expired trial / invalid licence actually blocks full features (a setting, off by default).</summary>
    public bool IsEnforced => _enforced();

    /// <summary>True when the user may use export/print features now.</summary>
    public bool CanUseFullFeatures => !IsEnforced || GetStatus().AllowsFullFeatures;

    public string MachineId => _machine.GetMachineId();

    public LicenseStatus GetStatus()
    {
        var record = LoadOrStartTrial();
        var now = _time.GetUtcNow().UtcDateTime;

        if (!string.IsNullOrWhiteSpace(record.Token))
        {
            var key = _keys.GetPublicKeyPem();
            if (key is null)
                return new LicenseStatus(LicenseState.Invalid, "A license is stored, but this build has no license public key to check it with. Reinstall a build that includes license-public-key.pem.");
            try
            {
                var payload = LicenseToken.Verify(record.Token, key);
                if (!string.Equals(payload.MachineId, _machine.GetMachineId(), StringComparison.Ordinal))
                    return new LicenseStatus(LicenseState.Invalid, "This license was activated for a different computer.", Licensee: payload.Licensee, Edition: payload.Edition);
                if (payload.ExpiresUtc is { } exp && exp < now)
                    return new LicenseStatus(LicenseState.Invalid, $"The license expired on {exp:yyyy-MM-dd}.", Licensee: payload.Licensee, Edition: payload.Edition, ExpiresUtc: exp);
                return new LicenseStatus(LicenseState.Licensed, $"Licensed to {payload.Licensee} ({payload.Edition}).", Licensee: payload.Licensee, Edition: payload.Edition, ExpiresUtc: payload.ExpiresUtc);
            }
            catch (LicenseTokenException ex)
            {
                return new LicenseStatus(LicenseState.Invalid, ex.Message);
            }
        }

        var ends = record.TrialStartUtc.AddDays(_trialDays);
        // A clock set back before the trial start must not extend the trial.
        var left = (int)Math.Ceiling((ends - (now < record.TrialStartUtc ? record.TrialStartUtc : now)).TotalDays);
        return left > 0
            ? new LicenseStatus(LicenseState.Trial, $"Trial: {left} day(s) left.", left, ends)
            : new LicenseStatus(LicenseState.TrialExpired, "The trial period has ended. Enter a license key to continue.", 0, ends);
    }

    /// <summary>Asks the server for a token for this machine, verifies it locally and stores it. Never stores a token that does not verify.</summary>
    public async Task<LicenseStatus> ActivateAsync(string licenseKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(licenseKey)) throw new LicenseTokenException("Enter your license key.");
        var publicKey = _keys.GetPublicKeyPem() ?? throw new LicenseTokenException("Activation is not available: this build has no license public key.");

        ActivationResult result;
        try { result = await _server.ActivateAsync(licenseKey.Trim(), _machine.GetMachineId(), ct).ConfigureAwait(false); }
        catch (HttpRequestException ex) { throw new LicenseTokenException("The activation server could not be reached. Check your internet connection and try again.", ex); }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw new LicenseTokenException("The activation server did not answer in time.", ex); }

        if (!result.Success || string.IsNullOrWhiteSpace(result.Token)) throw new LicenseTokenException(result.Message);

        var payload = LicenseToken.Verify(result.Token, publicKey);
        if (!string.Equals(payload.MachineId, _machine.GetMachineId(), StringComparison.Ordinal))
            throw new LicenseTokenException("The server returned a license for a different computer.");
        if (payload.ExpiresUtc is { } exp && exp < _time.GetUtcNow().UtcDateTime)
            throw new LicenseTokenException($"This license expired on {exp:yyyy-MM-dd}.");

        lock (_gate)
        {
            var record = LoadOrStartTrial() with { Token = result.Token };
            Save(record);
        }
        return GetStatus();
    }

    /// <summary>Removes the stored license (the trial start date is kept).</summary>
    public void Deactivate()
    {
        lock (_gate) Save(LoadOrStartTrial() with { Token = null });
    }

    // ---------- storage ----------

    private LicenseRecord LoadOrStartTrial()
    {
        lock (_gate)
        {
            if (File.Exists(_file))
            {
                try
                {
                    var plain = _protector.Unprotect(File.ReadAllText(_file));
                    if (plain is not null && JsonSerializer.Deserialize<LicenseRecord>(plain) is { } record) return record;
                }
                catch (Exception ex) when (ex is JsonException or IOException or CryptographicException or FormatException) { /* unreadable: treated as missing below */ }
                // A damaged state file must not hand out a brand-new trial: the trial is counted from the file's last write time instead.
                var written = File.GetLastWriteTimeUtc(_file);
                var recovered = new LicenseRecord(written, null);
                Save(recovered);
                return recovered;
            }
            var created = new LicenseRecord(_time.GetUtcNow().UtcDateTime, null);
            Save(created);
            return created;
        }
    }

    private void Save(LicenseRecord record)
    {
        var temp = _file + ".tmp";
        File.WriteAllText(temp, _protector.Protect(JsonSerializer.Serialize(record)));
        File.Move(temp, _file, overwrite: true);
    }
}

/// <summary>Default server: used until a real activation back end is configured. Always explains why activation is not possible.</summary>
public sealed class UnconfiguredLicenseServer : ILicenseServer
{
    public Task<ActivationResult> ActivateAsync(string licenseKey, string machineId, CancellationToken ct = default) =>
        Task.FromResult(ActivationResult.Fail("No activation server is configured for this build. Set the activation URL in the settings file (licenseServerUrl) or contact your vendor."));
}

/// <summary>Calls an activation server over HTTPS: POST {url} with {"licenseKey","machineId"}; expects {"token": "..."} or {"error": "..."}.</summary>
public sealed class HttpLicenseServer : ILicenseServer
{
    private readonly HttpClient _http;
    private readonly Func<string> _url;

    public HttpLicenseServer(HttpClient http, Func<string> url) { _http = http; _url = url; }

    public async Task<ActivationResult> ActivateAsync(string licenseKey, string machineId, CancellationToken ct = default)
    {
        var url = _url();
        if (string.IsNullOrWhiteSpace(url))
            return ActivationResult.Fail("No activation server is configured for this build. Set the activation URL in the settings file (licenseServerUrl) or contact your vendor.");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            return ActivationResult.Fail("The activation server address is missing or is not an https:// address.");

        using var response = await _http.PostAsJsonAsync(uri, new { licenseKey, machineId }, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (response.IsSuccessStatusCode && doc.RootElement.TryGetProperty("token", out var token) && token.GetString() is { Length: > 0 } t)
                return ActivationResult.Ok(t);
            if (doc.RootElement.TryGetProperty("error", out var error) && error.GetString() is { Length: > 0 } e)
                return ActivationResult.Fail(e);
        }
        catch (JsonException) { /* fall through to the generic message */ }
        return ActivationResult.Fail($"The activation server answered with an unexpected response (HTTP {(int)response.StatusCode}).");
    }
}

public sealed class WindowsMachineIdProvider : IMachineIdProvider
{
    public string GetMachineId()
    {
        string raw;
        try
        {
            raw = OperatingSystem.IsWindows()
                ? Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Cryptography", "MachineGuid", null) as string ?? Environment.MachineName
                : Environment.MachineName;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            raw = Environment.MachineName;
        }
        // hashed with a product-specific prefix so the raw machine GUID is never sent anywhere
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("meridian|" + raw)))[..32];
    }
}

/// <summary>Reads license-public-key.pem from the application folder (shipped by the release build). No key means licensing is "not configured".</summary>
public sealed class FileLicensePublicKeyProvider : ILicensePublicKeyProvider
{
    private readonly string _path;
    public FileLicensePublicKeyProvider(string? directory = null) =>
        _path = Path.Combine(directory ?? AppContext.BaseDirectory, "license-public-key.pem");

    public string? GetPublicKeyPem()
    {
        try { return File.Exists(_path) ? File.ReadAllText(_path) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
