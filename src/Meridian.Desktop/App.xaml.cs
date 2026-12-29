using System.IO;
using System.Windows;
using System.Windows.Threading;
using Meridian.Core.Abstractions;
using Meridian.Core.Configuration;
using Meridian.Data;
using Meridian.Desktop.Services;
using Meridian.Desktop.ViewModels;
using Meridian.Desktop.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;

namespace Meridian.Desktop;

public partial class App : Application
{
    private IHost? _host;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Log.Fatal(args.ExceptionObject as Exception, "Unhandled domain exception");
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Log.Error(args.Exception, "Unobserved task exception");
            args.SetObserved();
        };

        try
        {
            var paths = AppPaths.Default();
            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Information()
                .WriteTo.File(Path.Combine(paths.LogsDirectory, "meridian-.log"),
                    rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14)
                .CreateLogger();

            _host = Host.CreateDefaultBuilder()
                .UseSerilog(Log.Logger, dispose: true)
                .ConfigureServices(services => ServiceRegistration.Register(services, paths))
                .Build();
            await _host.StartAsync();

            await _host.Services.GetRequiredService<DatabaseMigrator>().MigrateAsync();
            var settings = _host.Services.GetRequiredService<ISettingsService>();
            _host.Services.GetRequiredService<IThemeService>().Apply(settings.Current.Theme);

            var main = _host.Services.GetRequiredService<MainWindow>();
            MainWindow = main;
            main.Closed += (_, _) => Shutdown();
            main.Show();
            _host.Services.GetRequiredService<INavigationService>().NavigateTo<DashboardViewModel>();
            JobRecoveryPrompt.Run(paths, _host.Services.GetRequiredService<IDialogService>());
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "Startup failed");
            MessageBox.Show($"Meridian could not start.\n\n{ex.Message}\n\nDetails were written to the log file.",
                "Meridian", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_host is not null)
        {
            // block here: an async void exit handler lets the process end before the host and log are flushed
            Task.Run(() => _host.StopAsync(TimeSpan.FromSeconds(3))).GetAwaiter().GetResult();
            _host.Dispose();
        }
        base.OnExit(e);
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error(e.Exception, "Unhandled UI exception");
        MessageBox.Show($"An unexpected error occurred:\n\n{e.Exception.Message}", "Meridian",
            MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
