// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream Sources/Vorssaint/Services/Recorder/RecorderCursorSprite.swift as pure geometry: the arrow's outline and its style
// are upstream's numbers; the I-beam, hand and cross are new for Windows (upstream only ever draws an arrow). The WPF layer rasterizes
// the commands, this file only says where the points are.
using Notchly.Core.Notch;

namespace Notchly.Core.Recorder;

/// <summary>One drawing command of a cursor outline. Points are in the unit box (0...1 on both axes, top-left origin, y down).</summary>
public abstract record CursorPathCommand
{
    private CursorPathCommand() { }

    public sealed record Move(PointD Point) : CursorPathCommand;
    public sealed record Line(PointD Point) : CursorPathCommand;
    /// <summary>A cubic Bezier from the current point.</summary>
    public sealed record Curve(PointD Control1, PointD Control2, PointD Point) : CursorPathCommand;
    /// <summary>Closes the current subpath back to its Move.</summary>
    public sealed record Close : CursorPathCommand;
}

/// <summary>
/// A pointer image as vector paths in the unit box, plus the point that lands on the real pointer position. Every shape is drawn the
/// same way: stroke in <see cref="CursorSprite.OutlineColorGray"/>, then fill in <see cref="CursorSprite.FillColorGray"/>, over a soft shadow.
/// </summary>
public sealed record CursorShapeGeometry(PointerShape Shape, IReadOnlyList<CursorPathCommand> Commands, PointD HotSpot)
{
    /// <summary>Width over height of the box the unit square stands for (every shape shares upstream's 28 by 40 box).</summary>
    public double AspectRatio => CursorSprite.DesignWidth / CursorSprite.DesignHeight;
}

public static class CursorSprite
{
    /// <summary>Upstream's last-resort pointer box: 28 by 40 with the arrow's point at (4.5, 4.0).</summary>
    public const double DesignWidth = 28;
    public const double DesignHeight = 40;
    public static readonly SizeD FallbackSize = new(DesignWidth, DesignHeight);
    public static readonly PointD FallbackHotSpot = new(4.5, 4.0);

    /// <summary>Black fill with a white outline and a soft shadow, which is what the macOS arrow looks like; all in design units.</summary>
    public const double FillColorGray = 0;
    public const double OutlineColorGray = 1;
    public const double OutlineWidth = 2.4;
    public const double ShadowOffsetY = 0.8;
    public const double ShadowBlur = 2.2;
    public const double ShadowAlpha = 0.35;

    /// <summary>Smallest bitmap width upstream draws the arrow at.</summary>
    public const double MinPixelWidth = 8;

    /// <summary>Upstream's arrow outline in its own 28x40 box, measured down and right from the top-left.</summary>
    private static readonly PointD[] ArrowOutline =
    [
        new(4.5, 4.0), new(4.5, 31.5), new(10.5, 25.5), new(14.5, 35.5), new(18.5, 33.8), new(14.6, 24.0), new(22.5, 23.5),
    ];

    private static readonly CursorShapeGeometry ArrowShape = Build(PointerShape.Arrow, FallbackHotSpot, Polygon(ArrowOutline));

    /// <summary>A text beam: a thin stem with a serif at each end, centred.</summary>
    private static readonly CursorShapeGeometry IBeamShape = Build(PointerShape.IBeam, new PointD(14, 20), Polygon(
    [
        new(9, 6), new(19, 6), new(19, 8.5), new(15, 8.5), new(15, 31.5), new(19, 31.5),
        new(19, 34), new(9, 34), new(9, 31.5), new(13, 31.5), new(13, 8.5), new(9, 8.5),
    ]));

    /// <summary>A plus: two arms 2.4 wide crossing at the hot spot.</summary>
    private static readonly CursorShapeGeometry CrossShape = Build(PointerShape.Cross, new PointD(14, 20), Polygon(
    [
        new(12.8, 9), new(15.2, 9), new(15.2, 18.8), new(25, 18.8), new(25, 21.2), new(15.2, 21.2),
        new(15.2, 31), new(12.8, 31), new(12.8, 21.2), new(3, 21.2), new(3, 18.8), new(12.8, 18.8),
    ]));

    /// <summary>A pointing hand: one raised finger with a rounded tip over a rounded palm and a thumb notch. The hot spot is the fingertip.</summary>
    private static readonly CursorShapeGeometry HandShape = Build(PointerShape.Hand, new PointD(10.5, 5.0), HandCommands());

    /// <summary>The geometry for a pointer image. An unknown value draws the arrow.</summary>
    public static CursorShapeGeometry For(PointerShape shape) => shape switch
    {
        PointerShape.IBeam => IBeamShape,
        PointerShape.Hand => HandShape,
        PointerShape.Cross => CrossShape,
        _ => ArrowShape,
    };

    /// <summary>The geometry for a track's shape index (a <see cref="PointerSample.ShapeIndex"/>); an index with no shape draws the arrow.</summary>
    public static CursorShapeGeometry For(int shapeIndex) =>
        Enum.IsDefined(typeof(PointerShape), shapeIndex) ? For((PointerShape)shapeIndex) : ArrowShape;

    /// <summary>The arrow's bitmap size for a requested width: the width is at least 8 and rounded, the height keeps the 28:40 box.</summary>
    public static SizeD PixelSize(double pixelWidth)
    {
        var width = Math.Max(MinPixelWidth, Math.Round(double.IsFinite(pixelWidth) ? pixelWidth : MinPixelWidth, MidpointRounding.AwayFromZero));
        var height = Math.Round(width * DesignHeight / DesignWidth, MidpointRounding.AwayFromZero);
        return new SizeD(width, height);
    }

    /// <summary>Where the hot spot lands inside a bitmap of <see cref="PixelSize"/>, measured from the top-left.</summary>
    public static PointD HotSpotPixels(CursorShapeGeometry geometry, double pixelWidth)
    {
        var size = PixelSize(pixelWidth);
        return new PointD(geometry.HotSpot.X * size.Width, geometry.HotSpot.Y * size.Width * DesignHeight / DesignWidth);
    }

    /// <summary>The ring bitmap's side in pixels: the circle plus its stroke, never below 4.</summary>
    public static double RingSide(double radius, double lineWidth) =>
        Math.Max(4, Math.Round((radius + lineWidth) * 2, MidpointRounding.AwayFromZero));

    /// <summary>The ellipse the ring's stroke runs along inside its square bitmap (upstream's strokeEllipse rect, top-left origin).</summary>
    public static RectD RingBox(double radius, double lineWidth)
    {
        var side = RingSide(radius, lineWidth);
        var inset = lineWidth / 2 + (side / 2 - radius);
        return new RectD(inset, inset, radius * 2 - lineWidth, radius * 2 - lineWidth);
    }

    // MARK: - Building

    private static PointD Unit(double x, double y) => new(x / DesignWidth, y / DesignHeight);

    private static List<CursorPathCommand> Polygon(IReadOnlyList<PointD> points)
    {
        var commands = new List<CursorPathCommand>(points.Count + 1);
        for (var i = 0; i < points.Count; i++)
        {
            var point = Unit(points[i].X, points[i].Y);
            commands.Add(i == 0 ? new CursorPathCommand.Move(point) : new CursorPathCommand.Line(point));
        }
        commands.Add(new CursorPathCommand.Close());
        return commands;
    }

    private static List<CursorPathCommand> HandCommands()
    {
        CursorPathCommand move(double x, double y) => new CursorPathCommand.Move(Unit(x, y));
        CursorPathCommand line(double x, double y) => new CursorPathCommand.Line(Unit(x, y));
        CursorPathCommand curve(double x1, double y1, double x2, double y2, double x, double y) =>
            new CursorPathCommand.Curve(Unit(x1, y1), Unit(x2, y2), Unit(x, y));
        return
        [
            move(8, 8),
            curve(8, 3.2, 13, 3.2, 13, 8),
            line(13, 16.5),
            line(22, 18),
            line(22, 29),
            curve(22, 32, 20, 34, 17, 34),
            line(11, 34),
            curve(8.5, 34, 7, 32.5, 6, 30),
            line(4, 23),
            curve(3.5, 21.5, 5.5, 20.5, 6.5, 22),
            line(8, 24.5),
            new CursorPathCommand.Close(),
        ];
    }

    private static CursorShapeGeometry Build(PointerShape shape, PointD hotSpotDesign, List<CursorPathCommand> commands) =>
        new(shape, commands, Unit(hotSpotDesign.X, hotSpotDesign.Y));
}
