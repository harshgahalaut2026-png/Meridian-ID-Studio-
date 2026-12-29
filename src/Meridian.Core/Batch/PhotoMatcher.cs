namespace Meridian.Core.Batch;

public enum PhotoMatchStatus { Matched, NoPhoto, SeveralPhotos, DuplicateIdentifier, EmptyIdentifier, Unreadable }

public sealed record PhotoMatch(int RecordIndex, string Identifier, string? File, PhotoMatchStatus Status);

public sealed record PhotoMatchPlan(IReadOnlyList<PhotoMatch> Matches, IReadOnlyList<string> UnusedFiles);

/// <summary>Exact (case-insensitive) file-name matching. Anything ambiguous is reported and never assigned.</summary>
public static class PhotoMatcher
{
    private static readonly string[] Extensions = { ".jpg", ".jpeg", ".png" };

    public static PhotoMatchPlan Plan(IReadOnlyList<string> identifiers, IEnumerable<string> files)
    {
        var byName = files.Where(f => Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .GroupBy(f => Path.GetFileNameWithoutExtension(f).Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var keys = identifiers.Select(Key).ToList();
        var repeated = keys.Where(k => k.Length > 0).GroupBy(k => k, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var matches = new List<PhotoMatch>(keys.Count);
        for (var i = 0; i < keys.Count; i++)
        {
            var key = keys[i];
            var found = key.Length > 0 && byName.TryGetValue(key, out var list) ? list : null;
            if (found is not null) used.UnionWith(found);
            var status = key.Length == 0 ? PhotoMatchStatus.EmptyIdentifier
                : repeated.Contains(key) ? PhotoMatchStatus.DuplicateIdentifier
                : found is null ? PhotoMatchStatus.NoPhoto
                : found.Count > 1 ? PhotoMatchStatus.SeveralPhotos
                : PhotoMatchStatus.Matched;
            matches.Add(new PhotoMatch(i, identifiers[i], status == PhotoMatchStatus.Matched ? found![0] : null, status));
        }
        return new PhotoMatchPlan(matches, byName.Values.SelectMany(v => v).Where(f => !used.Contains(f)).ToList());
    }

    // an identifier may be written as "1001" or "1001.jpg"
    private static string Key(string value)
    {
        var text = value.Trim();
        return Extensions.Contains(Path.GetExtension(text), StringComparer.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(text) : text;
    }
}
