using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Meridian.Core.Projects;

public static class ProjectSerializer
{
    internal static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public static string ToJson(MeridianProject project) => JsonSerializer.Serialize(project, Options);

    /// <summary>Parses and version-checks project.json. Throws <see cref="ProjectFormatException"/> with a user-friendly message on any problem.</summary>
    public static MeridianProject FromJson(string json)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new ProjectFormatException("The project file is damaged (its content is not valid JSON).", ex);
        }

        if (root is not JsonObject obj)
            throw new ProjectFormatException("The project file is damaged (unexpected content).");

        int version;
        try
        {
            version = obj["formatVersion"]?.GetValue<int>() ?? throw new ProjectFormatException("The project file has no version information.");
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException)
        {
            throw new ProjectFormatException("The project file has an invalid version number.", ex);
        }

        if (version > ProjectFormat.CurrentVersion)
            throw new ProjectFormatException(
                $"This project was created by a newer version of Meridian (file format {version}; this version understands up to {ProjectFormat.CurrentVersion}). Please update Meridian to open it.");
        if (version < ProjectFormat.MinSupportedVersion)
            throw new ProjectFormatException($"This project uses an old file format ({version}) that this version of Meridian can no longer open.");

        root = ProjectMigrator.Migrate(obj, version);

        try
        {
            var project = JsonSerializer.Deserialize<MeridianProject>(root.ToJsonString(), Options)
                          ?? throw new ProjectFormatException("The project file is empty.");
            return project with { FormatVersion = ProjectFormat.CurrentVersion };
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            throw new ProjectFormatException("The project file content is not valid: " + ex.Message, ex);
        }
    }
}

/// <summary>Upgrades older project.json versions step by step. Version 1 is the first format, so there is nothing to migrate yet.</summary>
public static class ProjectMigrator
{
    public static JsonObject Migrate(JsonObject root, int fromVersion)
    {
        // Pattern for the future:  if (fromVersion < 2) { ...mutate root...; root["formatVersion"] = 2; }
        return root;
    }
}
