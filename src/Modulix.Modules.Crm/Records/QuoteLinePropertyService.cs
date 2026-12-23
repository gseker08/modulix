using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Teklif satırının ürün ailesi özellik değerleri: ürünün ailesinden etkin özellik kümesini çözer, satır kaydında gelen değerleri
/// doğrulayıp yazar, revizyon/çoğaltmada kopyalar ve okur. Değerler satırda anlık kopya (ad, tür, seçenek etiketi) olarak durur.
/// Yazma çağıran kayıt işleminin parçasıdır (kaydı kayıt boru hattı yapar); bu sınıf kaydetme çağırmaz.
/// </summary>
internal sealed class QuoteLinePropertyService(IModuleData data)
{
    /// <summary>Ürünün ailesinde satırda sorulacak (aktif ve gizli olmayan) etkin özellikler; ürün yoksa ya da ailesizse boş liste.</summary>
    public async Task<IReadOnlyList<EffectiveFamilyProperty>> EffectiveForProductAsync(Guid productId, CancellationToken cancellationToken)
    {
        Guid? familyId = await data.Set<Product>().AsNoTracking().Where(p => p.Id == productId).Select(p => p.CategoryId).SingleOrDefaultAsync(cancellationToken);
        if (familyId is not { } id)
        {
            return [];
        }

        List<FamilyNode> nodes = await FamilyLoader.LoadNodesAsync(data, cancellationToken);
        if (nodes.All(n => n.Id != id))
        {
            return [];
        }

        List<FamilyPropertyRow> properties = await FamilyLoader.LoadPropertiesAsync(data, cancellationToken);
        List<FamilyPropertyOverrideRow> overrides = await FamilyLoader.LoadOverridesAsync(data, cancellationToken);
        List<FamilyPropertyOptionRow> options = await data.Set<ProductFamilyPropertyOption>().AsNoTracking()
            .Select(o => new FamilyPropertyOptionRow(o.Id, o.PropertyId, o.Key, o.Label, o.SortOrder, o.IsActive))
            .ToListAsync(cancellationToken);

        return FamilyPropertyResolver.Effective(id, nodes, properties, overrides, options)
            .Where(e => e.IsActive && !e.IsHidden)
            .Select(e => e with { Options = e.Options.Where(o => o.IsActive).ToList() })
            .ToList();
    }

    /// <summary>Form için özellik tanımları (seçenekleri yalnız aktif).</summary>
    public async Task<IReadOnlyList<QuoteLinePropertyDefinitionDto>> DefinitionsAsync(Guid productId, CancellationToken cancellationToken)
    {
        IReadOnlyList<EffectiveFamilyProperty> effective = await EffectiveForProductAsync(productId, cancellationToken);
        return effective
            .Select(e => new QuoteLinePropertyDefinitionDto(
                e.Key, e.Name, e.DataType, e.DefaultValue, e.IsRequired, e.MinValue, e.MaxValue, e.MaxLength, e.SortOrder,
                e.Options.OrderBy(o => o.SortOrder).ThenBy(o => o.Label).Select(o => new QuoteLinePropertyOptionDto(o.Key, o.Label)).ToList()))
            .ToList();
    }

    /// <summary>
    /// Satır kaydında özellik değerlerini işler. <paramref name="pending"/> null ise gövdede <c>properties</c> yoktur: ürün değişmediyse
    /// değerler aynen kalır; yeni satırda ya da ürün değişince varsayılanlar yazılır. Doluysa tam kümedir (eksik anahtar = boş).
    /// Ürün değişince eski değerler silinir. Hata alanı <c>properties.&lt;anahtar&gt;</c> (genel durumda <c>properties</c>).
    /// </summary>
    public async Task ApplyAsync(QuoteLine line, JsonArray? pending, bool productChanged, bool isNew, CancellationToken cancellationToken)
    {
        bool derived = line.SourceRuleId is not null || line.ProductId is null;
        if (pending is null && !isNew && !productChanged)
        {
            return;
        }

        List<QuoteLinePropertyInputRow>? inputs = null;
        if (pending is not null)
        {
            inputs = ParseInputs(pending);
        }

        IReadOnlyList<EffectiveFamilyProperty> effective = derived || line.ProductId is not { } productId
            ? []
            : await EffectiveForProductAsync(productId, cancellationToken);

        if (inputs is { Count: > 0 } && effective.Count == 0)
        {
            throw new RecordValidationException([new RecordFieldError("properties", CrmMessages.Quote.LinePropertiesNotAllowed)]);
        }

        if (!isNew)
        {
            List<QuoteLinePropertyValue> existing = await data.Set<QuoteLinePropertyValue>().Where(v => v.QuoteLineId == line.Id).ToListAsync(cancellationToken);
            if (existing.Count > 0)
            {
                data.Set<QuoteLinePropertyValue>().RemoveRange(existing);
            }
        }

        if (effective.Count == 0)
        {
            line.PropertySummary = null;
            return;
        }

        Dictionary<string, string?> supplied = inputs?.ToDictionary(i => i.Key, i => i.Value, StringComparer.Ordinal)
            ?? new Dictionary<string, string?>(StringComparer.Ordinal);
        List<RecordFieldError> errors = [];
        foreach (QuoteLinePropertyInputRow input in inputs ?? [])
        {
            if (effective.All(e => e.Key != input.Key))
            {
                errors.Add(new RecordFieldError($"properties.{input.Key}", CrmMessages.Quote.LinePropertyUnknown));
            }
        }

        List<QuoteLinePropertyValue> values = [];
        foreach (EffectiveFamilyProperty property in effective)
        {
            // properties verilmediyse varsayılan; verildiyse tam küme: eksik anahtar boştur.
            string? raw = inputs is null ? property.DefaultValue : supplied.GetValueOrDefault(property.Key);
            string text = raw?.Trim() ?? string.Empty;
            string field = $"properties.{property.Key}";
            if (text.Length == 0)
            {
                if (property.IsRequired)
                {
                    errors.Add(new RecordFieldError(field, CrmMessages.Quote.LinePropertyRequired));
                }

                continue;
            }

            HashSet<string> optionKeys = property.Options.Select(o => o.Key).ToHashSet(StringComparer.Ordinal);
            if (FamilyPropertyResolver.ValidateValue(property.DataType, text, property.MinValue, property.MaxValue, property.MaxLength, optionKeys) is { } valueError)
            {
                errors.Add(new RecordFieldError(field, FamilyStoreSupport.ValueMessage(valueError)));
                continue;
            }

            string normalized = FamilyPropertyResolver.Normalize(property.DataType, text);
            string? label = property.DataType == FamilyPropertyRules.Choice
                ? property.Options.FirstOrDefault(o => o.Key == normalized)?.Label
                : null;
            values.Add(new QuoteLinePropertyValue
            {
                QuoteLineId = line.Id,
                PropertyKey = property.Key,
                PropertyName = property.Name,
                DataType = property.DataType,
                Value = normalized,
                OptionLabel = label,
            });
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }

        data.Set<QuoteLinePropertyValue>().AddRange(values);

        // Yeni değerler henüz kaydedilmediği için özet sorgudan değil bellekteki kümeden üretilir.
        line.PropertySummary = Summarize(values);
    }

    /// <summary>Satır kimliğine göre özellik özeti; değeri olmayan satır sözlükte yoktur.</summary>
    public async Task<IReadOnlyDictionary<Guid, string>> SummariesAsync(IReadOnlyList<Guid> lineIds, CancellationToken cancellationToken)
    {
        if (lineIds.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        List<QuoteLinePropertyValue> values = await data.Set<QuoteLinePropertyValue>().AsNoTracking()
            .Where(v => lineIds.Contains(v.QuoteLineId)).ToListAsync(cancellationToken);
        return values.GroupBy(v => v.QuoteLineId).ToDictionary(g => g.Key, g => Summarize(g)!);
    }

    // "Ad: değer; Ad2: değer2", özellik anahtarı sırasıyla; seçimde seçenek etiketi yazılır.
    private static string? Summarize(IEnumerable<QuoteLinePropertyValue> values)
    {
        string summary = string.Join("; ", values
            .OrderBy(v => v.PropertyKey, StringComparer.Ordinal)
            .Select(v => $"{v.PropertyName}: {v.OptionLabel ?? v.Value}"));
        return summary.Length == 0 ? null : summary;
    }

    /// <summary>Kaynak satırların değerlerini yeni satırlara kopyalar (revizyon/çoğaltma); eşleme kaynak satır kimliği → yeni satır kimliği.</summary>
    public async Task CopyAsync(IReadOnlyDictionary<Guid, Guid> lineMap, CancellationToken cancellationToken)
    {
        if (lineMap.Count == 0)
        {
            return;
        }

        List<Guid> sourceIds = lineMap.Keys.ToList();
        List<QuoteLinePropertyValue> source = await data.Set<QuoteLinePropertyValue>().AsNoTracking()
            .Where(v => sourceIds.Contains(v.QuoteLineId)).ToListAsync(cancellationToken);
        foreach (QuoteLinePropertyValue v in source)
        {
            data.Set<QuoteLinePropertyValue>().Add(new QuoteLinePropertyValue
            {
                QuoteLineId = lineMap[v.QuoteLineId],
                PropertyKey = v.PropertyKey,
                PropertyName = v.PropertyName,
                DataType = v.DataType,
                Value = v.Value,
                OptionLabel = v.OptionLabel,
            });
        }
    }

    /// <summary>Teklifin satırlarındaki özellik değerleri (satır sırası, sonra özellik anahtarı).</summary>
    public async Task<IReadOnlyList<QuoteLinePropertyValueDto>> ListForQuoteAsync(Guid quoteId, CancellationToken cancellationToken)
    {
        var rows = await (
            from v in data.Set<QuoteLinePropertyValue>().AsNoTracking()
            join l in data.Set<QuoteLine>().AsNoTracking() on v.QuoteLineId equals l.Id
            where l.QuoteId == quoteId
            orderby l.Position, l.CreatedAt, v.PropertyKey
            select new { v.QuoteLineId, v.PropertyKey, v.PropertyName, v.DataType, v.Value, v.OptionLabel })
            .ToListAsync(cancellationToken);
        return rows.Select(r => new QuoteLinePropertyValueDto(r.QuoteLineId, r.PropertyKey, r.PropertyName, r.DataType, r.Value, r.OptionLabel)).ToList();
    }

    // Gövde biçimi: [{ "key": "...", "value": "..." }]; öğe nesne olmalı, anahtar dolu ve tekrarsız olmalı.
    private static List<QuoteLinePropertyInputRow> ParseInputs(JsonArray array)
    {
        List<QuoteLinePropertyInputRow> rows = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (JsonNode? item in array)
        {
            if (item is not JsonObject obj
                || obj["key"] is not JsonValue keyNode || keyNode.GetValueKind() != JsonValueKind.String
                || keyNode.GetValue<string>().Trim() is not { Length: > 0 } key
                || !seen.Add(key))
            {
                throw new RecordValidationException([new RecordFieldError("properties", CrmMessages.Quote.LinePropertiesInvalid)]);
            }

            string? value = obj["value"] switch
            {
                null => null,
                JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>(),
                JsonValue v when v.GetValueKind() == JsonValueKind.Number => v.ToJsonString(),
                JsonValue v when v.GetValueKind() == JsonValueKind.True => "true",
                JsonValue v when v.GetValueKind() == JsonValueKind.False => "false",
                _ => throw new RecordValidationException([new RecordFieldError($"properties.{key}", CrmMessages.Quote.LinePropertiesInvalid)]),
            };
            rows.Add(new QuoteLinePropertyInputRow(key, value));
        }

        return rows;
    }

    private sealed record QuoteLinePropertyInputRow(string Key, string? Value);
}
