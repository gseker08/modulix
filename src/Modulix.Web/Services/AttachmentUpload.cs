using Microsoft.AspNetCore.Components.Forms;
using Modulix.Shared.Files;

namespace Modulix.Web.Services;

/// <summary>Kayda dosya yüklemenin ortak adımları (AttachmentPanel ve NotesPanel; ADR-0040). Tür, boyut ve yetki kuralı sunucudadır.</summary>
public static class AttachmentUpload
{
    public const long MaxBytes = 10 * 1024 * 1024;

    public const string Accept = ".pdf,.png,.jpg,.jpeg,.gif,.doc,.docx,.xls,.xlsx,.txt";

    /// <summary>Seçilen dosyanın içeriğini belleğe alır; boyut <see cref="MaxBytes"/> altında olduğu çağıranda denetlenir.</summary>
    public static async Task<byte[]> ReadAsync(IBrowserFile file)
    {
        using MemoryStream buffer = new();
        await using (Stream stream = file.OpenReadStream(MaxBytes))
        {
            await stream.CopyToAsync(buffer);
        }

        return buffer.ToArray();
    }

    public static async Task<ApiResult<StoredFileDto>> PostAsync(ApiClient api, string entityKey, Guid recordId, string fileName, byte[] bytes)
    {
        using MultipartFormDataContent content = new()
        {
            { new StringContent(entityKey), "entityKey" },
            { new StringContent(recordId.ToString()), "recordId" },
            { new ByteArrayContent(bytes), "file", fileName },
        };
        return await api.PostFormAsync<StoredFileDto>("/api/files", content);
    }
}
