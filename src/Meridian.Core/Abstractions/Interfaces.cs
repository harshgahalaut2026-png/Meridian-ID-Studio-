using Meridian.Core.Barcode;
using Meridian.Core.Imaging;
using Meridian.Core.Models;
using Meridian.Core.Services;
using Meridian.Core.Web;

namespace Meridian.Core.Abstractions;

public interface IUserRepository
{
    Task<int> CountAsync(CancellationToken ct = default);
    Task<UserAccount?> FindByUsernameAsync(string username, CancellationToken ct = default);
    Task<UserAccount> CreateAsync(string username, string displayName, string passwordHash, UserRole role, CancellationToken ct = default);
    /// <summary>Creates the user only when no user exists yet, as one atomic step. Returns null when another account is already there.</summary>
    Task<UserAccount?> CreateFirstAsync(string username, string displayName, string passwordHash, UserRole role, CancellationToken ct = default);
    Task TouchLastLoginAsync(long id, DateTime utc, CancellationToken ct = default);
}

public interface IDatasetRepository
{
    Task<long> CreateAsync(string name, string? sourceFile, IReadOnlyList<string> columns, IReadOnlyList<string[]> rows, CancellationToken ct = default);
    Task<IReadOnlyList<DatasetInfo>> ListAsync(CancellationToken ct = default);
    Task<TabularData?> GetTableAsync(long datasetId, CancellationToken ct = default);
    Task DeleteAsync(long datasetId, CancellationToken ct = default);
    Task<DatasetStats> GetStatsAsync(CancellationToken ct = default);
}

public interface IAuditRepository
{
    Task AddAsync(string? username, string action, string? details, CancellationToken ct = default);
    Task<IReadOnlyList<AuditEntry>> RecentAsync(int count, CancellationToken ct = default);
}

public interface IPasswordHasher
{
    string Hash(string password);
    bool Verify(string password, string stored);
    bool NeedsRehash(string stored);
}

public interface IAuthService
{
    bool IsAuthenticated { get; }
    Task<bool> RequiresInitialSetupAsync(CancellationToken ct = default);
    Task<UserAccount> CreateInitialAdminAsync(string username, string displayName, string password, CancellationToken ct = default);
    Task<LoginResult> LoginAsync(string username, string password, CancellationToken ct = default);
    void Logout();
}

public interface ISessionContext
{
    UserAccount? CurrentUser { get; }
}

public interface ISecretProtector
{
    string Protect(string plainText);
    string? Unprotect(string protectedValue);
}

public interface ISettingsService
{
    AppSettings Current { get; }
    void Save(AppSettings settings);
    event EventHandler? Changed;
}

public interface ISpreadsheetService
{
    Task<TabularData> ImportAsync(string path, CancellationToken ct = default);
    Task ExportAsync(TabularData data, string path, CancellationToken ct = default);
}

public interface IBarcodeService
{
    RawImage Generate(BarcodeRequest request);
    BarcodeScanResult? Decode(RawImage image);
}

public interface IImageService
{
    byte[] Process(byte[] source, ImageEditRequest request);
    ImageInfo Inspect(byte[] source);
}

public interface IApiClient
{
    Task<ApiResponse> SendAsync(HttpMethod method, string relativeUrl, string? jsonBody, CancellationToken ct = default);
}
