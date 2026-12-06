using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Logistics.Domain;
using Modulix.Shared.Logistics;

namespace Modulix.Modules.Logistics.Records;

/// <summary>
/// Güzergâh tarifeleri (ADR-0038, dilim 3). Güzergâh yalnızca oluştururken seçilir; türü (satış/maliyet) güzergâhın rolünden gelir. Tutar sıfırdan büyük,
/// en çok iki ondalıklıdır; para birimi büyük harfli üç harftir; birim <see cref="LaneRateUnits.All"/> içindendir. Bitiş başlangıçtan önce olamaz. Aynı
/// güzergâhın <b>etkin</b> tarifelerinin aralıkları kesişemez (oluşturma, güncelleme ve pasiften etkine almada denetlenir). Eşzamanlı iki yazıcı için
/// etkin yazımda üst güzergâhın sürümü artırılır: ikinci yazıcı eşzamanlılık hatası (409) alır; filtreli benzersiz indeks yalnız aynı başlangıcı yakalar.
/// Tarife düzeltme için silinebilir. Tutar ve para birimi hassas alandır (navlun izni).
/// </summary>
internal sealed partial class LaneRateRecordStore(LogisticsStoreContext context) : LogisticsRecordStore<LaneRate>(context)
{
    public override string EntityKey => LogisticsModule.Entities.LaneRate;

    protected override string ReadPermission => LogisticsModule.Permissions.RatesRead;

    protected override string WritePermission => LogisticsModule.Permissions.RatesWrite;

    protected override IReadOnlyList<RecordField<LaneRate>> Fields { get; } =
    [
        Field.Reference<LaneRate, Lane>("laneId", LogisticsMessages.LaneRate.LaneNotFound, r => r.LaneId, (r, v) => r.LaneId = v!.Value, required: true, createOnly: true),
        Field.Date<LaneRate>("validFrom", r => r.ValidFrom, (r, v) => r.ValidFrom = v!.Value, required: true),
        Field.Date<LaneRate>("validTo", r => r.ValidTo, (r, v) => r.ValidTo = v),
        Field.Text<LaneRate>("currency", LogisticsEntity.CurrencyLength, r => r.Currency, (r, v) => r.Currency = v ?? string.Empty, required: true, upperCase: true),
        Field.Decimal<LaneRate>("amount", r => r.Amount, (r, v) => r.Amount = v ?? 0m, 2, 0m, LaneRateRules.MaxAmount, required: true),
        Field.Choice<LaneRate>("unit", LaneRateUnits.All, r => r.Unit, (r, v) => r.Unit = v),
        Field.Flag<LaneRate>("isActive", r => r.IsActive, (r, v) => r.IsActive = v),
        Field.Text<LaneRate>("notes", LaneRate.NotesMaxLength, r => r.Notes, (r, v) => r.Notes = v),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<LaneRate>> Filters { get; } = new Dictionary<string, RecordFilter<LaneRate>>
    {
        ["laneId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(r => r.LaneId == id) : null,
        ["isActive"] = (q, v) => bool.TryParse(v, out var flag) ? q.Where(r => r.IsActive == flag) : null,
        ["validOn"] = (q, v) => FilterValue.Day(v) is { } day
            ? q.Where(r => r.IsActive && r.ValidFrom <= day && (r.ValidTo == null || r.ValidTo >= day))
            : null,
    };

    // Varsayılan: en yeni başlangıç üstte.
    protected override IOrderedQueryable<LaneRate> Order(IQueryable<LaneRate> source) => source.OrderByDescending(r => r.ValidFrom);

    // Tutara göre sıralama yoktur: hassas alana göre sıralama değeri sızdırır.
    protected override IReadOnlyCollection<string>? SortKeys { get; } = WithDescending("validFrom", "validTo", "createdAt");

    protected override IOrderedQueryable<LaneRate> Order(IQueryable<LaneRate> source, string? sort)
    {
        var desc = sort?.StartsWith('-') == true;
        return sort?.TrimStart('-') switch
        {
            "validFrom" => By(source, r => r.ValidFrom, desc),
            "validTo" => ByNullsLast(source, r => r.ValidTo, desc),
            "createdAt" => By(source, r => r.CreatedAt, desc),
            _ => Order(source),
        };
    }

    // Yalnız nota göre aranır (tutar ve para birimi hassastır; arama değeri sızdırmamalı).
    protected override IQueryable<LaneRate> Search(IQueryable<LaneRate> source, string term) =>
        source.Where(r => r.Notes != null && r.Notes.Contains(term));

    protected override async Task AppliedAsync(LaneRate entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        var errors = new List<RecordFieldError>();

        if (!CurrencyPattern().IsMatch(entity.Currency))
        {
            errors.Add(new RecordFieldError("currency", LogisticsMessages.Carrier.CurrencyFormat));
        }

        if (!LaneRateRules.IsValidAmount(entity.Amount))
        {
            errors.Add(new RecordFieldError("amount", LogisticsMessages.LaneRate.AmountInvalid));
        }

        if (!LaneRateUnits.All.Contains(entity.Unit))
        {
            errors.Add(new RecordFieldError("unit", ServerMessages.Validation.Required));
        }

        if (entity.ValidTo is { } end && end < entity.ValidFrom)
        {
            errors.Add(new RecordFieldError("validTo", LogisticsMessages.Carrier.ValidToBeforeFrom));
        }

        // Yarış koruması: üst güzergâh çakışma sorgusundan ÖNCE okunur ve kayıt sonunda sürümü artırılır. Sıra önemlidir:
        // güzergâh sorgudan sonra okunursa, arada tamamlanan eşzamanlı yazımın hem tarifesi görülmez hem de yeni sürümü okunur
        // ve iki çakışan tarife birlikte kaydedilir. Önce okununca ya öteki yazımın tarifesi sorguda görülür (422) ya da
        // güzergâhın sürümü kayıt anında değişmiş olur (DbUpdateConcurrencyException, 409).
        Lane? lane = entity.IsActive
            ? await Context.Data.Set<Lane>().SingleOrDefaultAsync(l => l.Id == entity.LaneId, cancellationToken)
            : null;

        // Etkin tarifelerin aralıkları aynı güzergâhta kesişemez (boş bitiş = süresiz; para birimi ve birim farkı çakışmayı kaldırmaz).
        if (entity.IsActive && errors.Count == 0)
        {
            var from = entity.ValidFrom;
            var to = entity.ValidTo;
            var overlapping = await Context.Data.Set<LaneRate>().AsNoTracking()
                .Where(r => r.LaneId == entity.LaneId && r.Id != entity.Id && r.IsActive
                    && (to == null || r.ValidFrom <= to) && (r.ValidTo == null || r.ValidTo >= from))
                .OrderBy(r => r.ValidFrom)
                .Select(r => new { r.ValidFrom, r.ValidTo })
                .FirstOrDefaultAsync(cancellationToken);
            if (overlapping is not null)
            {
                string start = overlapping.ValidFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                errors.Add(new RecordFieldError("validFrom", overlapping.ValidTo is { } overlapEnd
                    ? LogisticsMessages.LaneRate.Overlap(start, overlapEnd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                    : LogisticsMessages.LaneRate.OverlapOpen(start)));
            }
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }

        // Touch yalnız güzergâhın UpdatedAt/Version'ını değiştirir; denetim ve olay kaydını boru hattı kayıt verisinden yazar, güzergâha olay yazılmaz.
        lane?.Touch();
    }

    [GeneratedRegex("^[A-Z]{3}$")]
    private static partial Regex CurrencyPattern();
}
