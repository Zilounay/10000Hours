using System.Buffers;

namespace _5000Hours.Services;

internal static class BoundedImageWriter
{
    private const int BufferSize = 81_920;

    public static async Task WriteAsync(
        HttpContent content,
        string destinationPath,
        long maximumBytes,
        CancellationToken cancellationToken)
    {
        if (content.Headers.ContentLength is long contentLength && contentLength > maximumBytes)
        {
            throw new InvalidDataException(
                $"The image response exceeded the {maximumBytes:N0}-byte size limit.");
        }

        var temporaryPath = $"{destinationPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using var source = await content.ReadAsStreamAsync(cancellationToken);
            await using (var destination = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                BufferSize,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                long totalBytes = 0;
                try
                {
                    while (true)
                    {
                        var bytesRead = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken);
                        if (bytesRead == 0)
                        {
                            break;
                        }

                        totalBytes += bytesRead;
                        if (totalBytes > maximumBytes)
                        {
                            throw new InvalidDataException(
                                $"The image response exceeded the {maximumBytes:N0}-byte size limit.");
                        }

                        await destination.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                    }

                    await destination.FlushAsync(cancellationToken);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }
            }

            File.Move(temporaryPath, destinationPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }
}
