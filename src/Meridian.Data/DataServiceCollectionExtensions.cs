using Meridian.Core.Abstractions;
using Meridian.Core.Cardholders;
using Meridian.Data.Repositories;
using Microsoft.Extensions.DependencyInjection;

namespace Meridian.Data;

public static class DataServiceCollectionExtensions
{
    public static IServiceCollection AddMeridianData(this IServiceCollection services, string databaseFile)
    {
        services.AddSingleton(new SqliteDatabase(databaseFile));
        services.AddSingleton<DatabaseMigrator>();
        services.AddSingleton<IUserRepository, UserRepository>();
        services.AddSingleton<IDatasetRepository, DatasetRepository>();
        services.AddSingleton<IAuditRepository, AuditRepository>();
        services.AddSingleton<ICardholderRepository, CardholderRepository>();
        return services;
    }
}
