namespace Meridian.Core.Cardholders;

/// <summary>Kind of value a cardholder field holds. Stored as a number: append new kinds, never reorder.</summary>
public enum FieldType { Text, Number, Date, Email, Phone, Image }

/// <summary>A field every cardholder can have. Designs bind to it by <see cref="Name"/>; values are stored by <see cref="Id"/>.</summary>
public sealed record CardholderField(long Id, string Name, FieldType Type, bool Required, int Order);

/// <summary>
/// How one person's photo is framed. Zoom 1 shows the whole picture; PanX / PanY move the visible window from
/// -1 (left / top) to 1 (right / bottom). The picture file is never changed.
/// </summary>
public sealed record PhotoFraming(double Zoom = 1, double PanX = 0, double PanY = 0)
{
    public const double MaxZoom = 4;

    /// <summary>Fractions cut from each side. Equal shares on both axes keep the picture's aspect ratio.</summary>
    public (double Left, double Top, double Right, double Bottom) ToCrop()
    {
        var zoom = double.IsFinite(Zoom) ? Math.Clamp(Zoom, 1, MaxZoom) : 1;
        var hidden = 1 - 1 / zoom;
        var x = double.IsFinite(PanX) ? Math.Clamp(PanX, -1, 1) : 0;
        var y = double.IsFinite(PanY) ? Math.Clamp(PanY, -1, 1) : 0;
        return (hidden * (1 + x) / 2, hidden * (1 + y) / 2, hidden * (1 - x) / 2, hidden * (1 - y) / 2);
    }
}

/// <summary>One person. Values hold text exactly as entered; image fields hold a file name inside the photo store.</summary>
public sealed record Cardholder
{
    public long Id { get; init; }
    public IReadOnlyDictionary<long, string> Values { get; init; } = new Dictionary<long, string>();
    public IReadOnlyDictionary<long, PhotoFraming> Framing { get; init; } = new Dictionary<long, PhotoFraming>();
    public DateTime CreatedUtc { get; init; }
    public DateTime UpdatedUtc { get; init; }

    public string ValueOf(long fieldId) => Values.TryGetValue(fieldId, out var v) ? v : string.Empty;

    /// <summary>The first filled text field, used to label the record in lists and file names.</summary>
    public string DisplayName(IReadOnlyList<CardholderField> fields)
    {
        foreach (var f in fields.Where(f => f.Type == FieldType.Text))
        {
            var value = ValueOf(f.Id).Trim();
            if (value.Length > 0) return value;
        }
        return Id == 0 ? "New cardholder" : $"Cardholder {Id}";
    }
}

public interface ICardholderRepository
{
    Task<IReadOnlyList<CardholderField>> GetFieldsAsync(CancellationToken ct = default);
    /// <summary>Inserts when Id is 0, otherwise updates. Returns the stored field.</summary>
    Task<CardholderField> SaveFieldAsync(CardholderField field, CancellationToken ct = default);
    Task DeleteFieldAsync(long id, CancellationToken ct = default);
    Task<IReadOnlyList<Cardholder>> ListAsync(CancellationToken ct = default);
    Task<Cardholder> SaveAsync(Cardholder cardholder, CancellationToken ct = default);
    Task DeleteAsync(long id, CancellationToken ct = default);
}

/// <summary>A problem with what the user typed or chose. The message is safe to show.</summary>
public sealed class CardholderException : Exception
{
    public CardholderException(string message, Exception? inner = null) : base(message, inner) { }
}
