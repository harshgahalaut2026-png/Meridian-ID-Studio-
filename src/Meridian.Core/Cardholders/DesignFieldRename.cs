using System.Collections.Immutable;
using System.Text.RegularExpressions;
using Meridian.Core.Design;

namespace Meridian.Core.Cardholders;

/// <summary>Points a design at a renamed field: bound objects and {{Field|filters}} placeholders.</summary>
public static class DesignFieldRename
{
    public static CardDesign Apply(CardDesign design, string oldName, string newName)
    {
        var token = new Regex(@"(\{\{\s*)" + Regex.Escape(oldName) + @"(?=\s*(\||\}\}))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        var changed = false;
        bool Is(string? bound) => string.Equals(bound?.Trim(), oldName, StringComparison.OrdinalIgnoreCase);

        DesignElement Rewrite(DesignElement e)
        {
            DesignElement result = e switch
            {
                TextElement t => RenameText(t),
                BarcodeElement b => b with
                {
                    BoundField = Is(b.BoundField) ? newName : b.BoundField,
                    Content = token.Replace(b.Content, m => m.Groups[1].Value + newName)
                },
                ImageElement i when Is(i.BoundField) => i with { BoundField = newName },
                _ => e
            };
            if (!result.Equals(e)) changed = true;
            return result;
        }

        TextElement RenameText(TextElement t)
        {
            var text = token.Replace(t.Text, m => m.Groups[1].Value + newName);
            var bound = Is(t.BoundField) ? newName : t.BoundField;
            // leave the object untouched when nothing matched, so rich-text runs stay aligned
            return text == t.Text && bound == t.BoundField ? t : t with { Text = text, BoundField = bound };
        }

        DesignSurface Surface(DesignSurface s) => s with { Elements = s.Elements.Select(Rewrite).ToImmutableList() };
        var renamed = design with { Front = Surface(design.Front), Back = Surface(design.Back) };
        return changed ? renamed : design;
    }
}
