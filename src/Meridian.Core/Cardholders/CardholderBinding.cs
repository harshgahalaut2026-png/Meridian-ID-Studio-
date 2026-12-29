using System.Collections.Immutable;
using Meridian.Core.Design;
using Meridian.Core.Models;
using Meridian.Core.Records;

namespace Meridian.Core.Cardholders;

/// <summary>Fills a design with one cardholder, using the same binder as spreadsheet records.</summary>
public static class CardholderBinding
{
    public static BoundCard Bind(CardDesign design, IReadOnlyList<CardholderField> fields, Cardholder record, string photoFolder)
    {
        var columns = fields.Select(f => f.Name).ToList();
        var row = fields.Select(f => record.ValueOf(f.Id)).ToArray();
        var table = new TabularData(columns, new List<string[]> { row });

        var mapping = Mapping(design, fields);
        var card = RecordBinder.Bind(design, mapping, RecordBinder.GetRecord(table, 0), photoFolder);

        DesignElement Frame(DesignElement e)
        {
            if (e is not ImageElement { AssetPath: not null } image || string.IsNullOrWhiteSpace(image.BoundField)) return e;
            var name = mapping.ColumnFor(image.BoundField) ?? image.BoundField.Trim();
            var field = fields.FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
            // no value means the binder kept the design's fallback picture, which this person's framing must not touch
            if (field is null || record.ValueOf(field.Id).Trim().Length == 0 || !record.Framing.TryGetValue(field.Id, out var framing)) return e;

            var (left, top, right, bottom) = framing.ToCrop();
            var width = 1 - image.CropLeft - image.CropRight;
            var height = 1 - image.CropTop - image.CropBottom;
            return image with
            {
                CropLeft = image.CropLeft + left * width, CropRight = image.CropRight + right * width,
                CropTop = image.CropTop + top * height, CropBottom = image.CropBottom + bottom * height
            };
        }

        DesignSurface Surface(DesignSurface s) => s with { Elements = s.Elements.Select(Frame).ToImmutableList() };
        return card with { Design = card.Design with { Front = Surface(card.Design.Front), Back = Surface(card.Design.Back) } };
    }

    /// <summary>Lets "IDNumber" in a design match the field "ID Number"; an exact name always wins.</summary>
    private static ColumnMapping Mapping(CardDesign design, IReadOnlyList<CardholderField> fields)
    {
        var names = DesignFields.Collect(design).Select(f => f.Name).ToList();
        var mapping = ColumnMapping.AutoMap(names, fields.Select(f => f.Name));
        foreach (var name in names)
            if (fields.Any(f => string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase)))
                mapping = mapping.With(name, null);
        return mapping;
    }

    /// <summary>Fields the design uses that no cardholder field provides (a template made elsewhere, or a renamed field).</summary>
    public static IReadOnlyList<BoundField> UndefinedFields(CardDesign design, IReadOnlyList<CardholderField> fields)
    {
        var mapping = Mapping(design, fields);
        var known = fields.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return DesignFields.Collect(design).Where(f => !known.Contains(mapping.ColumnFor(f.Name) ?? f.Name)).ToList();
    }
}
