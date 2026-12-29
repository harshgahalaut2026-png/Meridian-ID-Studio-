using Meridian.Core.Design;
using Meridian.Core.Rendering;

namespace Meridian.Core.Projects;

public sealed class TemplateException : Exception
{
    public TemplateException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Reusable design templates: each one is a normal project file (so images travel with it) kept in one folder.
/// A template stores the card size, both sides and all objects, but no data source or output settings.
/// </summary>
public sealed class TemplateStore
{
    private readonly string _directory;
    private readonly string _assetCache;

    public TemplateStore(string directory, string assetCacheDirectory)
    {
        _directory = directory;
        _assetCache = assetCacheDirectory;
    }

    public IReadOnlyList<string> List()
    {
        if (!Directory.Exists(_directory)) return Array.Empty<string>();
        return Directory.EnumerateFiles(_directory, "*" + ProjectFormat.Extension)
            .Select(f => Path.GetFileNameWithoutExtension(f))
            .Where(n => !string.IsNullOrEmpty(n))
            .Select(n => n!)
            .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public bool Exists(string name) => File.Exists(PathFor(name));

    /// <summary>Saves the design as a template. Throws <see cref="TemplateException"/> for an unusable name or an existing one when <paramref name="overwrite"/> is false.</summary>
    public string Save(string name, CardDesign design, bool overwrite = false)
    {
        var path = PathFor(name);
        if (File.Exists(path) && !overwrite) throw new TemplateException($"A template named '{Path.GetFileNameWithoutExtension(path)}' already exists.");
        Directory.CreateDirectory(_directory);
        try
        {
            ProjectFile.Save(new MeridianProject { Name = Path.GetFileNameWithoutExtension(path), Design = design }, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new TemplateException($"The template could not be saved: {ex.Message}", ex);
        }
        return path;
    }

    public CardDesign Load(string name)
    {
        var path = PathFor(name);
        if (!File.Exists(path)) throw new TemplateException($"The template '{name}' no longer exists.");
        try
        {
            return ProjectFile.Load(path, Path.Combine(_assetCache, Path.GetFileNameWithoutExtension(path))).Project.Design;
        }
        catch (ProjectFormatException ex) { throw new TemplateException($"The template '{name}' could not be opened: {ex.Message}", ex); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new TemplateException($"The template '{name}' could not be read: {ex.Message}", ex); }
    }

    public void Delete(string name)
    {
        var path = PathFor(name);
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new TemplateException($"The template could not be deleted: {ex.Message}", ex); }
    }

    private string PathFor(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new TemplateException("Enter a name for the template.");
        var stem = OutputNamer.Sanitize(name.Trim(), string.Empty);
        if (string.IsNullOrWhiteSpace(stem)) throw new TemplateException("The template name has no usable characters.");
        return Path.Combine(_directory, stem + ProjectFormat.Extension);
    }
}
