using Meridian.Core.Imaging;

namespace Meridian.Core.Cardholders;

/// <summary>
/// Meridian's own copies of the pictures used by cardholders. The chosen file is only read, so the original is never
/// modified, and moving or deleting it later does not break a record.
/// </summary>
public sealed class PhotoStore
{
    public const long MaxFileBytes = 50L * 1024 * 1024;
    private static readonly string[] Allowed = { ".png", ".jpg", ".jpeg", ".bmp", ".gif" };
    public const string DialogFilter = "Images (*.png;*.jpg;*.jpeg;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif";

    public PhotoStore(string directory) => Folder = directory;

    public string Folder { get; }

    /// <returns>Why a file cannot be used as a cardholder picture, otherwise null.</returns>
    public static string? Problem(string sourcePath)
    {
        var extension = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (Array.IndexOf(Allowed, extension) < 0) return $"'{extension}' files are not supported. Use PNG, JPEG, BMP or GIF.";
        try
        {
            var info = new FileInfo(sourcePath);
            if (!info.Exists) return "The picture file no longer exists.";
            if (info.Length == 0) return "The picture file is empty.";
            if (info.Length > MaxFileBytes) return $"The picture is larger than {MaxFileBytes / (1024 * 1024)} MB.";
            var size = ImageSizeReader.TryRead(File.ReadAllBytes(sourcePath));
            if (size is null) return "This file could not be read as a picture. It may be damaged.";
            return ImageLimits.Problem(size.Value.Width, size.Value.Height) is { } limit ? "The picture cannot be used: " + limit + "." : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "The picture cannot be read: " + ex.Message;
        }
    }

    /// <summary>Copies a picture into the store and returns its new file name.</summary>
    public string Import(string sourcePath)
    {
        var extension = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (Array.IndexOf(Allowed, extension) < 0)
            throw new CardholderException($"'{extension}' files are not supported. Use PNG, JPEG, BMP or GIF.");
        try
        {
            var info = new FileInfo(sourcePath);
            if (!info.Exists) throw new CardholderException("The picture file no longer exists.");
            if (info.Length == 0) throw new CardholderException("The picture file is empty.");
            if (info.Length > MaxFileBytes) throw new CardholderException($"The picture is larger than {MaxFileBytes / (1024 * 1024)} MB.");

            var bytes = File.ReadAllBytes(sourcePath);
            var size = ImageSizeReader.TryRead(bytes)
                       ?? throw new CardholderException("This file could not be read as a picture. It may be damaged.");
            if (ImageLimits.Problem(size.Width, size.Height) is { } problem) throw new CardholderException("The picture cannot be used: " + problem + ".");

            Directory.CreateDirectory(Folder);
            var name = Guid.NewGuid().ToString("N") + extension;
            var target = Path.Combine(Folder, name);
            File.WriteAllBytes(target + ".part", bytes);
            File.Move(target + ".part", target);
            return name;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new CardholderException("The picture could not be copied: " + ex.Message, ex);
        }
    }

    /// <summary>Full path of a stored picture; null when the name is empty or is not a plain file name.</summary>
    public string? PathOf(string? name) =>
        string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) || name.Contains(':') || name is "." or ".."
            ? null : Path.Combine(Folder, name);

    public void Delete(string? name)
    {
        if (PathOf(name) is not { } path) return;
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a leftover copy is harmless */ }
    }
}
