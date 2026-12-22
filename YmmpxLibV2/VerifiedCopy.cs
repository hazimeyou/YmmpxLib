using System.Buffers;
using System.Security.Cryptography;

namespace YmmpxLibV2;

internal static class VerifiedCopy
{
    internal static async Task CopyAsync(Stream input, Stream output, long length, string? sha256, CancellationToken token)
    {
        using var hash = sha256 is null ? null : IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            long remaining = length;
            int count;
            while ((count = await input.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
            {
                if (count > remaining)
                    throw new InvalidDataException("Resource exceeds declared length.");
                remaining -= count;
                hash?.AppendData(buffer, 0, count);
                await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            }
            if (remaining != 0 || (hash is not null && Convert.ToHexString(hash.GetHashAndReset()) != sha256))
                throw new InvalidDataException("Resource length or SHA-256 mismatch.");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
