using System.Collections.Immutable;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Meridian.Core.Design;

namespace Meridian.Core.Projects;

/// <summary>
/// Reads and writes the native .meridian container: a ZIP holding project.json plus the embedded images in assets/.
/// In memory, images are ordinary file paths; saving embeds them (deduplicated by content), loading extracts them to a folder.
/// </summary>
public static class ProjectFile
{
    public static SaveResult Save(MeridianProject project, string path, CancellationToken ct = default,
        long maxTotalAssetBytes = ProjectFormat.MaxTotalAssetBytes)
    {
        long totalAssets = 0;
        var fullPath = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(fullPath)!;
        Directory.CreateDirectory(dir);
        // write to a temp file first so a failed save never destroys an existing project
        var temp = Path.Combine(dir, "." + Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");

        var missing = new List<string>();
        var written = new HashSet<string>(StringComparer.Ordinal);
        var pathToEntry = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                DesignElement Rewrite(DesignElement e)
                {
                    if (e is not ImageElement img || string.IsNullOrWhiteSpace(img.AssetPath)) return e;
                    ct.ThrowIfCancellationRequested();
                    var p = img.AssetPath;
                    if (p.StartsWith(ProjectFormat.AssetPrefix, StringComparison.Ordinal)) return e;
                    if (pathToEntry.TryGetValue(p, out var known)) return img with { AssetPath = ProjectFormat.AssetPrefix + known };
                    if (!File.Exists(p))
                    {
                        if (!missing.Contains(p, StringComparer.OrdinalIgnoreCase)) missing.Add(p);
                        return e;
                    }
                    if (new FileInfo(p).Length > ProjectFormat.MaxAssetBytes)
                        throw new ProjectFormatException($"The image '{Path.GetFileName(p)}' is larger than {ProjectFormat.MaxAssetBytes / 1024 / 1024} MB and cannot be embedded.");

                    string hash;
                    using (var hs = File.OpenRead(p)) hash = Convert.ToHexString(SHA256.HashData(hs))[..16].ToLowerInvariant();
                    var entryName = ProjectFormat.AssetFolder + hash + SafeExtension(p);
                    if (written.Add(entryName))
                    {
                        totalAssets += new FileInfo(p).Length;
                        if (totalAssets > maxTotalAssetBytes) throw new ProjectFormatException(TooLarge(maxTotalAssetBytes));
                        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
                        using var es = entry.Open();
                        using var src = File.OpenRead(p);
                        src.CopyTo(es);
                    }
                    pathToEntry[p] = entryName;
                    return img with { AssetPath = ProjectFormat.AssetPrefix + entryName };
                }

                DesignSurface RewriteSurface(DesignSurface s) => s with { Elements = s.Elements.Select(Rewrite).ToImmutableList() };

                var stamped = project with
                {
                    FormatVersion = ProjectFormat.CurrentVersion,
                    ModifiedUtc = DateTime.UtcNow,
                    Design = project.Design with { Front = RewriteSurface(project.Design.Front), Back = RewriteSurface(project.Design.Back) }
                };

                var manifest = zip.CreateEntry(ProjectFormat.ManifestEntry, CompressionLevel.Optimal);
                using var writer = new StreamWriter(manifest.Open(), new UTF8Encoding(false));
                writer.Write(ProjectSerializer.ToJson(stamped));
            }
            File.Move(temp, fullPath, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
        return new SaveResult(missing, written.Count);
    }

    /// <param name="extractDirectory">Folder that receives the embedded images (created if needed).</param>
    public static LoadResult Load(string path, string extractDirectory, CancellationToken ct = default,
        long maxTotalAssetBytes = ProjectFormat.MaxTotalAssetBytes)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("The project file was not found.", path);

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
            if (zip.Entries.Count > ProjectFormat.MaxEntries)
                throw new ProjectFormatException("The project file contains too many entries and was rejected.");

            // Sizes declared by the archive are checked up front; the bytes actually unpacked are counted again below.
            long declared = 0;
            foreach (var entry in zip.Entries)
            {
                if (!entry.FullName.StartsWith(ProjectFormat.AssetFolder, StringComparison.Ordinal)) continue;
                declared += entry.Length;
                if (declared > maxTotalAssetBytes) throw new ProjectFormatException(TooLarge(maxTotalAssetBytes));
            }

            var manifestEntry = zip.GetEntry(ProjectFormat.ManifestEntry)
                                ?? throw new ProjectFormatException("This is not a Meridian project: project.json is missing.");
            if (manifestEntry.Length > ProjectFormat.MaxManifestBytes)
                throw new ProjectFormatException("The project description is unreasonably large and was rejected.");

            string json;
            using (var reader = new StreamReader(manifestEntry.Open(), Encoding.UTF8)) json = reader.ReadToEnd();
            var project = ProjectSerializer.FromJson(json);

            Directory.CreateDirectory(extractDirectory);
            var warnings = new List<string>();
            long unpacked = 0;
            var extracted = new Dictionary<string, string?>(StringComparer.Ordinal);

            DesignElement Rewrite(DesignElement e)
            {
                if (e is not ImageElement img || img.AssetPath is null || !img.AssetPath.StartsWith(ProjectFormat.AssetPrefix, StringComparison.Ordinal)) return e;
                ct.ThrowIfCancellationRequested();
                if (!extracted.TryGetValue(img.AssetPath, out var target))
                {
                    target = Extract(zip, img.AssetPath, extractDirectory, warnings);
                    if (target is not null && (unpacked += new FileInfo(target).Length) > maxTotalAssetBytes)
                        throw new ProjectFormatException(TooLarge(maxTotalAssetBytes));
                    extracted[img.AssetPath] = target;
                }
                return img with { AssetPath = target };
            }

            DesignSurface RewriteSurface(DesignSurface s) => s with { Elements = s.Elements.Select(Rewrite).ToImmutableList() };

            var rewritten = project with
            {
                Design = project.Design with { Front = RewriteSurface(project.Design.Front), Back = RewriteSurface(project.Design.Back) }
            };
            return new LoadResult(rewritten, warnings, ProjectValidator.Validate(rewritten));
        }
        catch (InvalidDataException ex)
        {
            throw new ProjectFormatException("This file is not a valid Meridian project (it is not a readable archive).", ex);
        }
    }

    private static string TooLarge(long limit) =>
        $"The project's embedded images add up to more than {limit / (1024 * 1024)} MB. Use smaller images.";

    private static string? Extract(ZipArchive zip, string assetRef, string extractDirectory, List<string> warnings)
    {
        var name = assetRef[ProjectFormat.AssetPrefix.Length..];
        if (!IsSafeEntryName(name))
        {
            warnings.Add($"Ignored an unsafe image reference: {name}");
            return null;
        }
        var entry = zip.GetEntry(name);
        if (entry is null)
        {
            warnings.Add($"An embedded image is missing from the project file: {name}");
            return null;
        }
        if (entry.Length > ProjectFormat.MaxAssetBytes)
        {
            warnings.Add($"An embedded image is too large and was skipped: {name}");
            return null;
        }

        var target = Path.Combine(extractDirectory, Path.GetFileName(name));   // file name only: no path can escape the folder
        if (File.Exists(target) && new FileInfo(target).Length == entry.Length) return target;   // names are content hashes

        var part = target + ".part";
        try
        {
            using (var input = entry.Open())
            using (var output = File.Create(part))
            {
                var buffer = new byte[81920];
                long total = 0;
                int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += n;
                    if (total > ProjectFormat.MaxAssetBytes) throw new InvalidDataException("Embedded image is larger than allowed.");
                    output.Write(buffer, 0, n);
                }
            }
            File.Move(part, target, overwrite: true);
            return target;
        }
        catch (InvalidDataException)
        {
            TryDelete(part);
            warnings.Add($"An embedded image is damaged or too large and was skipped: {name}");
            return null;
        }
    }

    private static bool IsSafeEntryName(string name) =>
        name.StartsWith(ProjectFormat.AssetFolder, StringComparison.Ordinal)
        && name.Length > ProjectFormat.AssetFolder.Length
        && !name.Contains("..", StringComparison.Ordinal)
        && !name.Contains('\\') && !name.Contains(':')
        && name.IndexOf('/', ProjectFormat.AssetFolder.Length) < 0;

    private static string SafeExtension(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext.Length is > 1 and <= 8 && ext.Skip(1).All(char.IsAsciiLetterOrDigit) ? ext : ".bin";
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
