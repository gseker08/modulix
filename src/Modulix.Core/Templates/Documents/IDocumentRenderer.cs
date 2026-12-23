namespace Modulix.Core.Templates.Documents;

/// <summary>
/// Belge modelinden PDF üretir (ADR-0066 dilim d4). Dış adresten hiçbir şey indirmez. Sayfa sınırı aşılırsa ya da içerik sayfaya yerleşmezse
/// <see cref="TemplateValidationException"/> fırlatır.
/// </summary>
public interface IDocumentRenderer
{
    public const int MaxPages = 20;

    Task<byte[]> RenderAsync(DocumentRenderModel model, CancellationToken cancellationToken);
}

/// <summary>Çizim sırası zaman aşımında boşalmadı; uç nokta 503 döner.</summary>
public sealed class DocumentRendererBusyException : Exception;
