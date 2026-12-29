using Meridian.Core;
using Meridian.Core.Abstractions;
using Meridian.Core.Configuration;
using Meridian.Core.Web;
using Meridian.Data;
using Meridian.Core.Reconstruction;
using Meridian.Core.Rendering;
using Meridian.Desktop.Rendering;
using Meridian.Desktop.ViewModels;
using Meridian.Desktop.Views;
using Microsoft.Extensions.DependencyInjection;

namespace Meridian.Desktop.Services;

public static class ServiceRegistration
{
    public static void Register(IServiceCollection s, AppPaths paths)
    {
        s.AddSingleton(paths);
        s.AddMeridianData(paths.DatabaseFile);
        s.AddMeridianCore();

        s.AddSingleton<ISecretProtector, DpapiSecretProtector>();
        s.AddSingleton<IImageService, WpfImageService>();
        s.AddSingleton<WpfCardRenderer>();
        s.AddSingleton<ICardImageRenderer>(sp => sp.GetRequiredService<WpfCardRenderer>());
        s.AddHttpClient<IApiClient, ApiClient>(c => c.Timeout = Timeout.InfiniteTimeSpan); // timeout handled by ApiClient

        s.AddSingleton(sp => new Meridian.Core.Projects.TemplateStore(Path.Combine(paths.Root, "templates"), Path.Combine(paths.Root, "template-assets")));
        s.AddSingleton<SheetRenderer>();
        s.AddSingleton<PrintSelection>();
        s.AddSingleton<IPrintWindowService, PrintWindowService>();
        s.AddSingleton<IDialogService, DialogService>();
        s.AddSingleton<IUploadConsent, UploadConsentService>();
        s.AddHttpClient<ICloudTextProvider, OpenAiCompatibleVisionClient>(c => c.Timeout = Timeout.InfiniteTimeSpan); // the client applies the configured timeout itself
        s.AddSingleton<ImageAnalysisService>();
        s.AddSingleton<INavigationService, NavigationService>();
        s.AddSingleton<IThemeService, ThemeService>();
        s.AddSingleton<IProjectPrompts, ProjectPrompts>();
        s.AddMeridianProjects(paths);

        s.AddTransient<MainViewModel>();
        s.AddTransient<DashboardViewModel>();
        s.AddSingleton<DesignerViewModel>(); // singleton: the open design must survive page changes
        s.AddTransient<DataViewModel>();
        s.AddSingleton<CardDataViewModel>(); // singleton: a running generation and the chosen options must survive page changes
        s.AddSingleton<CardholdersViewModel>(); // singleton: an unsaved form must survive page changes
        s.AddSingleton<BulkGenerationViewModel>(); // singleton: a running batch and its options must survive page changes
        s.AddTransient<BarcodeViewModel>();
        s.AddTransient<ImageViewModel>();
        s.AddSingleton<ImageToDesignViewModel>(); // singleton: a running analysis and its result must survive page changes
        s.AddTransient<WebServicesViewModel>();
        s.AddTransient<SettingsViewModel>();
        s.AddTransient<AboutViewModel>();
        s.AddTransient<PrintViewModel>();

        s.AddTransient<MainWindow>();
        s.AddTransient<PrintWindow>();
    }
}
