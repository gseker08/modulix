using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Pricing;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Pricing;
using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Quotes;

/// <summary>Teklife uygulanan ek ücretlerin dökümü: motor sonucu ve teklifin para birimi.</summary>
public sealed record QuoteSurchargePreview(string Currency, SurchargeResult Result);

/// <summary>
/// Teklifin ek ücret önizlemesi (ADR-0018 devamı, Dilim 2c ilk aşama). Salt okunurdur: hiçbir şey yazmaz, teklifin toplamlarını değiştirmez.
/// Görünürlük (izin ve veri kapsamı) kayıt boru hattında doğrulanır; özel alan değerleri alan seviyesi yetki uygulanmış kayıttan okunur, yani
/// kullanıcının göremediği alan bağlamda yoktur ve o alana bağlı kural "eksik değer" ile uygulanmaz.
/// </summary>
public interface IQuoteSurcharges
{
    Task<RecordResult<QuoteSurchargePreview>> PreviewAsync(Guid id, CancellationToken cancellationToken);
}

internal sealed class QuoteSurchargeService(IRecordPipeline pipeline, QuoteReader reader, ICurrentAccess access) : IQuoteSurcharges
{
    public async Task<RecordResult<QuoteSurchargePreview>> PreviewAsync(Guid id, CancellationToken cancellationToken)
    {
        var record = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.Quote, id), cancellationToken);
        if (!record.IsSuccess)
        {
            return RecordResult<QuoteSurchargePreview>.Fail(record.Error!);
        }

        var quote = await reader.QuoteAsync(id, cancellationToken);
        if (quote is null)
        {
            return RecordResult<QuoteSurchargePreview>.Fail(RecordErrorCode.NotFound, CrmMessages.Quote.NotFound);
        }

        var lines = await reader.LinesAsync(id, cancellationToken);
        var rules = await reader.ActiveSurchargeRulesAsync(quote.Currency, cancellationToken);
        var context = QuoteSurchargeContextBuilder.Build(quote.Currency, lines, record.Value!.Values[RecordFields.Custom] as JsonObject);

        try
        {
            // Satır üretimiyle aynı değerlendirme: vergi oranı olmayan kural ve kalemsiz teklif orada da uygulanmaz.
            var result = QuoteSurchargeGenerator.Evaluate(rules, context, lines.Any(l => l.Included && l.SourceRuleId is null));
            var names = await ProductNamesAsync(QuoteSurchargeReasons.ProductSlugs(result), lines, cancellationToken);
            return RecordResult<QuoteSurchargePreview>.Ok(new QuoteSurchargePreview(quote.Currency, QuoteSurchargeReasons.WithProductNames(result, lines, names)));
        }
        catch (PricingException ex)
        {
            // Kayıtta doğrulanan kural bozulamaz; yine de bozuk bir kayıt tüm teklifleri 500'e düşürmesin.
            return RecordResult<QuoteSurchargePreview>.Fail(RecordErrorCode.ValidationFailed, ex.Message);
        }
    }

    /// <summary>
    /// Anahtardaki ürün kodlarının adları. Tekliftekiler kalemden okunur; teklifte olmayan ürünün adı yalnızca ürün kataloğunu görebilen kullanıcıya yazılır.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, string>> ProductNamesAsync(IReadOnlyCollection<string> slugs, IReadOnlyCollection<QuoteLine> lines, CancellationToken cancellationToken)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        if (slugs.Count == 0)
        {
            return names;
        }

        foreach (QuoteLine line in lines)
        {
            names.TryAdd(QuoteSurchargeContextBuilder.Slug(line.ProductCode), line.Name);
        }

        if (slugs.All(names.ContainsKey) || !await access.HasPermissionAsync(CrmModule.Permissions.ProductsRead, cancellationToken))
        {
            return names;
        }

        foreach (string slug in slugs.Where(s => !names.ContainsKey(s)))
        {
            if (await reader.ProductNameBySlugAsync(slug, cancellationToken) is { } name)
            {
                names[slug] = name;
            }
        }

        return names;
    }
}
