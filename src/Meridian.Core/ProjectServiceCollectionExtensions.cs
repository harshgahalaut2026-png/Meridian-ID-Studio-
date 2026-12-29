using Meridian.Core.Cardholders;
using Meridian.Core.Configuration;
using Meridian.Core.Design;
using Meridian.Core.Projects;
using Meridian.Core.Records;
using Microsoft.Extensions.DependencyInjection;

namespace Meridian.Core;

public static class ProjectServiceCollectionExtensions
{
    /// <summary>Registers the single open-project session with recovery, recent-projects and image-cache folders under the app data folder.</summary>
    public static IServiceCollection AddMeridianProjects(this IServiceCollection services, AppPaths paths)
    {
        services.AddSingleton(_ => new ProjectSession(
            new DesignEditor(),
            new AutosaveManager(Path.Combine(paths.Root, "recovery")),
            new RecentProjectsStore(Path.Combine(paths.Root, "recent-projects.json")),
            Path.Combine(paths.Root, "asset-cache"),
            typeof(ProjectSession).Assembly.GetName().Version?.ToString(3)));
        services.AddSingleton(_ => new PhotoStore(Path.Combine(paths.Root, "photos")));
        services.AddSingleton(_ => new ImportMappingStore(Path.Combine(paths.Root, "import-mapping.json")));
        services.AddSingleton<CardholderLibrary>();   // needs an ICardholderRepository (Meridian.Data)
        services.AddSingleton<CardDataSession>();   // the designer requests it, so an opened project's data source is restored even before the Card data page is visited
        return services;
    }
}
