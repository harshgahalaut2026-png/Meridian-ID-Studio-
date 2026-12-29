using Meridian.Core.Abstractions;
using Meridian.Core.Barcode;
using Meridian.Core.Licensing;
using Meridian.Core.Configuration;
using Meridian.Core.Reconstruction;
using Meridian.Core.Security;
using Meridian.Core.Services;
using Meridian.Core.Spreadsheet;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Meridian.Core;

public static class CoreServiceCollectionExtensions
{
    /// <summary>Registers platform-neutral services. Requires <see cref="AppPaths"/> and the repositories to be registered.</summary>
    public static IServiceCollection AddMeridianCore(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>(_ => new Pbkdf2PasswordHasher());
        services.AddSingleton<ISettingsService, JsonSettingsService>();
        services.AddSingleton<AuthService>();
        services.AddSingleton<IAuthService>(sp => sp.GetRequiredService<AuthService>());
        services.AddSingleton<ISessionContext>(sp => sp.GetRequiredService<AuthService>());
        services.AddSingleton<ISpreadsheetService, SpreadsheetService>();
        services.AddSingleton<IBarcodeService, ZXingBarcodeService>();
        services.AddSingleton<IMachineIdProvider, WindowsMachineIdProvider>();
        services.AddSingleton<ILicensePublicKeyProvider>(_ => new FileLicensePublicKeyProvider());
        services.AddSingleton<ILicenseServer>(sp =>
        {
            var settings = sp.GetRequiredService<ISettingsService>();
            return new HttpLicenseServer(new HttpClient { Timeout = TimeSpan.FromSeconds(30) }, () => settings.Current.LicenseServerUrl);
        });
        services.AddSingleton(sp =>
        {
            var settings = sp.GetRequiredService<ISettingsService>();
            return new LicenseService(
                sp.GetRequiredService<AppPaths>(), sp.GetRequiredService<ISecretProtector>(), sp.GetRequiredService<ILicenseServer>(),
                sp.GetRequiredService<IMachineIdProvider>(), sp.GetRequiredService<ILicensePublicKeyProvider>(),
                sp.GetRequiredService<TimeProvider>(), () => settings.Current.EnforceLicense);
        });

        // ---- 1.2.0 image-to-design (the cloud text provider and the upload-consent prompt are registered by the desktop app) ----
        services.AddSingleton<GeometryAnalyzer>();
        services.AddSingleton<DesignReconstructor>();
        services.AddSingleton<IOcrEngine, UnavailableOcrEngine>();
        services.AddSingleton(sp => new CloudCredentialStore(
            Path.Combine(sp.GetRequiredService<AppPaths>().Root, "cloud-credentials.dat"), sp.GetRequiredService<ISecretProtector>()));
        services.AddSingleton<ICloudCredentials>(sp => sp.GetRequiredService<CloudCredentialStore>());
        return services;
    }
}
