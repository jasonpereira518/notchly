// SPDX-License-Identifier: GPL-3.0-or-later
// Port by behaviour of the make_lookup and map_pixels Metal kernels in upstream Sources/Vorssaint/Services/Recorder/RecorderFastGIFWriter.swift:
// a 64x64x64 table (6 bits per channel) that names the nearest palette entry of every colour cell, with squared error weighted 2, 4, 1
// on R, G, B and the first entry winning a tie, and the rule that decides when a pixel's colour has to join the palette.
namespace Notchly.Core.Recorder;

/// <summary>
/// Maps colours to palette indices through a 262,144-cell table. The table holds the nearest entry for the centre of each cell, so a
/// pixel is one table read. Adding an entry only revisits the cells it is closer to, which keeps the extra colours found while a batch
/// is mapped cheap.
/// </summary>
internal sealed class GifColorLookup
{
    public const int CellCount = 64 * 64 * 64;

    private static readonly byte[] CellOfChannel = BuildCellOfChannel();
    private static readonly int[] ChannelOfCell = BuildChannelOfCell();

    private readonly byte[] _index = new byte[CellCount];
    private readonly int[] _error = new int[CellCount];
    private readonly List<int> _palette = new();

    public GifColorLookup(IReadOnlyList<int> palette)
    {
        Array.Fill(_error, int.MaxValue);
        _palette.AddRange(palette);
        if (_palette.Count == 0) return;
        var entries = _palette.ToArray();
        // Each r plane is independent, so the planes fill in parallel; the result does not depend on the order.
        Parallel.For(0, 64, r =>
        {
            for (var j = 0; j < entries.Length; j++) FillPlane(r, j, entries[j]);
        });
    }

    public int Count => _palette.Count;

    public int this[int index] => _palette[index];

    public bool Contains(int rgb) => _palette.Contains(rgb);

    public IReadOnlyList<int> Palette => _palette;

    /// <summary>The 6 bit cell of a colour: red in the top bits, blue in the bottom.</summary>
    public static int Cell(int r, int g, int b) => CellOfChannel[r] << 12 | CellOfChannel[g] << 6 | CellOfChannel[b];

    /// <summary>The palette index nearest to the colour. The table must hold at least one entry.</summary>
    public byte IndexOf(int r, int g, int b) => _index[Cell(r, g, b)];

    public byte IndexOfCell(int cell) => _index[cell];

    /// <summary>Adds a colour as the next palette entry and moves every cell that it is strictly closer to.</summary>
    public void Add(int rgb)
    {
        if (_palette.Count >= GifQuantizer.MaximumColors) throw new InvalidOperationException("A GIF palette holds at most 255 colours.");
        var j = _palette.Count;
        _palette.Add(rgb);
        for (var r = 0; r < 64; r++) FillPlane(r, j, rgb);
    }

    private void FillPlane(int r, int j, int rgb)
    {
        int pr = rgb >> 16 & 255, pg = rgb >> 8 & 255, pb = rgb & 255;
        var dr = ChannelOfCell[r] - pr;
        var errorR = GifQuantizer.WeightR * dr * dr;
        var planeBase = r << 12;
        for (var g = 0; g < 64; g++)
        {
            var dg = ChannelOfCell[g] - pg;
            var errorRG = errorR + GifQuantizer.WeightG * dg * dg;
            var rowBase = planeBase | g << 6;
            for (var b = 0; b < 64; b++)
            {
                var db = ChannelOfCell[b] - pb;
                var error = errorRG + GifQuantizer.WeightB * db * db;
                var cell = rowBase | b;
                if (error < _error[cell])
                {
                    _error[cell] = error;
                    _index[cell] = (byte)j;
                }
            }
        }
    }

    private static byte[] BuildCellOfChannel()
    {
        var table = new byte[256];
        // round(v / 255 * 63), the same rounding the upstream kernel applies to the pixel's channel.
        for (var v = 0; v < 256; v++) table[v] = (byte)((v * 63 + 127) / 255);
        return table;
    }

    private static int[] BuildChannelOfCell()
    {
        var table = new int[64];
        for (var c = 0; c < 64; c++) table[c] = (c * 255 + 31) / 63;
        return table;
    }

    /// <summary>
    /// Whether a pixel's own colour is more than <paramref name="tolerance"/> levels away from its palette colour in any channel,
    /// which is when upstream adds the pixel's colour to the palette.
    /// </summary>
    public static bool IsFarFrom(int r, int g, int b, int chosen, int tolerance)
    {
        int cr = chosen >> 16 & 255, cg = chosen >> 8 & 255, cb = chosen & 255;
        return Math.Abs(r - cr) > tolerance || Math.Abs(g - cg) > tolerance || Math.Abs(b - cb) > tolerance;
    }
}
