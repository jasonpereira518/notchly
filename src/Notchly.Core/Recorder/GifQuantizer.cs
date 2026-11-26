// SPDX-License-Identifier: GPL-3.0-or-later
// Port by behaviour of the colour handling of upstream Sources/Vorssaint/Services/Recorder/RecorderFastGIFWriter.swift (the sampled
// palette, the 64x64x64 lookup built by its make_lookup kernel with error weights 2, 4, 1 on R, G, B, and the map_pixels kernel's
// "too far from its palette entry" rule) and of the palette ImageIO's encoder produced for it. Upstream asks ImageIO and Metal for the
// palette and the mapping; Windows has neither, so this is a median-cut quantiser and the same lookup on the CPU.
using System.Runtime.InteropServices;

namespace Notchly.Core.Recorder;

/// <summary>
/// Collects the colours of sampled frames and reduces them to a palette. A picture of up to 255 distinct colours gets exactly those
/// colours; a richer one gets a median-cut palette of 255 weighted means. Colours are 0xRRGGBB. The weights match the lookup's error
/// measure, so the palette is cut where the mapping will care most (green, then red, then blue).
/// </summary>
public sealed class GifQuantizer
{
    /// <summary>The most colours a palette holds; the 256th table entry is reserved for "unchanged" (transparent).</summary>
    public const int MaximumColors = 255;

    /// <summary>How many pixels one frame contributes at most when it is sampled on a grid.</summary>
    public const int DefaultSampleBudget = 1 << 16;

    internal const int WeightR = 2, WeightG = 4, WeightB = 1;

    private readonly Dictionary<int, int> _histogram = new();

    /// <summary>How many different colours have been seen.</summary>
    public int DistinctColors => _histogram.Count;

    /// <summary>How many samples have been added.</summary>
    public long SampleCount { get; private set; }

    public void Clear()
    {
        _histogram.Clear();
        SampleCount = 0;
    }

    /// <summary>Counts one colour (0xRRGGBB) <paramref name="count"/> times.</summary>
    public void Add(int rgb, int count = 1)
    {
        if (count <= 0) return;
        ref var slot = ref CollectionsMarshal.GetValueRefOrAddDefault(_histogram, rgb & 0xFFFFFF, out _);
        slot += count;
        SampleCount += count;
    }

    /// <summary>
    /// Samples a BGRA frame on a regular grid of at most <paramref name="sampleBudget"/> pixels: every pixel of a small frame, every
    /// few pixels in both directions of a large one, so a column of the picture cannot alias away. Alpha is ignored.
    /// </summary>
    public void AddFrame(ReadOnlySpan<byte> bgra, int width, int height, int stride, int sampleBudget = DefaultSampleBudget)
    {
        if (width <= 0 || height <= 0) return;
        var step = Math.Max(1, (int)Math.Ceiling(Math.Sqrt((double)width * height / Math.Max(1, sampleBudget))));
        var first = step / 2;
        for (var y = first; y < height; y += step)
        {
            var row = bgra.Slice(y * stride, width * 4);
            for (var x = first; x < width; x += step)
            {
                var p = x * 4;
                Add(row[p + 2] << 16 | row[p + 1] << 8 | row[p]);
            }
        }
    }

    /// <summary>The palette for what was collected: at most <paramref name="maxColors"/> colours (never more than 255), most used first.</summary>
    public int[] BuildPalette(int maxColors = MaximumColors)
    {
        maxColors = Math.Min(Math.Max(1, maxColors), MaximumColors);
        if (_histogram.Count == 0) return Array.Empty<int>();
        var entries = new Entry[_histogram.Count];
        var i = 0;
        foreach (var pair in _histogram) entries[i++] = new Entry(pair.Key, pair.Value);
        Array.Sort(entries, static (a, b) => a.Rgb.CompareTo(b.Rgb));

        if (entries.Length <= maxColors)
        {
            Array.Sort(entries, static (a, b) => b.Count != a.Count ? b.Count.CompareTo(a.Count) : a.Rgb.CompareTo(b.Rgb));
            return entries.Select(static e => e.Rgb).ToArray();
        }
        return MedianCut(entries, maxColors);
    }

    // MARK: - Median cut

    private readonly record struct Entry(int Rgb, int Count);

    private sealed class Box
    {
        public int Start, Length;
        public long Population;
        public double Error;
        public double MeanR, MeanG, MeanB;
        public double VarR, VarG, VarB;
    }

    private static void Measure(Box box, Entry[] entries)
    {
        double sumR = 0, sumG = 0, sumB = 0;
        long population = 0;
        for (var i = box.Start; i < box.Start + box.Length; i++)
        {
            var e = entries[i];
            population += e.Count;
            sumR += (double)e.Count * (e.Rgb >> 16 & 255);
            sumG += (double)e.Count * (e.Rgb >> 8 & 255);
            sumB += (double)e.Count * (e.Rgb & 255);
        }
        box.Population = population;
        box.MeanR = sumR / population;
        box.MeanG = sumG / population;
        box.MeanB = sumB / population;
        double vr = 0, vg = 0, vb = 0;
        for (var i = box.Start; i < box.Start + box.Length; i++)
        {
            var e = entries[i];
            var dr = (e.Rgb >> 16 & 255) - box.MeanR;
            var dg = (e.Rgb >> 8 & 255) - box.MeanG;
            var db = (e.Rgb & 255) - box.MeanB;
            vr += e.Count * dr * dr;
            vg += e.Count * dg * dg;
            vb += e.Count * db * db;
        }
        box.VarR = vr * WeightR;
        box.VarG = vg * WeightG;
        box.VarB = vb * WeightB;
        box.Error = box.VarR + box.VarG + box.VarB;
    }

    private static int[] MedianCut(Entry[] entries, int maxColors)
    {
        var boxes = new List<Box>(maxColors);
        var root = new Box { Start = 0, Length = entries.Length };
        Measure(root, entries);
        boxes.Add(root);
        while (boxes.Count < maxColors)
        {
            Box? target = null;
            foreach (var box in boxes)
            {
                if (box.Length > 1 && (target is null || box.Error > target.Error)) target = box;
            }
            if (target is null || target.Error <= 0) break;

            // Cut across the channel with the most weighted spread, at the median of the population.
            var channel = target.VarG >= target.VarR && target.VarG >= target.VarB ? 1 : target.VarR >= target.VarB ? 0 : 2;
            var shift = channel == 0 ? 16 : channel == 1 ? 8 : 0;
            var span = new Span<Entry>(entries, target.Start, target.Length);
            span.Sort((a, b) =>
            {
                var c = (a.Rgb >> shift & 255).CompareTo(b.Rgb >> shift & 255);
                return c != 0 ? c : a.Rgb.CompareTo(b.Rgb);
            });
            long half = (target.Population + 1) / 2, seen = 0;
            var cut = 1;
            for (var i = 0; i < target.Length - 1; i++)
            {
                seen += span[i].Count;
                cut = i + 1;
                if (seen >= half) break;
            }
            var second = new Box { Start = target.Start + cut, Length = target.Length - cut };
            target.Length = cut;
            Measure(target, entries);
            Measure(second, entries);
            boxes.Add(second);
        }
        var palette = new int[boxes.Count];
        for (var i = 0; i < boxes.Count; i++)
        {
            var b = boxes[i];
            palette[i] = (int)Math.Round(b.MeanR) << 16 | (int)Math.Round(b.MeanG) << 8 | (int)Math.Round(b.MeanB);
        }
        // Most used first, so a reused or trimmed palette keeps its commonest colours.
        var order = Enumerable.Range(0, boxes.Count).OrderByDescending(i => boxes[i].Population).ThenBy(i => palette[i]).ToArray();
        return order.Select(i => palette[i]).Distinct().ToArray();
    }
}
