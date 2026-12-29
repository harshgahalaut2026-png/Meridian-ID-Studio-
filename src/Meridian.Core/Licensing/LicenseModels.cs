namespace Meridian.Core.Licensing;

public enum LicenseState
{
    /// <summary>Within the trial period.</summary>
    Trial,
    /// <summary>The trial period is over and no valid license is stored.</summary>
    TrialExpired,
    /// <summary>A license whose signature, machine and dates are valid.</summary>
    Licensed,
    /// <summary>A license is stored but is not valid on this computer (bad signature, other machine, expired ...). See the message.</summary>
    Invalid
}

/// <summary>What the application knows about its license right now. Computed locally; see docs/LICENSING.md for what that does and does not prove.</summary>
public sealed record LicenseStatus(
    LicenseState State, string Message, int TrialDaysLeft = 0, DateTime? TrialEndsUtc = null,
    string? Licensee = null, string? Edition = null, DateTime? ExpiresUtc = null)
{
    /// <summary>True when the full feature set may be used (trial running or valid license).</summary>
    public bool AllowsFullFeatures => State is LicenseState.Trial or LicenseState.Licensed;
}

/// <summary>The signed content of a license token issued by the activation server.</summary>
public sealed record LicensePayload
{
    public string LicenseId { get; init; } = string.Empty;
    public string Licensee { get; init; } = string.Empty;
    public string Edition { get; init; } = "Professional";
    /// <summary>Machine the license was activated for (see <see cref="IMachineIdProvider"/>).</summary>
    public string MachineId { get; init; } = string.Empty;
    public DateTime IssuedUtc { get; init; }
    /// <summary>Null for a perpetual license.</summary>
    public DateTime? ExpiresUtc { get; init; }
}

public sealed record ActivationResult(bool Success, string? Token, string Message)
{
    public static ActivationResult Fail(string message) => new(false, null, message);
    public static ActivationResult Ok(string token) => new(true, token, "Activated.");
}

/// <summary>
/// The activation back end. A production deployment needs a server that checks the key, records the machine and returns a token
/// signed with the vendor's PRIVATE key (which never ships with the application). See docs/LICENSING.md for the protocol.
/// </summary>
public interface ILicenseServer
{
    Task<ActivationResult> ActivateAsync(string licenseKey, string machineId, CancellationToken ct = default);
}

public interface IMachineIdProvider
{
    /// <summary>A stable identifier of this computer, safe to send to the activation server.</summary>
    string GetMachineId();
}

/// <summary>Supplies the vendor's PUBLIC key (PEM) that license tokens are verified against. Returns null when none is configured.</summary>
public interface ILicensePublicKeyProvider
{
    string? GetPublicKeyPem();
}
