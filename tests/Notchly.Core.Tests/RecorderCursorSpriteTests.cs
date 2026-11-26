// SPDX-License-Identifier: GPL-3.0-or-later
// Tests for the cursor geometry ported from upstream RecorderCursorSprite.swift (the arrow) and invented for Windows (I-beam, hand, cross).
using Notchly.Core.Notch;
using Notchly.Core.Recorder;

namespace Notchly.Core.Tests;

public class RecorderCursorSpriteTests
{
    public static TheoryData<PointerShape> Shapes => new() { PointerShape.Arrow, PointerShape.IBeam, PointerShape.Hand, PointerShape.Cross };

    private static IEnumerable<PointD> Points(CursorShapeGeometry geometry) =>
        geometry.Commands.SelectMany<CursorPathCommand, PointD>(c => c switch
        {
            CursorPathCommand.Move m => [m.Point],
            CursorPathCommand.Line l => [l.Point],
            CursorPathCommand.Curve k => [k.Control1, k.Control2, k.Point],
            _ => [],
        });

    /// <summary>The on-curve vertices only, enough for an outline test of the straight-edged shapes.</summary>
    private static List<PointD> Vertices(CursorShapeGeometry geometry) =>
        geometry.Commands.Select(c => c switch
        {
            CursorPathCommand.Move m => (PointD?)m.Point,
            CursorPathCommand.Line l => l.Point,
            CursorPathCommand.Curve k => k.Point,
            _ => null,
        }).Where(p => p is not null).Select(p => p!.Value).ToList();

    private static double Area(IReadOnlyList<PointD> polygon)
    {
        double sum = 0;
        for (var i = 0; i < polygon.Count; i++)
        {
            var a = polygon[i];
            var b = polygon[(i + 1) % polygon.Count];
            sum += a.X * b.Y - b.X * a.Y;
        }
        return Math.Abs(sum) / 2;
    }

    private static bool Inside(IReadOnlyList<PointD> polygon, PointD p)
    {
        var inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var a = polygon[i];
            var b = polygon[j];
            if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < (b.X - a.X) * (p.Y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }

    // MARK: every shape

    [Theory, MemberData(nameof(Shapes))]
    public void EachShapeIsTheOneAskedFor(PointerShape shape) =>
        Assert.Equal(shape, CursorSprite.For(shape).Shape);

    [Theory, MemberData(nameof(Shapes))]
    public void EveryPathStartsWithAMove(PointerShape shape) =>
        Assert.IsType<CursorPathCommand.Move>(CursorSprite.For(shape).Commands[0]);

    [Theory, MemberData(nameof(Shapes))]
    public void EveryPathIsClosed(PointerShape shape) =>
        Assert.IsType<CursorPathCommand.Close>(CursorSprite.For(shape).Commands[^1]);

    [Theory, MemberData(nameof(Shapes))]
    public void EverySubpathIsClosedBeforeTheNextOneBegins(PointerShape shape)
    {
        var open = false;
        foreach (var command in CursorSprite.For(shape).Commands)
        {
            switch (command)
            {
                case CursorPathCommand.Move:
                    Assert.False(open);
                    open = true;
                    break;
                case CursorPathCommand.Close:
                    Assert.True(open);
                    open = false;
                    break;
                default:
                    Assert.True(open);
                    break;
            }
        }
        Assert.False(open);
    }

    [Theory, MemberData(nameof(Shapes))]
    public void EveryPointIsInsideTheUnitBox(PointerShape shape) =>
        Assert.All(Points(CursorSprite.For(shape)), p =>
        {
            Assert.InRange(p.X, 0, 1);
            Assert.InRange(p.Y, 0, 1);
        });

    [Theory, MemberData(nameof(Shapes))]
    public void TheHotSpotIsInsideTheUnitBox(PointerShape shape)
    {
        var hot = CursorSprite.For(shape).HotSpot;
        Assert.InRange(hot.X, 0, 1);
        Assert.InRange(hot.Y, 0, 1);
    }

    [Theory, MemberData(nameof(Shapes))]
    public void TheHotSpotIsInsideTheShapesOwnBounds(PointerShape shape)
    {
        var geometry = CursorSprite.For(shape);
        var points = Points(geometry).ToList();
        var hot = geometry.HotSpot;
        Assert.InRange(hot.X, points.Min(p => p.X) - 1e-12, points.Max(p => p.X) + 1e-12);
        Assert.InRange(hot.Y, points.Min(p => p.Y) - 1e-12, points.Max(p => p.Y) + 1e-12);
    }

    [Theory, MemberData(nameof(Shapes))]
    public void EveryShapeLeavesRoomForTheOutlineStrokeInsideItsBox(PointerShape shape)
    {
        // The stroke is centred on the path, so half of it sits outside: the path must stay that far from the bitmap edge.
        var margin = CursorSprite.OutlineWidth / 2 / CursorSprite.DesignWidth;
        var points = Points(CursorSprite.For(shape)).ToList();
        Assert.True(points.Min(p => p.X) >= margin - 1e-12 && points.Max(p => p.X) <= 1 - margin + 1e-12);
        Assert.True(points.Min(p => p.Y) >= margin / CursorSprite.DesignHeight * CursorSprite.DesignWidth - 1e-12);
        Assert.True(points.Max(p => p.Y) <= 1 - margin * CursorSprite.DesignWidth / CursorSprite.DesignHeight + 1e-12);
    }

    [Theory, MemberData(nameof(Shapes))]
    public void EveryShapeHasARealOutline(PointerShape shape) =>
        Assert.True(Vertices(CursorSprite.For(shape)).Count >= 7);

    [Theory, MemberData(nameof(Shapes))]
    public void EveryShapeFillsAMeaningfulAreaOfItsBox(PointerShape shape)
    {
        var area = Area(Vertices(CursorSprite.For(shape)));
        Assert.InRange(area, 0.04, 0.6);
    }

    [Theory, MemberData(nameof(Shapes))]
    public void TheGeometryIsTheSameObjectEveryTime(PointerShape shape) =>
        Assert.Same(CursorSprite.For(shape), CursorSprite.For(shape));

    [Theory, MemberData(nameof(Shapes))]
    public void EveryShapeSharesTheDesignBoxShape(PointerShape shape) =>
        Assert.Equal(28.0 / 40.0, CursorSprite.For(shape).AspectRatio);

    [Fact]
    public void TheShapesAreAllDifferent()
    {
        var all = Enum.GetValues<PointerShape>().Select(s => CursorSprite.For(s).Commands.Count).ToList();
        var hots = Enum.GetValues<PointerShape>().Select(s => CursorSprite.For(s).HotSpot).Distinct().ToList();
        Assert.True(all.Count == 4 && hots.Count >= 3);
        Assert.NotEqual(CursorSprite.For(PointerShape.IBeam).Commands, CursorSprite.For(PointerShape.Cross).Commands);
        Assert.NotEqual(CursorSprite.For(PointerShape.Arrow).Commands, CursorSprite.For(PointerShape.Hand).Commands);
    }

    // MARK: lookup by track index

    [Theory]
    [InlineData(0, PointerShape.Arrow)]
    [InlineData(1, PointerShape.IBeam)]
    [InlineData(2, PointerShape.Hand)]
    [InlineData(3, PointerShape.Cross)]
    public void AShapeIndexFromATrackFindsItsShape(int index, PointerShape expected) =>
        Assert.Equal(expected, CursorSprite.For(index).Shape);

    [Theory]
    [InlineData(-1)]
    [InlineData(4)]
    [InlineData(99)]
    [InlineData(int.MinValue)]
    public void AnIndexWithNoShapeDrawsTheArrow(int index) =>
        Assert.Equal(PointerShape.Arrow, CursorSprite.For(index).Shape);

    [Fact]
    public void AnUndefinedEnumValueDrawsTheArrow() =>
        Assert.Equal(PointerShape.Arrow, CursorSprite.For((PointerShape)42).Shape);

    // MARK: the arrow (upstream's numbers)

    [Fact]
    public void TheArrowIsUpstreamsOutlineInItsOwnBox()
    {
        PointD[] expected = [new(4.5, 4.0), new(4.5, 31.5), new(10.5, 25.5), new(14.5, 35.5), new(18.5, 33.8), new(14.6, 24.0), new(22.5, 23.5)];
        var vertices = Vertices(CursorSprite.For(PointerShape.Arrow));
        Assert.Equal(expected.Length, vertices.Count);
        for (var i = 0; i < expected.Length; i++)
        {
            MotionFixtures.Near(expected[i].X, vertices[i].X * 28, 1e-9);
            MotionFixtures.Near(expected[i].Y, vertices[i].Y * 40, 1e-9);
        }
    }

    [Fact]
    public void TheArrowIsAllStraightEdges() =>
        Assert.DoesNotContain(CursorSprite.For(PointerShape.Arrow).Commands, c => c is CursorPathCommand.Curve);

    [Fact]
    public void TheArrowsHotSpotIsItsTipAndTheTipIsAVertex()
    {
        var geometry = CursorSprite.For(PointerShape.Arrow);
        MotionFixtures.Near(4.5 / 28, geometry.HotSpot.X, 1e-12);
        MotionFixtures.Near(4.0 / 40, geometry.HotSpot.Y, 1e-12);
        Assert.Equal(geometry.HotSpot, ((CursorPathCommand.Move)geometry.Commands[0]).Point);
    }

    [Fact]
    public void TheUpstreamBoxAndHotSpotConstantsAreKept()
    {
        Assert.Equal(new SizeD(28, 40), CursorSprite.FallbackSize);
        Assert.Equal(new PointD(4.5, 4.0), CursorSprite.FallbackHotSpot);
    }

    [Fact]
    public void TheArrowStyleIsBlackWithAWhiteOutlineAndASoftShadow()
    {
        Assert.Equal(0, CursorSprite.FillColorGray);
        Assert.Equal(1, CursorSprite.OutlineColorGray);
        Assert.Equal(2.4, CursorSprite.OutlineWidth);
        Assert.Equal(0.8, CursorSprite.ShadowOffsetY);
        Assert.Equal(2.2, CursorSprite.ShadowBlur);
        Assert.Equal(0.35, CursorSprite.ShadowAlpha);
    }

    [Fact]
    public void TheArrowPointsDownAndRightFromItsTip()
    {
        var points = Vertices(CursorSprite.For(PointerShape.Arrow));
        var tip = points[0];
        Assert.All(points.Skip(1), p => Assert.True(p.Y > tip.Y && p.X >= tip.X));
    }

    // MARK: new Windows shapes

    [Fact]
    public void TheIBeamIsASymmetricTextBeamCentredOnItsHotSpot()
    {
        var geometry = CursorSprite.For(PointerShape.IBeam);
        var vertices = Vertices(geometry);
        MotionFixtures.Near(0.5, geometry.HotSpot.X, 1e-12);
        MotionFixtures.Near(0.5, geometry.HotSpot.Y, 1e-12);
        MotionFixtures.Near(0.5, (vertices.Min(p => p.X) + vertices.Max(p => p.X)) / 2, 1e-12);
        MotionFixtures.Near(0.5, (vertices.Min(p => p.Y) + vertices.Max(p => p.Y)) / 2, 1e-12);
        Assert.True(Inside(vertices, geometry.HotSpot));
    }

    [Fact]
    public void TheIBeamIsTallAndNarrow()
    {
        var vertices = Vertices(CursorSprite.For(PointerShape.IBeam));
        var width = (vertices.Max(p => p.X) - vertices.Min(p => p.X)) * 28;
        var height = (vertices.Max(p => p.Y) - vertices.Min(p => p.Y)) * 40;
        Assert.True(height > width * 2);
    }

    [Fact]
    public void TheCrossIsASymmetricPlusCentredOnItsHotSpot()
    {
        var geometry = CursorSprite.For(PointerShape.Cross);
        var vertices = Vertices(geometry);
        MotionFixtures.Near(0.5, geometry.HotSpot.X, 1e-12);
        MotionFixtures.Near(0.5, geometry.HotSpot.Y, 1e-12);
        Assert.True(Inside(vertices, geometry.HotSpot));
        MotionFixtures.Near(0.5, (vertices.Min(p => p.X) + vertices.Max(p => p.X)) / 2, 1e-12);
        MotionFixtures.Near(0.5, (vertices.Min(p => p.Y) + vertices.Max(p => p.Y)) / 2, 1e-12);
    }

    [Fact]
    public void TheCrossHasTwelveCornersAndEqualArms()
    {
        var vertices = Vertices(CursorSprite.For(PointerShape.Cross));
        Assert.Equal(12, vertices.Count);
        var horizontal = (vertices.Max(p => p.X) - vertices.Min(p => p.X)) * 28;
        var vertical = (vertices.Max(p => p.Y) - vertices.Min(p => p.Y)) * 40;
        MotionFixtures.Near(horizontal, vertical, 1e-9);
    }

    [Fact]
    public void TheHandIsMadeOfCurvesAndItsHotSpotIsTheFingertip()
    {
        var geometry = CursorSprite.For(PointerShape.Hand);
        Assert.Contains(geometry.Commands, c => c is CursorPathCommand.Curve);
        var tops = Points(geometry).Min(p => p.Y);
        // The fingertip is the highest part and the hot spot sits just under its curve.
        Assert.True(geometry.HotSpot.Y < 0.25 && geometry.HotSpot.Y >= tops);
        Assert.True(Inside(Vertices(geometry), new PointD(geometry.HotSpot.X, geometry.HotSpot.Y + 0.1)));
    }

    [Fact]
    public void TheHandsPalmIsBelowItsFingertip()
    {
        var vertices = Vertices(CursorSprite.For(PointerShape.Hand));
        Assert.True(vertices.Max(p => p.Y) - CursorSprite.For(PointerShape.Hand).HotSpot.Y > 0.5);
    }

    [Fact]
    public void ACurveReallyHasTwoControlPointsAndAnEnd()
    {
        var curve = CursorSprite.For(PointerShape.Hand).Commands.OfType<CursorPathCommand.Curve>().First();
        Assert.NotEqual(curve.Control1, curve.Control2);
        Assert.NotEqual(curve.Control1, curve.Point);
    }

    // MARK: bitmap size

    [Theory]
    [InlineData(28, 28, 40)]
    [InlineData(56, 56, 80)]
    [InlineData(14, 14, 20)]
    [InlineData(34, 34, 49)]
    [InlineData(3, 8, 11)]
    [InlineData(-10, 8, 11)]
    [InlineData(8.4, 8, 11)]
    [InlineData(27.5, 28, 40)]
    public void TheBitmapIsAtLeastEightWideAndKeepsTheBoxShape(double requested, double width, double height)
    {
        var size = CursorSprite.PixelSize(requested);
        Assert.Equal(width, size.Width);
        Assert.Equal(height, size.Height);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void ANonsenseSizeFallsBackToTheMinimum(double requested) =>
        Assert.Equal(8, CursorSprite.PixelSize(requested).Width);

    [Fact]
    public void TheHotSpotLandsWhereAClickDidInsideTheBitmap()
    {
        var arrow = CursorSprite.For(PointerShape.Arrow);
        var one = CursorSprite.HotSpotPixels(arrow, 28);
        MotionFixtures.Near(4.5, one.X, 1e-9);
        MotionFixtures.Near(4.0, one.Y, 1e-9);
        var two = CursorSprite.HotSpotPixels(arrow, 56);
        MotionFixtures.Near(9, two.X, 1e-9);
        MotionFixtures.Near(8, two.Y, 1e-9);
    }

    [Theory, MemberData(nameof(Shapes))]
    public void TheHotSpotPixelIsInsideTheBitmap(PointerShape shape)
    {
        foreach (var width in new[] { 8.0, 20, 34, 100 })
        {
            var size = CursorSprite.PixelSize(width);
            var hot = CursorSprite.HotSpotPixels(CursorSprite.For(shape), width);
            Assert.InRange(hot.X, 0, size.Width);
            Assert.InRange(hot.Y, 0, size.Height);
        }
    }

    // MARK: ring bitmap

    [Theory]
    [InlineData(22, 2.4, 49)]
    [InlineData(10, 1, 22)]
    [InlineData(0.5, 0.5, 4)]
    [InlineData(1, 0.6, 4)]
    public void TheRingBitmapIsTheCirclePlusItsStrokeAndNeverBelowFour(double radius, double lineWidth, double side) =>
        Assert.Equal(side, CursorSprite.RingSide(radius, lineWidth));

    [Theory]
    [InlineData(22, 2.4)]
    [InlineData(10, 1)]
    [InlineData(19.25, 1.2)]
    public void TheRingStrokeFitsInsideItsBitmap(double radius, double lineWidth)
    {
        var side = CursorSprite.RingSide(radius, lineWidth);
        var box = CursorSprite.RingBox(radius, lineWidth);
        Assert.True(box.X - lineWidth / 2 >= -1e-9);
        Assert.True(box.Right + lineWidth / 2 <= side + 1e-9);
        Assert.True(box.Bottom + lineWidth / 2 <= side + 1e-9);
    }

    [Fact]
    public void TheRingBoxIsASquareCentredInTheBitmap()
    {
        var box = CursorSprite.RingBox(22, 2.4);
        Assert.Equal(box.Width, box.Height);
        MotionFixtures.Near(CursorSprite.RingSide(22, 2.4) / 2, box.X + box.Width / 2 + 0, 1.2 + 1e-9);
    }

    [Fact]
    public void TheRingBoxIsUpstreamsStrokeEllipseRect()
    {
        var box = CursorSprite.RingBox(22, 2.4);
        MotionFixtures.Near(2.4 / 2 + (49.0 / 2 - 22), box.X, 1e-12);
        MotionFixtures.Near(22 * 2 - 2.4, box.Width, 1e-12);
    }
}
