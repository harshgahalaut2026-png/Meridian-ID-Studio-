using System.Text.Json;

namespace Meridian.Core.Projects;

public sealed record RecentProject(string Path, string Name, DateTime LastOpenedUtc);

/// <summary>Most-recently-used project list persisted as JSON. Corrupt or missing storage simply yields an empty list.</summary>
public sealed class RecentProjectsStore
{
    private readonly string _file;
    private readonly int _max;
    private readonly TimeProvider _time;

    public RecentProjectsStore(string file, int max = 10, TimeProvider? time = null)
    {
        _file = file;
        _max = Math.Max(1, max);
        _time = time ?? TimeProvider.System;
    }

    public IReadOnlyList<RecentProject> GetAll(bool pruneMissing = true)
    {
        var list = Read();
        return pruneMissing ? list.Where(r => File.Exists(r.Path)).ToList() : list;
    }

    public void Add(string path, string name)
    {
        var full = System.IO.Path.GetFullPath(path);
        var list = Read().Where(r => !string.Equals(r.Path, full, StringComparison.OrdinalIgnoreCase)).ToList();
        list.Insert(0, new RecentProject(full, name, _time.GetUtcNow().UtcDateTime));
        Write(list.Take(_max).ToList());
    }

    public void Remove(string path)
    {
        var full = System.IO.Path.GetFullPath(path);
        Write(Read().Where(r => !string.Equals(r.Path, full, StringComparison.OrdinalIgnoreCase)).ToList());
    }

    public void Clear() => Write(new List<RecentProject>());

    private List<RecentProject> Read()
    {
        try
        {
            return File.Exists(_file)
                ? JsonSerializer.Deserialize<List<RecentProject>>(File.ReadAllText(_file)) ?? new List<RecentProject>()
                : new List<RecentProject>();
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return new List<RecentProject>();
        }
    }

    private void Write(List<RecentProject> list)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(_file))!);
        var temp = _file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(list));
        File.Move(temp, _file, overwrite: true);
    }
}
