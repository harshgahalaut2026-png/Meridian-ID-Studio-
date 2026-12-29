using System.Collections.Immutable;

namespace Meridian.Core.Design;

public enum AlignMode { Left, Right, Top, Bottom, CenterHorizontal, CenterVertical }

public enum ZOrderMove { BringForward, SendBackward, BringToFront, SendToBack }

/// <summary>
/// UI-independent editing engine for a two-sided card design: selection, move/resize/rotate, duplicate,
/// z-order, grouping, locking, alignment, clipboard and snapshot-based undo/redo.
/// Locked elements are never changed by move/resize/rotate/delete/align commands.
/// </summary>
public sealed class DesignEditor
{
    public const int MaxHistory = 200;
    public const double MinElementMm = 0.5;
    public const double PasteOffsetMm = 2.0;

    private readonly List<CardDesign> _undo = new();
    private readonly List<CardDesign> _redo = new();
    private readonly List<DesignElement> _clipboard = new();
    private HashSet<Guid> _selection = new();
    private int _pasteCount;
    private int _batchDepth;
    private CardDesign? _batchStart;

    public DesignEditor(CardDesign? design = null) => Design = design ?? CardDesign.Create(CardSize.Cr80);

    public CardDesign Design { get; private set; }
    public CardSide ActiveSide { get; private set; } = CardSide.Front;
    public DesignSurface ActiveSurface => Design.GetSurface(ActiveSide);
    public IReadOnlyCollection<Guid> Selection => _selection;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public int UndoDepth => _undo.Count;
    public int ClipboardCount => _clipboard.Count;

    /// <summary>Raised after any change to the design, selection or active side.</summary>
    public event EventHandler? Changed;

    // ---------- history ----------

    public bool Undo()
    {
        if (!CanUndo || _batchDepth > 0) return false;   // not in the middle of a drag
        _redo.Add(Design);
        Design = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        PruneSelection();
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public bool Redo()
    {
        if (!CanRedo || _batchDepth > 0) return false;   // not in the middle of a drag
        _undo.Add(Design);
        Design = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        PruneSelection();
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Groups many changes (e.g. a mouse drag) into one undo step. Dispose the result to finish.</summary>
    public IDisposable BeginBatch()
    {
        if (_batchDepth++ == 0) _batchStart = Design;
        return new BatchScope(this);
    }

    private void EndBatch()
    {
        if (--_batchDepth > 0) return;
        if (_batchStart is not null && _batchStart != Design) PushUndo(_batchStart);
        _batchStart = null;
    }

    private sealed class BatchScope : IDisposable
    {
        private DesignEditor? _owner;
        public BatchScope(DesignEditor owner) => _owner = owner;
        public void Dispose()
        {
            _owner?.EndBatch();
            _owner = null;
        }
    }

    private void PushUndo(CardDesign snapshot)
    {
        _undo.Add(snapshot);
        if (_undo.Count > MaxHistory) _undo.RemoveAt(0);
    }

    private void Commit(CardDesign next)
    {
        if (ReferenceEquals(next, Design) || next == Design) return;
        if (_batchDepth == 0) PushUndo(Design);
        Design = next;
        _redo.Clear();
        PruneSelection();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void CommitSurface(DesignSurface surface) => Commit(Design.WithSurface(ActiveSide, surface));

    private void PruneSelection()
    {
        var ids = ActiveSurface.Elements.Select(e => e.Id).ToHashSet();
        _selection = _selection.Where(ids.Contains).ToHashSet();
    }

    // ---------- sides and selection ----------

    public void SwitchSide(CardSide side)
    {
        if (side == ActiveSide) return;
        ActiveSide = side;
        _selection = new HashSet<Guid>();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Selects elements (group members are selected together). Unknown ids are ignored.</summary>
    public void Select(IEnumerable<Guid> ids, bool additive = false)
    {
        var chosen = Resolve(ids, includeLocked: true).Select(e => e.Id);
        _selection = additive ? _selection.Union(chosen).ToHashSet() : chosen.ToHashSet();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void SelectAll() => Select(ActiveSurface.Elements.Select(e => e.Id));

    public void ClearSelection()
    {
        if (_selection.Count == 0) return;
        _selection = new HashSet<Guid>();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Topmost visible element under the point (mm), or null.</summary>
    public DesignElement? HitTest(double xMm, double yMm) =>
        ActiveSurface.Elements.Reverse().FirstOrDefault(e => e.Visible && Geometry.HitTest(e, xMm, yMm));

    private List<DesignElement> Resolve(IEnumerable<Guid> ids, bool includeLocked)
    {
        var wanted = ids.ToHashSet();
        var elements = ActiveSurface.Elements;
        var groups = elements.Where(e => wanted.Contains(e.Id) && e.GroupId.HasValue)
            .Select(e => e.GroupId!.Value).ToHashSet();
        return elements
            .Where(e => wanted.Contains(e.Id) || (e.GroupId.HasValue && groups.Contains(e.GroupId.Value)))
            .Where(e => includeLocked || !e.Locked)
            .ToList();
    }

    private int ReplaceMany(IReadOnlyCollection<DesignElement> targets, Func<DesignElement, DesignElement> change)
    {
        if (targets.Count == 0) return 0;
        var ids = targets.Select(t => t.Id).ToHashSet();
        var updated = ActiveSurface.Elements.Select(e => ids.Contains(e.Id) ? change(e) : e).ToImmutableList();
        // NaN or infinity (both can be typed into a number box) would break drawing and make the project unsaveable.
        if (updated.Any(e => ids.Contains(e.Id) && !HasFiniteNumbers(e))) return 0;
        CommitSurface(ActiveSurface with { Elements = updated });
        return targets.Count;
    }

    // ---------- add / remove / change ----------

    private static bool HasFiniteNumbers(DesignElement e)
    {
        static bool All(params double[] values) => values.All(double.IsFinite);
        return All(e.X, e.Y, e.Width, e.Height, e.RotationDeg, e.Opacity) && e switch
        {
            TextElement t => All(t.FontSizePt, t.LineSpacing, t.LetterSpacingPt, t.BoxBorderWidthMm, t.BoxCornerRadiusMm),
            ShapeElement s => All(s.StrokeWidthMm, s.CornerRadiusMm),
            ImageElement i => All(i.CropLeft, i.CropTop, i.CropRight, i.CropBottom, i.BorderWidthMm),
            _ => true
        };
    }

    public DesignElement Add(DesignElement element, bool select = true)
    {
        if (element.Width < MinElementMm || element.Height < MinElementMm)
            throw new ArgumentOutOfRangeException(nameof(element), "Element must be at least 0.5 mm wide and high.");
        if (!HasFiniteNumbers(element)) throw new ArgumentOutOfRangeException(nameof(element), "Element has a value that is not a number.");
        var toAdd = ActiveSurface.Elements.Any(e => e.Id == element.Id) ? element with { Id = Guid.NewGuid() } : element;
        CommitSurface(ActiveSurface with { Elements = ActiveSurface.Elements.Add(toAdd) });
        if (select) Select(new[] { toAdd.Id });
        return toAdd;
    }

    /// <summary>
    /// Puts an image behind everything on the active side, as large as fits without changing its proportions,
    /// centred and locked. One undo step.
    /// </summary>
    public ImageElement AddBackground(string assetPath, int pixelWidth, int pixelHeight)
    {
        if (pixelWidth <= 0 || pixelHeight <= 0) throw new ArgumentOutOfRangeException(nameof(pixelWidth), "The image has no size.");
        var card = Design.Size;
        var scale = Math.Min(card.WidthMm / pixelWidth, card.HeightMm / pixelHeight);
        var (w, h) = (pixelWidth * scale, pixelHeight * scale);
        if (w < MinElementMm || h < MinElementMm) throw new ArgumentException("The image is too narrow to use as a background.");
        var background = new ImageElement
        {
            Name = "Background", AssetPath = assetPath, Fit = ImageFit.Fit, Locked = true,
            X = (card.WidthMm - w) / 2, Y = (card.HeightMm - h) / 2, Width = w, Height = h
        };
        CommitSurface(ActiveSurface with { Elements = ActiveSurface.Elements.Insert(0, background) });
        Select(new[] { background.Id });
        return background;
    }

    /// <summary>Adds (index -1), moves or removes (position null or off the card) a guide. One undo step.</summary>
    public void SetGuide(bool vertical, int index, double? positionMm)
    {
        var list = vertical ? ActiveSurface.VerticalGuidesMm : ActiveSurface.HorizontalGuidesMm;
        var limit = vertical ? Design.Size.WidthMm : Design.Size.HeightMm;
        var keep = positionMm is { } p && p >= 0 && p <= limit;
        if (index < 0 && !keep) return;
        if (index >= list.Count) return;
        var next = index < 0 ? list.Add(positionMm!.Value) : keep ? list.SetItem(index, positionMm!.Value) : list.RemoveAt(index);
        CommitSurface(vertical ? ActiveSurface with { VerticalGuidesMm = next } : ActiveSurface with { HorizontalGuidesMm = next });
    }

    public int Remove(IEnumerable<Guid> ids)
    {
        var targets = Resolve(ids, includeLocked: false);
        if (targets.Count == 0) return 0;
        var remove = targets.Select(t => t.Id).ToHashSet();
        CommitSurface(ActiveSurface with { Elements = ActiveSurface.Elements.RemoveAll(e => remove.Contains(e.Id)) });
        return targets.Count;
    }

    public int Move(IEnumerable<Guid> ids, double dxMm, double dyMm) =>
        ReplaceMany(Resolve(ids, false), e => e with { X = e.X + dxMm, Y = e.Y + dyMm });

    public bool SetBounds(Guid id, double x, double y, double width, double height)
    {
        var target = Resolve(new[] { id }, false).FirstOrDefault(e => e.Id == id);
        if (target is null) return false;
        var w = Math.Max(MinElementMm, width);
        var h = Math.Max(MinElementMm, height);
        return ReplaceMany(new[] { target }, e => e with { X = x, Y = y, Width = w, Height = h }) == 1;
    }

    public int SetRotation(IEnumerable<Guid> ids, double degrees)
    {
        var normalized = ((degrees % 360) + 360) % 360;
        return ReplaceMany(Resolve(ids, false), e => e with { RotationDeg = normalized });
    }

    /// <summary>Applies an arbitrary property change (text properties, colours, bindings...). The element id cannot change.</summary>
    public bool Update(Guid id, Func<DesignElement, DesignElement> change)
    {
        var target = Resolve(new[] { id }, false).FirstOrDefault(e => e.Id == id);
        if (target is null) return false;
        return ReplaceMany(new[] { target }, e => change(e) with { Id = e.Id }) == 1;
    }

    public int SetLocked(IEnumerable<Guid> ids, bool locked) =>
        ReplaceMany(Resolve(ids, true), e => e.Locked == locked ? e : e with { Locked = locked });

    public int SetVisible(IEnumerable<Guid> ids, bool visible) =>
        ReplaceMany(Resolve(ids, false), e => e with { Visible = visible });

    // ---------- duplicate / clipboard / sides ----------

    private static List<DesignElement> CloneWithNewIds(IEnumerable<DesignElement> source, double dx, double dy)
    {
        var groupMap = new Dictionary<Guid, Guid>();
        return source.Select(e =>
        {
            Guid? group = e.GroupId;
            if (group is { } g)
            {
                if (!groupMap.TryGetValue(g, out var mapped)) groupMap[g] = mapped = Guid.NewGuid();
                group = mapped;
            }
            return e with { Id = Guid.NewGuid(), X = e.X + dx, Y = e.Y + dy, GroupId = group };
        }).ToList();
    }

    private IReadOnlyList<Guid> AppendAndSelect(List<DesignElement> clones)
    {
        if (clones.Count == 0) return Array.Empty<Guid>();
        CommitSurface(ActiveSurface with { Elements = ActiveSurface.Elements.AddRange(clones) });
        var ids = clones.Select(c => c.Id).ToList();
        Select(ids);
        return ids;
    }

    public IReadOnlyList<Guid> Duplicate(IEnumerable<Guid> ids, double offsetMm = PasteOffsetMm) =>
        AppendAndSelect(CloneWithNewIds(Resolve(ids, true), offsetMm, offsetMm));

    public int Copy(IEnumerable<Guid> ids)
    {
        var copied = Resolve(ids, true);
        if (copied.Count == 0) return 0;   // keep what was copied before
        _clipboard.Clear();
        _clipboard.AddRange(copied);
        _pasteCount = 0;
        return _clipboard.Count;
    }

    public IReadOnlyList<Guid> Paste()
    {
        if (_clipboard.Count == 0) return Array.Empty<Guid>();
        _pasteCount++;
        var offset = PasteOffsetMm * _pasteCount;
        // pasted copies are never locked, so they can be positioned immediately
        return AppendAndSelect(CloneWithNewIds(_clipboard, offset, offset).Select(c => c with { Locked = false }).ToList());
    }

    /// <summary>Copies elements to the other side of the card at the same position. The active side does not change.</summary>
    public int CopyToOtherSide(IEnumerable<Guid> ids)
    {
        var source = Resolve(ids, true);
        if (source.Count == 0) return 0;
        var other = ActiveSide == CardSide.Front ? CardSide.Back : CardSide.Front;
        var surface = Design.GetSurface(other);
        var clones = CloneWithNewIds(source, 0, 0);
        Commit(Design.WithSurface(other, surface with { Elements = surface.Elements.AddRange(clones) }));
        return clones.Count;
    }

    // ---------- z-order, grouping, alignment ----------

    public bool Reorder(IEnumerable<Guid> ids, ZOrderMove move)
    {
        var selected = Resolve(ids, true).Select(e => e.Id).ToHashSet();
        if (selected.Count == 0) return false;
        var list = ActiveSurface.Elements.ToList();

        switch (move)
        {
            case ZOrderMove.BringForward:
                for (var i = list.Count - 2; i >= 0; i--)
                    if (selected.Contains(list[i].Id) && !selected.Contains(list[i + 1].Id))
                        (list[i], list[i + 1]) = (list[i + 1], list[i]);
                break;
            case ZOrderMove.SendBackward:
                for (var i = 1; i < list.Count; i++)
                    if (selected.Contains(list[i].Id) && !selected.Contains(list[i - 1].Id))
                        (list[i], list[i - 1]) = (list[i - 1], list[i]);
                break;
            case ZOrderMove.BringToFront:
                list = list.Where(e => !selected.Contains(e.Id)).Concat(list.Where(e => selected.Contains(e.Id))).ToList();
                break;
            case ZOrderMove.SendToBack:
                list = list.Where(e => selected.Contains(e.Id)).Concat(list.Where(e => !selected.Contains(e.Id))).ToList();
                break;
        }

        var before = ActiveSurface.Elements;
        if (before.SequenceEqual(list)) return false;
        CommitSurface(ActiveSurface with { Elements = list.ToImmutableList() });
        return true;
    }

    public Guid? Group(IEnumerable<Guid> ids)
    {
        var targets = Resolve(ids, false);
        if (targets.Count < 2) return null;
        var group = Guid.NewGuid();
        ReplaceMany(targets, e => e with { GroupId = group });
        return group;
    }

    public int Ungroup(IEnumerable<Guid> ids) =>
        ReplaceMany(Resolve(ids, false).Where(e => e.GroupId.HasValue).ToList(), e => e with { GroupId = null });

    /// <summary>Aligns to the selection bounds (2+ elements) or to the card (single element).</summary>
    public int Align(IEnumerable<Guid> ids, AlignMode mode)
    {
        var targets = Resolve(ids, false);
        if (targets.Count == 0) return 0;
        var reference = targets.Count >= 2
            ? Geometry.UnionOf(targets.Select(Geometry.RotatedBounds))!.Value
            : new RectD(0, 0, Design.Size.WidthMm, Design.Size.HeightMm);

        return ReplaceMany(targets, e =>
        {
            var b = Geometry.RotatedBounds(e);
            double dx = 0, dy = 0;
            switch (mode)
            {
                case AlignMode.Left: dx = reference.X - b.X; break;
                case AlignMode.Right: dx = reference.Right - b.Right; break;
                case AlignMode.Top: dy = reference.Y - b.Y; break;
                case AlignMode.Bottom: dy = reference.Bottom - b.Bottom; break;
                case AlignMode.CenterHorizontal: dx = reference.CenterX - b.CenterX; break;
                case AlignMode.CenterVertical: dy = reference.CenterY - b.CenterY; break;
            }
            return e with { X = e.X + dx, Y = e.Y + dy };
        });
    }

    /// <summary>Spreads 3+ elements so the gaps between them are equal; the outermost two stay in place.</summary>
    public int Distribute(IEnumerable<Guid> ids, bool horizontal)
    {
        var targets = Resolve(ids, false);
        if (targets.Count < 3) return 0;

        var items = targets
            .Select(el => (Element: el, Bounds: Geometry.RotatedBounds(el)))
            .OrderBy(t => horizontal ? t.Bounds.CenterX : t.Bounds.CenterY)
            .ToList();
        var first = items[0].Bounds;
        var last = items[^1].Bounds;
        var span = horizontal ? last.Right - first.X : last.Bottom - first.Y;
        var total = items.Sum(t => horizontal ? t.Bounds.Width : t.Bounds.Height);
        var gap = (span - total) / (items.Count - 1);

        var shifts = new Dictionary<Guid, double>();
        var cursor = horizontal ? first.X : first.Y;
        foreach (var item in items)
        {
            var start = horizontal ? item.Bounds.X : item.Bounds.Y;
            var size = horizontal ? item.Bounds.Width : item.Bounds.Height;
            shifts[item.Element.Id] = cursor - start;
            cursor += size + gap;
        }

        return ReplaceMany(targets, el => horizontal
            ? el with { X = el.X + shifts[el.Id] }
            : el with { Y = el.Y + shifts[el.Id] });
    }

    // ---------- card-level settings ----------

    public void SetCardSize(CardSize size)
    {
        if (!size.IsValid)
            throw new ArgumentOutOfRangeException(nameof(size), $"Card size must be {CardSize.MinMm}-{CardSize.MaxMm} mm.");
        // Guides that would end up off the smaller card are dropped in the same undo step.
        DesignSurface Trim(DesignSurface s) => s.VerticalGuidesMm.Any(g => g > size.WidthMm) || s.HorizontalGuidesMm.Any(g => g > size.HeightMm)
            ? s with { VerticalGuidesMm = s.VerticalGuidesMm.RemoveAll(g => g > size.WidthMm), HorizontalGuidesMm = s.HorizontalGuidesMm.RemoveAll(g => g > size.HeightMm) }
            : s;
        Commit(Design with { Size = size, Front = Trim(Design.Front), Back = Trim(Design.Back) });
    }

    public void SetOrientation(CardOrientation orientation) => SetCardSize(Design.Size.WithOrientation(orientation));

    public void SetBackgroundColor(string colorHex)
    {
        if (!ColorHex.IsValid(colorHex)) throw new ArgumentException("Colour must look like #RRGGBB or #AARRGGBB.", nameof(colorHex));
        CommitSurface(ActiveSurface with { BackgroundColorHex = colorHex });
    }

    /// <summary>Replaces the design as one undoable step.</summary>
    public void ReplaceDesign(CardDesign design)
    {
        if (!ReferenceEquals(design, Design)) Commit(design);
    }

    /// <summary>Replaces the whole design (e.g. after opening a project) and clears history and selection.</summary>
    public void Load(CardDesign design)
    {
        Design = design;
        _undo.Clear();
        _redo.Clear();
        _selection = new HashSet<Guid>();
        ActiveSide = CardSide.Front;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
