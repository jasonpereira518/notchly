// SPDX-License-Identifier: GPL-3.0-or-later
// Windows-only: how a message travels over the pipe: a four-byte little-endian length, then that many bytes of UTF-8 JSON. The length is
// checked before anything is allocated, so a peer cannot make the helper (or the app) reserve gigabytes by lying about it.
using System.Buffers.Binary;
using System.Text.Json;

namespace Notchly.Core.Helper;

public static class HelperFraming
{
    public static byte[] Encode(HelperEnvelope envelope)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(envelope, HelperProtocol.Json);
        if (body.Length > HelperProtocol.MaximumFrameBytes) throw new InvalidOperationException("The message is too large to send.");
        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, body.Length);
        body.CopyTo(frame, 4);
        return frame;
    }

    public static async Task WriteAsync(Stream stream, HelperEnvelope envelope, CancellationToken cancel = default)
    {
        await stream.WriteAsync(Encode(envelope), cancel).ConfigureAwait(false);
        await stream.FlushAsync(cancel).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads one message. Returns null when the stream ended cleanly between messages; throws <see cref="InvalidDataException"/> for a length
    /// out of bounds, a message cut short, or JSON that is not an envelope.
    /// </summary>
    public static async Task<HelperEnvelope?> ReadAsync(Stream stream, CancellationToken cancel = default)
    {
        var header = new byte[4];
        var first = await ReadExactAsync(stream, header, cancel).ConfigureAwait(false);
        if (first == 0) return null;
        if (first < 4) throw new InvalidDataException("The message header was cut short.");
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length <= 0 || length > HelperProtocol.MaximumFrameBytes) throw new InvalidDataException($"A message length of {length} bytes is not allowed.");
        var body = new byte[length];
        if (await ReadExactAsync(stream, body, cancel).ConfigureAwait(false) < length) throw new InvalidDataException("The message was cut short.");
        return Decode(body);
    }

    public static HelperEnvelope Decode(ReadOnlySpan<byte> body)
    {
        try
        {
            var envelope = JsonSerializer.Deserialize<HelperEnvelope>(body, HelperProtocol.Json);
            if (envelope is null || string.IsNullOrWhiteSpace(envelope.Type) || envelope.Type.Length > 32) throw new InvalidDataException("The message has no type.");
            return envelope;
        }
        catch (JsonException e) { throw new InvalidDataException("The message is not valid.", e); }
    }

    private static async Task<int> ReadExactAsync(Stream stream, byte[] buffer, CancellationToken cancel)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total), cancel).ConfigureAwait(false);
            if (read == 0) break;
            total += read;
        }
        return total;
    }
}
