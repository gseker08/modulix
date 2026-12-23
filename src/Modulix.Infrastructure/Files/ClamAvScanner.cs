using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Modulix.Core.Files;

namespace Modulix.Infrastructure.Files;

/// <summary>
/// ClamAV <c>clamd</c> ile TCP <c>INSTREAM</c> taraması: komut <c>zINSTREAM\0</c>, içerik 4 baytlık big-endian uzunluk önekli parçalar, sıfır uzunlukla
/// biter; yanıt <c>\0</c> ile sonlanır. Her tarama ayrı bağlantıdır.
/// </summary>
internal sealed class ClamAvScanner(IOptions<FileStorageOptions> options, ILogger<ClamAvScanner> logger) : IFileScanner
{
    private const int ChunkSize = 64 * 1024;
    private const int MaxReplyBytes = 1024;
    private const int MaxSignatureLength = 200;
    private const string ReplyPrefix = "stream: ";
    private const string FoundSuffix = " FOUND";

    public async Task<FileScanResult> ScanAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        FileScanOptions scan = options.Value.Scan;
        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(scan.TimeoutSeconds));
        try
        {
            using TcpClient client = new();
            await client.ConnectAsync(scan.Host!, scan.Port, timeout.Token);
            NetworkStream stream = client.GetStream();
            bool interrupted = false;
            try
            {
                await SendAsync(stream, content, timeout.Token);
            }
            catch (IOException exception)
            {
                interrupted = true;
                // clamd sınırı aşan akışta yanıt yazıp bağlantıyı kapatır (StreamMaxLength); neden yanıttan okunur.
                logger.LogWarning(exception, "Tarayıcıya gönderim yarıda kesildi; clamd StreamMaxLength değeri Storage:MaxFileBytes'tan küçük olabilir.");
            }

            FileScanResult result = Parse(await ReadReplyAsync(stream, timeout.Token));

            // İçeriğin tamamı gitmediyse "temiz" yanıtı güvenilmez: yalnız bulgu kabul edilir.
            return interrupted && result.Verdict == FileScanVerdict.Clean
                ? new FileScanResult(FileScanVerdict.Unavailable, "gönderim yarıda kesildi")
                : result;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException)
        {
            return new FileScanResult(FileScanVerdict.Unavailable, exception is OperationCanceledException ? "zaman aşımı" : exception.Message);
        }
    }

    private static async Task SendAsync(NetworkStream stream, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        await stream.WriteAsync("zINSTREAM\0"u8.ToArray(), cancellationToken);
        byte[] length = new byte[4];
        for (int offset = 0; offset < content.Length; offset += ChunkSize)
        {
            int size = Math.Min(ChunkSize, content.Length - offset);
            BinaryPrimitives.WriteInt32BigEndian(length, size);
            await stream.WriteAsync(length, cancellationToken);
            await stream.WriteAsync(content.Slice(offset, size), cancellationToken);
        }

        BinaryPrimitives.WriteInt32BigEndian(length, 0);
        await stream.WriteAsync(length, cancellationToken);
    }

    /// <summary>Sonlandırıcıya kadar okur; sonlandırıcısız (yarım) yanıt <c>null</c>.</summary>
    private static async Task<string?> ReadReplyAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[MaxReplyBytes];
        int total = 0;
        while (total < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(total), cancellationToken);
            if (read == 0)
            {
                return null;
            }

            int end = Array.IndexOf(buffer, (byte)0, total, read);
            total += read;
            if (end >= 0)
            {
                return Encoding.UTF8.GetString(buffer, 0, end);
            }
        }

        return null;
    }

    private static FileScanResult Parse(string? reply)
    {
        if (reply == ReplyPrefix + "OK")
        {
            return new FileScanResult(FileScanVerdict.Clean);
        }

        if (reply is not null && reply.StartsWith(ReplyPrefix, StringComparison.Ordinal) && reply.EndsWith(FoundSuffix, StringComparison.Ordinal)
            && reply.Length > ReplyPrefix.Length + FoundSuffix.Length)
        {
            string signature = reply[ReplyPrefix.Length..^FoundSuffix.Length];
            return new FileScanResult(FileScanVerdict.Infected, signature[..Math.Min(signature.Length, MaxSignatureLength)]);
        }

        return new FileScanResult(FileScanVerdict.Unavailable, reply is null ? "yarım ya da boş yanıt" : $"tanınmayan yanıt: {reply}");
    }
}
