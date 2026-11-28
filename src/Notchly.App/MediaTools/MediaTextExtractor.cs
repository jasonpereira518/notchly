// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: the text extractor of upstream's MediaService (extractTextWork). Upstream asks Vision for the text of a picture file; Windows
// asks its own OCR engine (Windows.Media.Ocr) in the languages of the person's profile. Nothing leaves this PC. The engine has no "accurate"
// or "language correction" switches, so the tool offers neither.
using System.IO;
using System.Text;
using Notchly.App.Platform.Capture;
using Notchly.App.Platform.Ocr;
using Notchly.Core.Capture;
using Notchly.Core.Media;
using Notchly.Core.Notch;
using Notchly.Core.Tools;

namespace Notchly.App.MediaTools;

internal sealed record TextOutcome(string Text, string? Output, long OriginalBytes, long OutputBytes, double Seconds);

internal static class MediaTextExtractor
{
    public const string NoLanguage = "Windows has no text recognition language installed. Add one in Settings > Time & language > Language & region.";
    public const string TooLarge = "This picture is too large to read.";

    /// <summary>Reads the text of a picture; also writes it as UTF-8 to <paramref name="output"/> when one is given (a path that does not exist yet).</summary>
    public static async Task<TextOutcome> RunAsync(string input, string? output, CancellationToken cancel)
    {
        var started = DateTime.UtcNow;
        if (!TextRecognizer.IsAvailable) throw new MediaToolException(NoLanguage);
        var probe = MediaImageSource.Probe(input) ?? throw new MediaToolException(MediaImageProcessor.Unreadable);
        if (!MediaImageSupport.ImageRenderSizeIsSafe(new SizeD(probe.Width, probe.Height))) throw new MediaToolException(TooLarge);
        var decoded = await StaRunner.Run(() => MediaImageSource.Decode(input)) ?? throw new MediaToolException(MediaImageProcessor.Unreadable);
        cancel.ThrowIfCancellationRequested();
        var picture = await StaRunner.Run(() => ImageCodec.FromBitmap(decoded.Pixels));
        var lines = await TextRecognizer.ReadDocumentLinesAsync(picture) ?? throw new MediaToolException(NoLanguage);
        cancel.ThrowIfCancellationRequested();
        var text = ScreenTextSupport.JoinRecognizedText(lines, removingLineBreaks: false);
        long bytes = Encoding.UTF8.GetByteCount(text);
        if (output is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            var staged = MediaNaming.TemporaryOutputPath(output, Guid.NewGuid());
            try
            {
                await File.WriteAllTextAsync(staged, text, new UTF8Encoding(false), cancel);
                File.Move(staged, output, false);
                staged = "";
                bytes = new FileInfo(output).Length;
            }
            finally
            {
                if (staged.Length > 0) { try { File.Delete(staged); } catch (IOException) { } }
            }
        }
        return new TextOutcome(text, output, decoded.FileBytes, bytes, (DateTime.UtcNow - started).TotalSeconds);
    }
}
