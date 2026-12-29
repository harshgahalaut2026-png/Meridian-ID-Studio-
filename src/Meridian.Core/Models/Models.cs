namespace Meridian.Core.Models;

public enum AppTheme { System, Light, Dark }

public enum UserRole { Operator = 0, Manager = 1, Admin = 2 }

public sealed record UserAccount(
    long Id, string Username, string DisplayName, string PasswordHash,
    UserRole Role, DateTime CreatedUtc, DateTime? LastLoginUtc);

public sealed record DatasetInfo(long Id, string Name, string? SourceFile, int RowCount, DateTime CreatedUtc);

public sealed record DatasetStats(int DatasetCount, long RowCount);

public sealed record AuditEntry(long Id, DateTime TimestampUtc, string? Username, string Action, string? Details);

/// <summary>Simple in-memory table: header names plus string rows.</summary>
public sealed class TabularData
{
    public TabularData(IReadOnlyList<string> columns, IReadOnlyList<string[]> rows)
    {
        Columns = columns;
        Rows = rows;
    }

    public IReadOnlyList<string> Columns { get; }
    public IReadOnlyList<string[]> Rows { get; }
}

public sealed record AppSettings
{
    public AppTheme Theme { get; init; } = AppTheme.System;
    public string ApiBaseUrl { get; init; } = string.Empty;
    public int ApiTimeoutSeconds { get; init; } = 30;
    /// <summary>API token, protected by ISecretProtector. Never stored in plain text.</summary>
    public string? ApiTokenProtected { get; init; }

    // ---- added in 1.0.0 (all optional: older settings files load with these defaults) ----
    public Rendering.CardImageFormat ExportFormat { get; init; } = Rendering.CardImageFormat.Png;
    public int ExportDpi { get; init; } = 300;
    public int JpegQuality { get; init; } = 92;
    public string? LastOutputFolder { get; init; }
    /// <summary>Last print/sheet choices, used as the starting point for new projects.</summary>
    public Printing.SheetSettings Sheet { get; init; } = new();
    /// <summary>https:// address of the license activation service (empty: activation is not available).</summary>
    public string LicenseServerUrl { get; init; } = string.Empty;
    /// <summary>When true, an expired trial or invalid license blocks export and printing. Off by default until a license back end exists.</summary>
    public bool EnforceLicense { get; init; }
    /// <summary>False until the welcome dialog was shown once.</summary>
    public bool FirstRunCompleted { get; init; }

    // ---- added in 1.2.0 (image-to-design; older settings files load with these defaults) ----
    /// <summary>Where image analysis may run. Offline by default; cloud use also needs consent for every upload.</summary>
    public Reconstruction.ProcessingMode AiMode { get; init; } = Reconstruction.ProcessingMode.Offline;
    /// <summary>Cloud provider endpoint/model/limits. The API key is stored separately (DPAPI), never here.</summary>
    public Reconstruction.CloudAiSettings CloudAi { get; init; } = new();
}
