// SPDX-License-Identifier: GPL-3.0-or-later
// Port of upstream's RecorderComposer: draws one finished frame from a decoded picture of the recording and the solved frame plan. The
// editor's preview and both exporters use this one renderer, so what is previewed is what is exported. Order, as upstream: the backdrop
// and the card's soft shadow, then inside the rounded card the zoomed picture with the pointer, click ring and privacy blurs (they move
// with the picture), then captions and pictures on the canvas itself.
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Notchly.App.Platform.Capture;
using Notchly.App.Platform.Recording;
using Notchly.App.Screenshots;
using Notchly.Core.Capture;
using Notchly.Core.Notch;
using Notchly.Core.Recorder;

namespace Notchly.App.Recorder;

internal sealed class RecorderFrameRenderer
{
    private static readonly Typeface TextFace = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Dictionary<PointerShape, Geometry> Cursors = [];

    private readonly RecorderFramePlan _plan;
    private readonly RecorderEditDocument _document;
    private readonly RecorderPointerTrack _track;
    private readonly BitmapSource? _backdropPicture;
    private readonly Dictionary<Guid, BitmapSource> _pictures = [];

    public RecorderFrameRenderer(RecorderFramePlan plan, RecorderEditDocument document, RecorderPointerTrack track)
    {
        _plan = plan;
        _document = document;
        _track = track;
        var style = plan.Backdrop;
        if (style.Kind == BackdropKind.Image && !string.IsNullOrEmpty(style.ImagePath)) _backdropPicture = Load(style.ImagePath);
        foreach (var image in plan.Images)
            if (Load(image.Path) is { } picture) _pictures[image.Id] = picture;
    }

    public RecorderFramePlan Plan => _plan;

    private static BitmapSource? Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri(path);
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception) { return null; }
    }

    /// <summary>Draws frame <paramref name="frame"/> at <paramref name="k"/> drawing units per canvas pixel from the decoded picture.</summary>
    public void Draw(DrawingContext dc, int frame, VideoFrame source, double k)
    {
        var state = _plan.At(frame);
        var canvas = new Rect(0, 0, _plan.CanvasSize.Width * k, _plan.CanvasSize.Height * k);
        if (_plan.HasBackdrop) DrawBackdrop(dc, canvas);
        else dc.DrawRectangle(Brushes.Black, null, canvas);
        var card = new Rect(_plan.Card.X * k, _plan.Card.Y * k, _plan.Card.Width * k, _plan.Card.Height * k);
        var corner = _plan.CardCorner * k;
        if (_plan.HasBackdrop && corner > 0) DrawShadow(dc, card, corner, canvas.Height);
        dc.PushClip(corner > 0 ? new RectangleGeometry(card, corner, corner) : new RectangleGeometry(card));
        var bitmap = BitmapSource.Create(source.Width, source.Height, 96, 96, PixelFormats.Bgra32, null, source.Bgra, source.Width * 4);

        // The card is the picture; zooming leans into it about the travel the plan solved.
        var zoom = state.Zoom;
        var origin = RecorderMotion.ViewportOrigin(state.Travel, zoom);
        dc.PushTransform(new TranslateTransform(card.X, card.Y));
        dc.PushTransform(new MatrixTransform(zoom, 0, 0, zoom, -origin.X * card.Width * zoom, -origin.Y * card.Height * zoom));
        var cardLocal = new Rect(0, 0, card.Width, card.Height);
        dc.DrawImage(bitmap, cardLocal);
        DrawBlurs(dc, frame, source, cardLocal);
        if (_plan.ShowsPointer && state.PointerVisible) DrawPointer(dc, state, cardLocal);
        dc.Pop();
        dc.Pop();
        dc.Pop();
        DrawOverlays(dc, frame, canvas);
    }

    // MARK: Background

    private void DrawBackdrop(DrawingContext dc, Rect canvas)
    {
        var style = _plan.Backdrop;
        Brush? fill = style.Kind switch
        {
            BackdropKind.Preset => EditorRenderer.Gradient(BackdropIds.Parse(style.PresetId) is { } id ? BackdropIds.Stops(id) : [(0.1, 0.1, 0.12)], canvas),
            BackdropKind.Solid => style.Colors is { Length: > 0 } c ? EditorRenderer.Solid(c[0]) : Brushes.Black,
            BackdropKind.Gradient => style.Colors is { Length: > 1 } g ? EditorRenderer.Gradient(g.Select(x => (x[0], x[1], x[2])).ToList(), canvas) : Brushes.Black,
            _ => null,
        };
        if (fill is not null) { dc.DrawRectangle(fill, null, canvas); return; }
        dc.DrawRectangle(Brushes.Black, null, canvas);
        if (style.Kind == BackdropKind.Image && _backdropPicture is { } picture
            && BackdropGeometry.AspectFill(new SizeD(picture.PixelWidth, picture.PixelHeight), _plan.CanvasSize) is { } place)
        {
            dc.PushClip(new RectangleGeometry(canvas));
            var k = canvas.Width / _plan.CanvasSize.Width;
            dc.DrawImage(picture, new Rect(place.X * k, place.Y * k, place.Width * k, place.Height * k));
            dc.Pop();
        }
    }

    /// <summary>The recording sits on the background rather than in it, and a soft shadow is the whole difference (WPF has no blur here, so a few widening faint outlines).</summary>
    private static void DrawShadow(DrawingContext dc, Rect card, double corner, double canvasHeight)
    {
        var blur = Math.Min(canvasHeight * 0.045, 90);
        var offset = Math.Min(canvasHeight * 0.012, 26);
        for (var i = 8; i >= 1; i--)
        {
            var grow = blur * i / 8;
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb((byte)(0.42 * 255 / 12), 0, 0, 0)), null,
                new Rect(card.X - grow, card.Y - grow + offset, card.Width + grow * 2, card.Height + grow * 2), corner + grow, corner + grow);
        }
    }

    // MARK: Inside the card

    private void DrawBlurs(DrawingContext dc, int frame, VideoFrame source, Rect card)
    {
        for (var i = 0; i < _plan.Blurs.Count; i++)
        {
            if (!_plan.BlurCovers(i, frame)) continue;
            var region = _plan.Blurs[i];
            var pixels = region.PixelRect(new SizeD(source.Width, source.Height));
            var x = (int)Math.Clamp(Math.Floor(pixels.X), 0, source.Width - 1);
            var y = (int)Math.Clamp(Math.Floor(pixels.Y), 0, source.Height - 1);
            var w = (int)Math.Clamp(Math.Ceiling(pixels.Right) - x, 1, source.Width - x);
            var h = (int)Math.Clamp(Math.Ceiling(pixels.Bottom) - y, 1, source.Height - y);
            // Only the covered part is copied out, blocked and put back where it was.
            var stride = w * 4;
            var patch = new byte[h * stride];
            for (var row = 0; row < h; row++) Buffer.BlockCopy(source.Bgra, ((y + row) * source.Width + x) * 4, patch, row * stride, stride);
            PixelOps.Pixelate(patch, w, h, stride, new RectD(0, 0, w, h), Math.Clamp(region.Strength, PixelOps.MinimumLevel, PixelOps.MaximumLevel), false, null);
            var bitmap = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, patch, stride);
            var sx = card.Width / source.Width;
            var sy = card.Height / source.Height;
            dc.DrawImage(bitmap, new Rect(x * sx, y * sy, w * sx, h * sy));
        }
    }

    private void DrawPointer(DrawingContext dc, RecorderFrameState state, Rect card)
    {
        var sourceHeight = _plan.SourceSize.Height;
        // The arrow's width in recorded pixels, then in card units (the card may be a different size than the recording).
        var widthSource = RecorderSupport.PointerPixelSize(_plan.SourceSize, _document.PointerSize, _track.SystemScale);
        var unitScale = card.Width / _plan.SourceSize.Width;
        var width = Math.Max(CursorSprite.MinPixelWidth, widthSource) * unitScale;
        var x = state.Pointer.X * card.Width;
        var y = state.Pointer.Y * card.Height;
        var geometry = CursorSprite.For(state.ShapeIndex);
        var heightPx = width * CursorSprite.DesignHeight / CursorSprite.DesignWidth;
        var punch = state.PressScale;

        if (_plan.ShowsClickRing && state.RingProgress is { } progress)
        {
            var ring = RecorderMotion.RingAppearance(progress, widthSource / 34.0 * unitScale);
            if (ring.Alpha > 0.01)
                dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb((byte)Math.Clamp(ring.Alpha * 255, 0, 255), 255, 255, 255)), Math.Max(0.5, ring.LineWidth)),
                    new Point(x, y), Math.Max(0.5, ring.Radius), Math.Max(0.5, ring.Radius));
        }

        dc.PushOpacity(Math.Clamp(state.PointerOpacity, 0, 1));
        // The press shrinks the arrow about its tip.
        dc.PushTransform(new ScaleTransform(punch, punch, x, y));
        var hotX = geometry.HotSpot.X * width;
        var hotY = geometry.HotSpot.Y * heightPx;
        dc.PushTransform(new MatrixTransform(width, 0, 0, heightPx, x - hotX, y - hotY));
        var path = PathFor(geometry);
        var outline = new Pen(Brushes.White, CursorSprite.OutlineWidth / CursorSprite.DesignWidth * 1.0) { LineJoin = PenLineJoin.Round };
        var shadowBrush = new SolidColorBrush(Color.FromArgb((byte)(CursorSprite.ShadowAlpha * 255), 0, 0, 0));
        dc.PushTransform(new TranslateTransform(0, CursorSprite.ShadowOffsetY / CursorSprite.DesignHeight));
        dc.DrawGeometry(shadowBrush, new Pen(shadowBrush, CursorSprite.OutlineWidth / CursorSprite.DesignWidth) { LineJoin = PenLineJoin.Round }, path);
        dc.Pop();
        dc.DrawGeometry(Brushes.Black, outline, path);
        dc.Pop();
        dc.Pop();
        dc.Pop();
    }

    private static Geometry PathFor(CursorShapeGeometry shape)
    {
        if (Cursors.TryGetValue(shape.Shape, out var cached)) return cached;
        var geometry = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var context = geometry.Open())
        {
            var open = false;
            foreach (var command in shape.Commands)
            {
                switch (command)
                {
                    case CursorPathCommand.Move move: context.BeginFigure(P(move.Point), true, true); open = true; break;
                    case CursorPathCommand.Line line when open: context.LineTo(P(line.Point), true, true); break;
                    case CursorPathCommand.Curve curve when open: context.BezierTo(P(curve.Control1), P(curve.Control2), P(curve.Point), true, true); break;
                }
            }
        }
        geometry.Freeze();
        Cursors[shape.Shape] = geometry;
        return geometry;
    }

    private static Point P(PointD p) => new(p.X, p.Y);

    // MARK: On the canvas

    private void DrawOverlays(DrawingContext dc, int frame, Rect canvas)
    {
        var size = _plan.CanvasSize;
        var k = canvas.Width / size.Width;
        for (var i = 0; i < _plan.Images.Count; i++)
        {
            var overlay = _plan.Images[i];
            var opacity = _plan.ImageOpacity(i, frame);
            if (opacity <= 0.001 || !_pictures.TryGetValue(overlay.Id, out var picture)) continue;
            if (RecorderImageOverlay.DrawnSize(new SizeD(picture.PixelWidth, picture.PixelHeight), overlay.Size, size) is not { } drawn) continue;
            var origin = overlay.Anchor.Origin(drawn, size);
            dc.PushOpacity(Math.Clamp(opacity, 0, 1));
            dc.DrawImage(picture, new Rect(origin.X * k, origin.Y * k, drawn.Width * k, drawn.Height * k));
            dc.Pop();
        }
        for (var i = 0; i < _plan.Texts.Count; i++)
        {
            var overlay = _plan.Texts[i];
            var opacity = _plan.TextOpacity(i, frame);
            if (opacity <= 0.001 || overlay.Text.Length == 0) continue;
            var fontSize = Math.Max(8, size.Height * overlay.Size) * k;
            var (r, g, b) = overlay.Palette.Components();
            var color = Color.FromRgb((byte)Math.Round(r * 255), (byte)Math.Round(g * 255), (byte)Math.Round(b * 255));
            var text = new FormattedText(overlay.Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, TextFace, fontSize, new SolidColorBrush(color), 1)
            {
                MaxTextWidth = Math.Max(1, (size.Width - Math.Min(size.Width, size.Height) * 0.1) * k), TextAlignment = TextAlignment.Center,
            };
            var drawn = new SizeD(text.Width / k, text.Height / k);
            var origin = overlay.Anchor.Origin(drawn, size);
            var at = new Point(origin.X * k, origin.Y * k);
            dc.PushOpacity(Math.Clamp(opacity, 0, 1));
            // A soft shadow keeps white text legible on a bright recording.
            var dark = new FormattedText(overlay.Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, TextFace, fontSize,
                new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)), 1) { MaxTextWidth = text.MaxTextWidth, TextAlignment = TextAlignment.Center };
            dc.DrawText(dark, new Point(at.X + fontSize * 0.04, at.Y + fontSize * 0.06));
            dc.DrawText(text, at);
            dc.Pop();
        }
    }

    // MARK: Output

    /// <summary>Renders frame <paramref name="frame"/> to a bitmap of the plan's canvas size (what the exporters encode).</summary>
    public BitmapSource Render(int frame, VideoFrame source, RenderTargetBitmap? target = null)
    {
        var width = (int)_plan.CanvasSize.Width;
        var height = (int)_plan.CanvasSize.Height;
        var bitmap = target ?? new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        if (target is not null) bitmap.Clear();
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) Draw(dc, frame, source, 1);
        bitmap.Render(visual);
        return bitmap;
    }
}
