using Modulix.Core.Contracts.Records;

namespace Modulix.Core.Contracts.Notifications;

/// <summary>
/// Kullanıcının bir şablondan doldurup düzenlediği e-posta (ADR-0066 dilim d2). <paramref name="EntityKey"/> gönderimi yapan modülün kayıt
/// türüdür; şablon ya bu türe ait ya da genel olmalıdır.
/// </summary>
public sealed record ComposedEmailInput(Guid TemplateId, string EntityKey, string? Subject, string? BodyHtml, string? Language);

/// <summary>Gönderime hazır içerik: tek satır konu, temizlenmiş HTML gövde, düz metin karşılığı ve dili.</summary>
public sealed record ComposedEmail(string Subject, string BodyHtml, string TextBody, string Language);

/// <summary>
/// Modülün şablonla e-posta gönderirken kullandığı denetim kapısı: şablonu seçme izni ve görünürlüğü, durumu ve kayıt türü, düzenlenmiş konu ve
/// gövdenin güvenliği. Yeniden doldurma yapmaz, hiçbir şey yazmaz ve gövdeye imza eklemez; bağlantı ve alt bilgi çağıranındır.
/// </summary>
public interface IEmailComposer
{
    Task<RecordResult<ComposedEmail>> ComposeAsync(ComposedEmailInput input, CancellationToken cancellationToken);
}
