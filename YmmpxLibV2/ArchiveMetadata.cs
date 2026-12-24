using System.IO.Compression;
using System.Text;

namespace YmmpxLibV2;

internal static class ArchiveMetadata
{
    // Read in bounded chunks even if the ZIP directory lies about the decompressed size.
    internal static async Task<string> ReadAsync(ZipArchiveEntry entry, long limit, CancellationToken token)
    {
        if (entry.Length > limit) throw new InvalidDataException("Metadata is too large.");
        await using var stream = entry.Open();
        var buffer = new byte[16384];
        var header = (int)Math.Min(entry.Length, 4);
        await stream.ReadExactlyAsync(buffer.AsMemory(0, header), token).ConfigureAwait(false);
        var (encoding, offset) = EncodingFor(buffer.AsSpan(0, header));
        var decoder = encoding.GetDecoder();
        var chars = new char[encoding.GetMaxCharCount(buffer.Length)];
        var text = new StringBuilder();
        var remaining = entry.Length - header;
        var length = header;
        try
        {
            while (true)
            {
                var count = decoder.GetChars(buffer, offset, length - offset, chars, 0, remaining == 0);
                text.Append(chars, 0, count);
                if (remaining == 0) break;
                offset = 0;
                length = (int)Math.Min(remaining, buffer.Length);
                await stream.ReadExactlyAsync(buffer.AsMemory(0, length), token).ConfigureAwait(false);
                remaining -= length;
            }
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException("Invalid metadata encoding.", ex);
        }
        if (await stream.ReadAsync(buffer.AsMemory(0, 1), token).ConfigureAwait(false) != 0)
            throw new InvalidDataException("Metadata exceeds its declared size.");
        return text.ToString();
    }

    // Retain the legacy BOM formats without replacement-character fallback.
    private static (Encoding, int) EncodingFor(ReadOnlySpan<byte> header) => header switch
    {
        [0xff, 0xfe, 0, 0] => (new UTF32Encoding(false, false, true), 4),
        [0, 0, 0xfe, 0xff] => (new UTF32Encoding(true, false, true), 4),
        [0xff, 0xfe, ..] => (new UnicodeEncoding(false, false, true), 2),
        [0xfe, 0xff, ..] => (new UnicodeEncoding(true, false, true), 2),
        [0xef, 0xbb, 0xbf, ..] => (new UTF8Encoding(false, true), 3),
        _ => (new UTF8Encoding(false, true), 0)
    };
}
