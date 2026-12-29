using Meridian.Core.Abstractions;
using Meridian.Core.Barcode;

namespace Meridian.Core.Reconstruction;

public sealed record GeometryResult(string BackgroundHex, IReadOnlyList<DetectedElement> Elements, IReadOnlyList<string> Warnings);

/// <summary>
/// Local, network-free analysis in plain C#: background colour, solid and outlined rectangles, ellipses, straight lines,
/// photographic regions, decodable barcodes/QR codes, and text-like regions (which are located but NOT read - that needs an OCR engine).
/// It is a heuristic colour segmentation, not a trained model: complex artwork, gradients, diagonal lines and hollow ellipses are
/// not recovered as shapes and end up as cropped image regions.
/// </summary>
public sealed class GeometryAnalyzer
{
    internal const int MaxWorkSide = 1600;
    private const int MaxCodeAttempts = 30;
    private readonly IBarcodeService _barcodes;

    public GeometryAnalyzer(IBarcodeService barcodes) => _barcodes = barcodes;

    private sealed class Comp
    {
        public int Id, Key, Count, MinX, MinY, MaxX, MaxY;
        public long SumR, SumG, SumB;
        public int Width => MaxX - MinX + 1;
        public int Height => MaxY - MinY + 1;
    }

    private static int Key(int r, int g, int b) => ((r >> 5) << 6) | ((g >> 5) << 3) | (b >> 5);

    public GeometryResult Analyze(RawImage source, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        ImageOps.Validate(source);
        if (source.Width < 8 || source.Height < 8) throw new ReconstructionException("The image is too small to analyse (minimum 8 x 8 pixels).");

        var work = ImageOps.Downscale(source, MaxWorkSide, out var scale);
        int w = work.Width, h = work.Height, n = w * h;
        var rgb = ImageOps.ToRgb(work);
        var warnings = new List<string>();
        var elements = new List<DetectedElement>();
        var longSide = Math.Max(w, h);

        // ---- background ----
        var (br, bg, bb) = EstimateBackground(rgb, w, h);
        var bgKey = Key(br, bg, bb);
        var backgroundHex = ImageOps.Hex(br, bg, bb);

        var keys = new int[n];
        for (var i = 0; i < n; i++) keys[i] = Key(rgb[i * 3], rgb[i * 3 + 1], rgb[i * 3 + 2]);
        ct.ThrowIfCancellationRequested();
        progress?.Report(0.1);

        // ---- same-colour components ----
        var labels = new int[n];
        var comps = LabelByKey(keys, labels, w, h, rgb, ct);
        progress?.Report(0.3);

        // ---- barcodes and QR codes first, so their modules are never mistaken for rectangles or lines ----
        var claimed = new bool[n];
        var allInk = new bool[n];
        for (var i = 0; i < n; i++) allInk[i] = keys[i] != bgKey;
        var codeGrow = Math.Max(4, (int)(0.012 * longSide));   // must bridge the gaps between modules/bars
        var codeLabels = new int[n];
        LabelMask(Dilate(allInk, w, h, codeGrow, codeGrow), codeLabels, w, h, ct);
        var codeAttempts = 0;
        foreach (var r in CollectRegions(allInk, codeLabels, w, h).OrderByDescending(reg => (long)reg.Width * reg.Height))
        {
            ct.ThrowIfCancellationRequested();
            int bw = r.Width, bh = r.Height;
            var area = bw * bh;
            if (area < 0.003 * n || area > 0.6 * n || bw < 16 || bh < 16 || bw / (double)bh is < 0.15 or > 8) continue;
            var colours = DistinctColours(rgb, w, r);
            var density = r.Ink / (double)area;
            if (colours >= 20 && density >= 0.5) continue;   // photograph: do not waste decode attempts
            var ox = r.MinX * scale; var oy = r.MinY * scale; var ow = bw * scale; var oh = bh * scale;
            BarcodeScanResult? scan = null;
            if (codeAttempts < MaxCodeAttempts)
            {
                codeAttempts++;
                var padX = Math.Max(4, ow / 10); var padY = Math.Max(4, oh / 10);
                var cx = Math.Max(0, ox - padX); var cy = Math.Max(0, oy - padY);
                var crop = ImageOps.Crop(source, cx, cy, Math.Min(source.Width - cx, ow + 2 * padX), Math.Min(source.Height - cy, oh + 2 * padY));
                try { scan = _barcodes.Decode(crop); } catch (Exception ex) when (ex is not OperationCanceledException) { scan = null; }
            }
            DetectedElement? found = null;
            if (scan is not null && !string.IsNullOrEmpty(scan.Text))
            {
                found = new DetectedElement
                {
                    Kind = DetectedKind.Code, X = ox, Y = oy, Width = ow, Height = oh, Confidence = 0.9, Method = "barcode-decoded",
                    CodeData = scan.Text, CodeFormat = scan.Format
                };
            }
            else if (colours <= 6 && area <= 0.25 * n && LooksLikeCode(rgb, w, r))
            {
                found = new DetectedElement
                {
                    Kind = DetectedKind.Graphic, X = ox, Y = oy, Width = ow, Height = oh, Confidence = 0.4, Method = "image-crop",
                    NeedsReview = true, Note = "Looks like a barcode or QR code but could not be decoded. Kept as an image; re-create it manually."
                };
            }
            if (found is null) continue;
            elements.Add(found);
            for (var y = r.MinY; y <= r.MaxY; y++)
                for (var x = r.MinX; x <= r.MaxX; x++) claimed[y * w + x] = true;
        }
        progress?.Report(0.35);

        // ---- shapes ----
        var emitted = new bool[comps.Count + 1];
        var lineSkip = FindParallelLineClusters(comps, bgKey, w, h, claimed);
        var minShapeArea = Math.Max(100, (int)(0.0015 * n));
        var minLineLength = Math.Max(20, (int)(0.04 * longSide));
        var maxLineThickness = Math.Max(4, (int)(0.01 * longSide));
        var imageArea = (double)n;

        foreach (var c in comps)
        {
            ct.ThrowIfCancellationRequested();
            if (c.Key == bgKey) continue;
            if (claimed[((c.MinY + c.MaxY) / 2) * w + (c.MinX + c.MaxX) / 2] || lineSkip.Contains(c.Id)) continue;
            int bw = c.Width, bh = c.Height;
            var thickness = Math.Min(bw, bh);
            var length = Math.Max(bw, bh);
            var fill = c.Count / (double)(bw * bh);
            var color = ImageOps.Hex((int)(c.SumR / c.Count), (int)(c.SumG / c.Count), (int)(c.SumB / c.Count));

            if (thickness <= maxLineThickness && length >= minLineLength && length >= 6 * thickness && fill >= 0.65)
            {
                emitted[c.Id] = true;
                elements.Add(new DetectedElement
                {
                    Kind = DetectedKind.Line, X = c.MinX * scale, Y = c.MinY * scale, Width = bw * scale, Height = bh * scale,
                    Confidence = 0.8, Method = "colour-segmentation", StrokeHex = color, ColorHex = color, StrokeWidthPx = thickness * scale
                });
                continue;
            }
            if (c.Count < minShapeArea) continue;

            var edges = EdgeCoverage(c, labels, w);
            if (edges >= 0.9)
            {
                var areaShare = bw * bh / imageArea;
                if (fill >= 0.6)
                {
                    if (areaShare >= 0.9)
                    {
                        // The whole image is one big panel: that is the background, not an object.
                        backgroundHex = color;
                        emitted[c.Id] = true;
                        continue;
                    }
                    emitted[c.Id] = true;
                    elements.Add(new DetectedElement
                    {
                        Kind = DetectedKind.Rectangle, X = c.MinX * scale, Y = c.MinY * scale, Width = bw * scale, Height = bh * scale,
                        Confidence = fill >= 0.9 ? 0.85 : 0.7, Method = "colour-segmentation", FillHex = color, ColorHex = color,
                        Note = fill >= 0.9 ? null : "Contains other objects; check the outline."
                    });
                }
                else if (fill < 0.45 && bw >= 12 && bh >= 12)
                {
                    var stroke = Math.Max(1.0, c.Count / (2.0 * (bw + bh)));
                    emitted[c.Id] = true;
                    elements.Add(new DetectedElement
                    {
                        Kind = DetectedKind.Rectangle, X = c.MinX * scale, Y = c.MinY * scale, Width = bw * scale, Height = bh * scale,
                        Confidence = 0.7, Method = "colour-segmentation", StrokeHex = color, ColorHex = color, StrokeWidthPx = stroke * scale
                    });
                }
                continue;
            }

            if (bw >= 10 && bh >= 10 && fill is >= 0.68 and <= 0.88 && IsEllipse(c, labels, w))
            {
                emitted[c.Id] = true;
                elements.Add(new DetectedElement
                {
                    Kind = DetectedKind.Ellipse, X = c.MinX * scale, Y = c.MinY * scale, Width = bw * scale, Height = bh * scale,
                    Confidence = 0.75, Method = "colour-segmentation", FillHex = color, ColorHex = color
                });
            }
        }
        progress?.Report(0.5);

        // ---- everything else: ink mask -> regions ----
        var ink = new bool[n];
        for (var i = 0; i < n; i++)
        {
            var id = labels[i];
            ink[i] = keys[i] != bgKey && !emitted[id] && !claimed[i];
        }
        RemoveEdgeSlivers(ink, labels, emitted, w, h);
        ct.ThrowIfCancellationRequested();

        var rx = Math.Max(3, (int)(0.015 * longSide));
        var ry = Math.Max(1, (int)(0.004 * longSide));
        var grown = Dilate(ink, w, h, rx, ry);
        var regionLabels = new int[n];
        var regions = LabelMask(grown, regionLabels, w, h, ct);
        progress?.Report(0.7);

        var minInk = Math.Max(12, (int)(0.00005 * n));
        var ordered = CollectRegions(ink, regionLabels, w, h).Where(reg => reg.Ink >= minInk).OrderByDescending(reg => (long)reg.Width * reg.Height).ToList();
        foreach (var r in ordered)
        {
            ct.ThrowIfCancellationRequested();
            int bw = r.Width, bh = r.Height;
            var area = bw * bh;
            var density = r.Ink / (double)area;
            var ox = r.MinX * scale; var oy = r.MinY * scale; var ow = bw * scale; var oh = bh * scale;

            // Photograph: many colours, dense.
            var colours = DistinctColours(rgb, w, r);
            if (colours >= 20 && density >= 0.5 && area >= 0.008 * n)
            {
                elements.Add(new DetectedElement
                {
                    Kind = DetectedKind.Photo, X = ox, Y = oy, Width = ow, Height = oh, Confidence = 0.65, Method = "colour-segmentation", NeedsReview = false,
                    Note = "Photograph or complex artwork, kept as a separate image."
                });
                continue;
            }

            // Text-like: a wide, low, sparse block of ink.
            if (bh <= 0.15 * h && bw >= bh && density <= 0.6)
            {
                var (tr, tg, tb) = InkColour(rgb, ink, w, r, br, bg, bb);
                elements.Add(new DetectedElement
                {
                    Kind = DetectedKind.TextRegion, X = ox, Y = oy, Width = ow, Height = oh, Confidence = 0.5, Method = "colour-segmentation",
                    ColorHex = ImageOps.Hex(tr, tg, tb), NeedsReview = true,
                    Note = "Text-like region; the characters were not read."
                });
                continue;
            }

            // Logo or decoration.
            elements.Add(new DetectedElement
            {
                Kind = DetectedKind.Graphic, X = ox, Y = oy, Width = ow, Height = oh, Confidence = 0.5, Method = "colour-segmentation",
                Note = "Logo or decoration, kept as an image."
            });
        }

        if (elements.Count == 0) warnings.Add("No objects were detected. The image may be blank, very low contrast or too small.");
        progress?.Report(1.0);
        return new GeometryResult(backgroundHex, elements, warnings);
    }

    // ------------------------------------------------------------------ helpers

    private sealed class Region
    {
        public int MinX, MinY, MaxX, MaxY, Ink;
        public int Width => MaxX - MinX + 1;
        public int Height => MaxY - MinY + 1;
    }

    private static (int R, int G, int B) EstimateBackground(byte[] rgb, int w, int h)
    {
        var votes = new Dictionary<int, (int Count, long R, long G, long B)>();
        void Add(int x, int y)
        {
            var i = (y * w + x) * 3;
            var k = Key(rgb[i], rgb[i + 1], rgb[i + 2]);
            votes.TryGetValue(k, out var v);
            votes[k] = (v.Count + 1, v.R + rgb[i], v.G + rgb[i + 1], v.B + rgb[i + 2]);
        }
        var band = Math.Min(2, Math.Min(w, h) - 1);
        for (var d = 0; d < band; d++)
        {
            for (var x = 0; x < w; x++) { Add(x, d); Add(x, h - 1 - d); }
            for (var y = 0; y < h; y++) { Add(d, y); Add(w - 1 - d, y); }
        }
        var best = votes.OrderByDescending(kv => kv.Value.Count).First().Value;
        return ((int)(best.R / best.Count), (int)(best.G / best.Count), (int)(best.B / best.Count));
    }

    private static List<Comp> LabelByKey(int[] keys, int[] labels, int w, int h, byte[] rgb, CancellationToken ct)
    {
        var comps = new List<Comp>();
        var stack = new int[w * h];
        for (var start = 0; start < keys.Length; start++)
        {
            if (labels[start] != 0) continue;
            if ((start & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
            var c = new Comp { Id = comps.Count + 1, Key = keys[start], MinX = int.MaxValue, MinY = int.MaxValue, MaxX = -1, MaxY = -1 };
            var sp = 0;
            stack[sp++] = start;
            labels[start] = c.Id;
            while (sp > 0)
            {
                var p = stack[--sp];
                int x = p % w, y = p / w;
                c.Count++;
                c.SumR += rgb[p * 3]; c.SumG += rgb[p * 3 + 1]; c.SumB += rgb[p * 3 + 2];
                if (x < c.MinX) c.MinX = x; if (x > c.MaxX) c.MaxX = x;
                if (y < c.MinY) c.MinY = y; if (y > c.MaxY) c.MaxY = y;
                if (x > 0) Push(p - 1);
                if (x < w - 1) Push(p + 1);
                if (y > 0) Push(p - w);
                if (y < h - 1) Push(p + w);
            }
            comps.Add(c);

            void Push(int q)
            {
                if (labels[q] == 0 && keys[q] == c.Key) { labels[q] = c.Id; stack[sp++] = q; }
            }
        }
        // Ids are 1-based and equal to list index + 1.
        return comps;
    }

    private static List<int> LabelMask(bool[] mask, int[] labels, int w, int h, CancellationToken ct)
    {
        var ids = new List<int>();
        var stack = new int[w * h];
        var next = 0;
        for (var start = 0; start < mask.Length; start++)
        {
            if (!mask[start] || labels[start] != 0) continue;
            if ((start & 0xFFFF) == 0) ct.ThrowIfCancellationRequested();
            next++;
            ids.Add(next);
            var sp = 0;
            stack[sp++] = start;
            labels[start] = next;
            while (sp > 0)
            {
                var p = stack[--sp];
                int x = p % w, y = p / w;
                if (x > 0) Push(p - 1);
                if (x < w - 1) Push(p + 1);
                if (y > 0) Push(p - w);
                if (y < h - 1) Push(p + w);
            }

            void Push(int q)
            {
                if (mask[q] && labels[q] == 0) { labels[q] = next; stack[sp++] = q; }
            }
        }
        return ids;
    }

    /// <summary>Share of each bounding-box side (middle 80%) that belongs to the component; the lowest of the four sides.</summary>
    private static double EdgeCoverage(Comp c, int[] labels, int w)
    {
        double Side(int fixedCoord, int from, int to, bool horizontal)
        {
            var len = to - from + 1;
            var a = from + len / 10; var b = to - len / 10;
            if (b < a) { a = from; b = to; }
            var hit = 0; var total = 0;
            for (var t = a; t <= b; t++)
            {
                var p = horizontal ? fixedCoord * w + t : t * w + fixedCoord;
                total++;
                if (labels[p] == c.Id) hit++;
            }
            return total == 0 ? 0 : hit / (double)total;
        }
        return Math.Min(
            Math.Min(Side(c.MinY, c.MinX, c.MaxX, true), Side(c.MaxY, c.MinX, c.MaxX, true)),
            Math.Min(Side(c.MinX, c.MinY, c.MaxY, false), Side(c.MaxX, c.MinY, c.MaxY, false)));
    }

    private static bool IsEllipse(Comp c, int[] labels, int w)
    {
        int bw = c.Width, bh = c.Height;
        var cw = Math.Max(1, (int)(bw * 0.15)); var ch = Math.Max(1, (int)(bh * 0.15));
        double Corner(int x0, int y0)
        {
            var hit = 0;
            for (var y = y0; y < y0 + ch; y++)
                for (var x = x0; x < x0 + cw; x++)
                    if (labels[y * w + x] == c.Id) hit++;
            return hit / (double)(cw * ch);
        }
        var corners = Math.Max(Math.Max(Corner(c.MinX, c.MinY), Corner(c.MaxX - cw + 1, c.MinY)),
                               Math.Max(Corner(c.MinX, c.MaxY - ch + 1), Corner(c.MaxX - cw + 1, c.MaxY - ch + 1)));
        if (corners > 0.12) return false;
        int mx = (c.MinX + c.MaxX) / 2, my = (c.MinY + c.MaxY) / 2;
        bool Has(int x, int y) => labels[y * w + x] == c.Id;
        var top = Has(mx, c.MinY) || Has(mx, c.MinY + 1);
        var bottom = Has(mx, c.MaxY) || Has(mx, c.MaxY - 1);
        var left = Has(c.MinX, my) || Has(c.MinX + 1, my);
        var right = Has(c.MaxX, my) || Has(c.MaxX - 1, my);
        return top && bottom && left && right;
    }

    /// <summary>Anti-aliasing leaves one-pixel rims around detected shapes; drop ink pixels next to a shape that have few ink neighbours.</summary>
    private static void RemoveEdgeSlivers(bool[] ink, int[] labels, bool[] emitted, int w, int h)
    {
        var near = new bool[ink.Length];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                if (!emitted[labels[y * w + x]]) continue;
                for (var dy = -2; dy <= 2; dy++)
                    for (var dx = -2; dx <= 2; dx++)
                    {
                        int nx = x + dx, ny = y + dy;
                        if (nx >= 0 && ny >= 0 && nx < w && ny < h) near[ny * w + nx] = true;
                    }
            }
        var remove = new List<int>();
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                if (!ink[i] || !near[i]) continue;
                var count = 0;
                for (var dy = -1; dy <= 1; dy++)
                    for (var dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dy == 0) continue;
                        int nx = x + dx, ny = y + dy;
                        if (nx >= 0 && ny >= 0 && nx < w && ny < h && ink[ny * w + nx]) count++;
                    }
                if (count < 4) remove.Add(i);
            }
        foreach (var i in remove) ink[i] = false;
    }

    private static bool[] Dilate(bool[] mask, int w, int h, int rx, int ry)
    {
        var tmp = new bool[mask.Length];
        var prefix = new int[Math.Max(w, h) + 1];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++) prefix[x + 1] = prefix[x] + (mask[y * w + x] ? 1 : 0);
            for (var x = 0; x < w; x++)
                tmp[y * w + x] = prefix[Math.Min(w, x + rx + 1)] - prefix[Math.Max(0, x - rx)] > 0;
        }
        var result = new bool[mask.Length];
        for (var x = 0; x < w; x++)
        {
            for (var y = 0; y < h; y++) prefix[y + 1] = prefix[y] + (tmp[y * w + x] ? 1 : 0);
            for (var y = 0; y < h; y++)
                result[y * w + x] = prefix[Math.Min(h, y + ry + 1)] - prefix[Math.Max(0, y - ry)] > 0;
        }
        return result;
    }

    private static int DistinctColours(byte[] rgb, int w, Region r)
    {
        var hist = new int[4096];
        var total = 0;
        for (var y = r.MinY; y <= r.MaxY; y++)
            for (var x = r.MinX; x <= r.MaxX; x++)
            {
                var i = (y * w + x) * 3;
                hist[((rgb[i] >> 4) << 8) | ((rgb[i + 1] >> 4) << 4) | (rgb[i + 2] >> 4)]++;
                total++;
            }
        var threshold = Math.Max(2, (int)(total * 0.004));
        return hist.Count(c => c >= threshold);
    }

    private static (int, int, int) InkColour(byte[] rgb, bool[] ink, int w, Region r, int br, int bg, int bb)
    {
        // Mean of the 20% of ink pixels that differ most from the background.
        var list = new List<(int Dist, int R, int G, int B)>();
        for (var y = r.MinY; y <= r.MaxY; y++)
            for (var x = r.MinX; x <= r.MaxX; x++)
            {
                var i = y * w + x;
                if (!ink[i]) continue;
                int pr = rgb[i * 3], pg = rgb[i * 3 + 1], pb = rgb[i * 3 + 2];
                list.Add((Math.Abs(pr - br) + Math.Abs(pg - bg) + Math.Abs(pb - bb), pr, pg, pb));
            }
        if (list.Count == 0) return (0, 0, 0);
        var take = Math.Max(1, list.Count / 5);
        var top = list.OrderByDescending(t => t.Dist).Take(take).ToList();
        return ((int)top.Average(t => t.R), (int)top.Average(t => t.G), (int)top.Average(t => t.B));
    }

    private static int Luma(byte[] rgb, int w, int x, int y)
    {
        var i = (y * w + x) * 3;
        return (rgb[i] * 299 + rgb[i + 1] * 587 + rgb[i + 2] * 114) / 1000;
    }

    private static int Transitions(Func<int, int> sample, int from, int to)
    {
        var count = 0;
        var prev = sample(from) < 128;
        for (var t = from + 1; t <= to; t++)
        {
            var cur = sample(t) < 128;
            if (cur != prev) count++;
            prev = cur;
        }
        return count;
    }

    private static List<Region> CollectRegions(bool[] ink, int[] regionLabels, int w, int h)
    {
        var infos = new Dictionary<int, Region>();
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                if (!ink[i]) continue;
                var id = regionLabels[i];
                if (id == 0) continue;
                if (!infos.TryGetValue(id, out var r)) infos[id] = r = new Region { MinX = x, MinY = y, MaxX = x, MaxY = y };
                r.Ink++;
                if (x < r.MinX) r.MinX = x;
                if (x > r.MaxX) r.MaxX = x;
                if (y < r.MinY) r.MinY = y;
                if (y > r.MaxY) r.MaxY = y;
            }
        return infos.Values.ToList();
    }

    /// <summary>Thin parallel lines packed closely together are bars of a barcode, not separate lines: leave them alone.</summary>
    private HashSet<int> FindParallelLineClusters(List<Comp> comps, int bgKey, int w, int h, bool[] claimed)
    {
        var longSide = Math.Max(w, h);
        var maxThick = Math.Max(4, (int)(0.01 * longSide));
        var minLen = Math.Max(20, (int)(0.04 * longSide));
        var cands = comps.Where(c => c.Key != bgKey && Math.Min(c.Width, c.Height) <= maxThick && Math.Max(c.Width, c.Height) >= minLen
                                     && Math.Max(c.Width, c.Height) >= 6 * Math.Min(c.Width, c.Height)).ToList();
        var skip = new HashSet<int>();
        if (cands.Count < 4 || cands.Count > 3000) return skip;
        foreach (var c in cands)
        {
            var vertical = c.Height > c.Width;
            var neighbours = 0;
            foreach (var o in cands)
            {
                if (ReferenceEquals(o, c) || (o.Height > o.Width) != vertical) continue;
                var gap = vertical ? Math.Max(o.MinX - c.MaxX, c.MinX - o.MaxX) : Math.Max(o.MinY - c.MaxY, c.MinY - o.MaxY);
                var overlap = vertical ? Math.Min(o.MaxY, c.MaxY) - Math.Max(o.MinY, c.MinY) + 1 : Math.Min(o.MaxX, c.MaxX) - Math.Max(o.MinX, c.MinX) + 1;
                var len = vertical ? c.Height : c.Width;
                if (gap <= Math.Max(8, 4 * Math.Min(c.Width, c.Height)) && overlap >= 0.8 * len) neighbours++;
            }
            if (neighbours >= 3) skip.Add(c.Id);
        }
        return skip;
    }

    /// <summary>Cheap test for bi-level, striped or checkered content, used only to flag undecodable codes for manual review.</summary>
    private static bool LooksLikeCode(byte[] rgb, int w, Region r)
    {
        int bw = r.Width, bh = r.Height;
        if (bw < 16 || bh < 16) return false;
        var rowA = Transitions(x => Luma(rgb, w, x, r.MinY + bh / 2), r.MinX, r.MaxX);
        var rowB = Transitions(x => Luma(rgb, w, x, r.MinY + bh / 4), r.MinX, r.MaxX);
        var rowC = Transitions(x => Luma(rgb, w, x, r.MinY + 3 * bh / 4), r.MinX, r.MaxX);
        var col = Transitions(y => Luma(rgb, w, r.MinX + bw / 2, y), r.MinY, r.MaxY);
        var linear = rowA >= 12 && Math.Abs(rowA - rowB) <= 2 && Math.Abs(rowA - rowC) <= 2 && col <= 4;
        var matrix = rowA >= 10 && col >= 10 && bw / (double)bh is >= 0.8 and <= 1.25;
        return linear || matrix;
    }
}
