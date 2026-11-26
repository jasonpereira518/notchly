// SPDX-License-Identifier: GPL-3.0-or-later
// Port of the model half of upstream's RecorderEditorController: the take being edited, its edit document with undo and redo (60 steps,
// like upstream), the solved frame plan the preview draws from, the frames of the master by time, and the saved edit.json. The window
// only shows and changes this.
using System.IO;
using System.Windows.Threading;
using Notchly.App.Platform.Recording;
using Notchly.Core.Notch;
using Notchly.Core.Recorder;
using Serilog;

namespace Notchly.App.Recorder;

internal sealed class RecorderEditorSession : IDisposable
{
    private const int UndoLimit = 60, PreviewFrameRate = 30;
    private readonly List<RecorderEditDocument> _undo = [];
    private readonly List<RecorderEditDocument> _redo = [];
    private readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly SequentialFrames _frames;
    private readonly bool _automaticZoom;

    private RecorderEditorSession(RecordingTake take, SequentialFrames frames, RecorderEditDocument document, RecorderPointerTrack track,
        RecorderTypingTrack typing, double duration, bool automaticZoom)
    {
        Take = take;
        _frames = frames;
        Document = document;
        Track = track;
        Typing = typing;
        Duration = duration;
        _automaticZoom = automaticZoom;
        _save.Tick += (_, _) => { _save.Stop(); WriteDocument(); };
        Rebuild();
    }

    public RecordingTake Take { get; }
    public RecorderEditDocument Document { get; private set; }
    public RecorderPointerTrack Track { get; }
    public RecorderTypingTrack Typing { get; }
    /// <summary>The master's length in seconds.</summary>
    public double Duration { get; }
    public SizeD SourceSize => new(_frames.Width, _frames.Height);
    public RecorderFramePlan? Plan { get; private set; }
    public RecorderFrameRenderer? Renderer { get; private set; }
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    /// <summary>The document or the plan changed: the preview must be drawn again.</summary>
    public event Action? Changed;

    /// <summary>Opens a take; null when its master cannot be read.</summary>
    public static RecorderEditorSession? Open(RecordingTake take, bool automaticZoom)
    {
        var reader = SequentialFrames.Open(take.Files.Video, take.Rotation);
        if (reader is null) return null;
        var duration = reader.Duration.TotalSeconds > 0 ? reader.Duration.TotalSeconds : take.Duration.TotalSeconds;
        var document = File.Exists(take.Files.Edit)
            ? RecorderEditDocument.DecodedBytes(File.ReadAllBytes(take.Files.Edit))
            : new RecorderEditDocument { KeepsMicrophone = take.HasMicrophone, KeepsSystemAudio = take.HasSystemAudio };
        var track = File.Exists(take.Files.Pointer) ? RecorderPointerTrack.Decoded(File.ReadAllBytes(take.Files.Pointer)) : new RecorderPointerTrack();
        var typing = File.Exists(take.Files.Typing) ? RecorderTypingTrack.Decoded(File.ReadAllBytes(take.Files.Typing)) : new RecorderTypingTrack();
        document = document.Sanitized(duration);
        // The first set of zooms comes from the clicks, once; after that they belong to the person.
        if (!document.ZoomsGenerated)
        {
            var generated = automaticZoom && document.ZoomEnabled
                ? RecorderMotion.ZoomSegments(track.Clicks, typing.Times, duration)
                    .Select(s => new RecorderTimeline.ZoomSegment(Guid.NewGuid(), s.Start, s.End, RecorderSupport.SanitizedZoomAmount(document.ZoomAmount))).ToList()
                : [];
            document = document with { ZoomSegments = generated, ZoomsGenerated = true };
        }
        return new RecorderEditorSession(take, reader, document, track, typing, duration, automaticZoom);
    }

    // MARK: Editing

    /// <summary>Changes the document (one undo step). Returns whether anything changed.</summary>
    public bool Commit(RecorderEditDocument next, bool newStep = true)
    {
        next = next.Sanitized(Duration);
        if (next.Equals(Document)) return false;
        // A drag is one step however many times it commits.
        if (newStep && _gestureBase is null)
        {
            _undo.Add(Document);
            if (_undo.Count > UndoLimit) _undo.RemoveAt(0);
            _redo.Clear();
        }
        var previous = Document;
        Document = next;
        if (previous.AffectsPicture(next) || previous.AffectsTiming(next) || previous.ZoomAmount != next.ZoomAmount) Rebuild();
        ScheduleSave();
        Changed?.Invoke();
        return true;
    }

    private RecorderEditDocument? _gestureBase;

    /// <summary>Starts a drag: every change until <see cref="EndGesture"/> is one undo step.</summary>
    public void BeginGesture() => _gestureBase = Document;

    public void EndGesture()
    {
        if (_gestureBase is { } start && !start.Equals(Document))
        {
            _undo.Add(start);
            if (_undo.Count > UndoLimit) _undo.RemoveAt(0);
            _redo.Clear();
            Changed?.Invoke();
        }
        _gestureBase = null;
    }

    public void Undo()
    {
        if (_undo.Count == 0) return;
        _redo.Add(Document);
        Document = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        Rebuild();
        ScheduleSave();
        Changed?.Invoke();
    }

    public void Redo()
    {
        if (_redo.Count == 0) return;
        _undo.Add(Document);
        Document = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        Rebuild();
        ScheduleSave();
        Changed?.Invoke();
    }

    /// <summary>The click zooms rebuilt on request, when the timeline was emptied by mistake.</summary>
    public void RestoreAutomaticZooms() =>
        Commit(Document.RestoringAutomaticZooms(amount => RecorderMotion.ZoomSegments(Track.Clicks, Typing.Times, Duration)
            .Select(s => new RecorderTimeline.ZoomSegment(Guid.NewGuid(), s.Start, s.End, amount)).ToList()));

    private void Rebuild()
    {
        Plan = RecorderFramePlan.Build(Document, Track, SourceSize, PreviewFrameRate, Duration);
        Renderer = Plan is null ? null : new RecorderFrameRenderer(Plan, Document, Track);
    }

    // MARK: Frames

    /// <summary>The picture of the master at <paramref name="sourceTime"/> (the last one at or before it); sequential reads walk forward.</summary>
    public VideoFrame? FrameAt(double sourceTime) => _frames.FrameAt(sourceTime);

    // MARK: Saving the document

    private void ScheduleSave()
    {
        _save.Stop();
        _save.Start();
    }

    public void WriteDocument()
    {
        try
        {
            if (Document.Encoded() is { } json) File.WriteAllText(Take.Files.Edit, json);
        }
        catch (Exception e) { Log.Debug(e, "Recorder: edit.json could not be written"); }
    }

    public void Dispose()
    {
        if (_save.IsEnabled) { _save.Stop(); WriteDocument(); }
        _frames.Dispose();
    }
}
