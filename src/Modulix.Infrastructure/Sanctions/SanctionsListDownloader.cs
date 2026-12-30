using Modulix.Core.Sanctions;

namespace Modulix.Infrastructure.Sanctions;

/// <summary>
/// Liste dosyasını indirir. İstemci fabrikadan alınmaz: fabrika istek adresini günlüğe yazar, AB adresi ise erişim belirteci taşır.
/// Boyut sınırını aşan yanıt reddedilir.
/// </summary>
internal sealed class SanctionsListDownloader(HttpClient client) : ISanctionsListDownloader
{
    private const int MaxBytes = 256 * 1024 * 1024;

    public async Task<byte[]> DownloadAsync(string url, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > MaxBytes)
        {
            throw new InvalidDataException("Liste dosyası boyut sınırını aşıyor.");
        }

        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using MemoryStream buffer = new();
        byte[] chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxBytes)
            {
                throw new InvalidDataException("Liste dosyası boyut sınırını aşıyor.");
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }
}
