using System.Text.Json;
using System.Text.Json.Serialization;
using Meridian.Core.Abstractions;
using Meridian.Core.Models;
using Microsoft.Extensions.Logging;

namespace Meridian.Core.Configuration;

public sealed class JsonSettingsService : ISettingsService
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _file;
    private readonly ILogger<JsonSettingsService> _log;
    private readonly object _gate = new();

    public JsonSettingsService(AppPaths paths, ILogger<JsonSettingsService> log)
    {
        _file = paths.SettingsFile;
        _log = log;
        Current = Load();
    }

    public AppSettings Current { get; private set; }
    public event EventHandler? Changed;

    public void Save(AppSettings settings)
    {
        lock (_gate)
        {
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(settings, Options));
            File.Move(tmp, _file, overwrite: true);
            Current = settings;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private AppSettings Load()
    {
        if (!File.Exists(_file)) return new AppSettings();
        try
        {
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_file), Options) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(ex, "Settings file is unreadable; defaults will be used and the bad file kept as .bad");
            try { File.Copy(_file, _file + ".bad", overwrite: true); } catch (Exception copy) when (copy is IOException or UnauthorizedAccessException) { }
            return new AppSettings();
        }
    }
}
