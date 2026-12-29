using System.Linq.Expressions;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Pricing;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Pricing;
using Modulix.Modules.Crm.Quotes;

namespace Modulix.Modules.Crm.Records;

/// <summary>Tarihçe satırı yazımı (kayıtla aynı işlemde). Tarihçe eklenir, değiştirilmez.</summary>
internal static class QuoteHistory
{
    public static void Add(CrmStoreContext context, Quote quote, string kind, string? from, string? to, string? reason) =>
        context.Data.Set<QuoteEvent>().Add(new QuoteEvent
        {
            QuoteId = quote.Id,
            Kind = kind,
            ActorId = context.CurrentUserId,
            FromStatus = from,
            ToStatus = to,
            Reason = reason,
        });
}

/// <summary>
/// Teklif başlığı kayıt deposu (ADR-0019). Alan düzenlemesi <c>crm.quotes.write</c> ile yalnızca taslakta yapılır; durum, onay,
/// gönderim ve toplam alanları iş akışı kapısı (<see cref="QuoteWorkflowGate"/>) açıkken yazılır. Toplamlar her zaman sunucuda
/// <see cref="QuoteCalculator"/> ile hesaplanır; istemci tutarı yok sayılır. Ticari alan değişikliği önceki onayı geçersiz kılar.
/// </summary>
internal sealed class QuoteRecordStore(CrmStoreContext context, QuoteWorkflowGate gate) : CrmRecordStore<Quote>(context), IRecordStore
{
    private static readonly string[] CommercialFields =
    [
        "companyId", "contactId", "currency", "priceListId", "priceIncludesTax", "documentDiscountKind", "documentDiscountValue", "validUntil",
        "paymentTerms", "deliveryTerms", "commercialTerms", "title", "description", "reportingCurrency", "exchangeRate", "exchangeRateDate",
        "discountPolicyIds",
    ];

    private bool creating;
    private Quote? copySource;
    private string? copyMode;

    public override string EntityKey => CrmModule.Entities.Quote;

    protected override string ReadPermission => CrmModule.Permissions.QuotesRead;

    protected override string WritePermission => CrmModule.Permissions.QuotesWrite;

    protected override bool GateOpen => gate.IsOpen;

    /// <summary>Kapı açıkken güncelleme eylemin izniyle yapılır (ör. onaylayan yazma iznine sahip olmak zorunda değildir).</summary>
    IReadOnlyList<string>? IRecordStore.AnyPermissionFor(RecordOperation operation) =>
        operation == RecordOperation.Update && gate.Permissions is { } permissions ? permissions : null;

    private static readonly string[] DiscountKinds = ["None", "Percent", "Amount"];

    protected override IReadOnlyList<RecordField<Quote>> Fields { get; } =
    [
        Field.Text<Quote>("quoteNumber", Quote.NumberMaxLength, q => q.QuoteNumber, (q, v) => q.QuoteNumber = v!).AsSystem(),
        Field.Id<Quote>("familyId", q => q.FamilyId == Guid.Empty ? null : q.FamilyId, (_, _) => { }).AsSystem(),
        Field.Count<Quote>("revisionNo", q => q.RevisionNo, (q, v) => q.RevisionNo = v).AsSystem(),
        Field.CreateOnlyId<Quote>("revisionOfId", _ => null),
        Field.CreateOnlyId<Quote>("duplicateOfId", _ => null),
        Field.Text<Quote>("title", Quote.TitleMaxLength, q => q.Title, (q, v) => q.Title = v!, required: true),
        Field.Text<Quote>("description", Quote.TextMaxLength, q => q.Description, (q, v) => q.Description = v),
        Field.Reference<Quote, Company>("companyId", "Firma bulunamadı.", q => q.CompanyId, (q, v) => q.CompanyId = v!.Value, required: true),
        Field.Reference<Quote, Contact>("contactId", "Kişi bulunamadı.", q => q.ContactId, (q, v) => q.ContactId = v),
        Field.Reference<Quote, Opportunity>("opportunityId", CrmMessages.Opportunity.NotFound, q => q.OpportunityId, (q, v) => q.OpportunityId = v),
        Field.Reference<Quote, PriceList>("priceListId", "Fiyat listesi bulunamadı.", q => q.PriceListId, (q, v) => q.PriceListId = v),
        Field.Owner<Quote>(OwnerField, q => q.OwnerId, (q, v) => q.OwnerId = v),
        Field.Text<Quote>("status", Quote.StatusMaxLength, q => q.Status, (q, v) => q.Status = v!).AsSystem(),
        Field.Text<Quote>("approvalStatus", Quote.StatusMaxLength, q => q.ApprovalStatus, (q, v) => q.ApprovalStatus = v!).AsSystem(),
        Field.Text<Quote>("deliveryStatus", Quote.StatusMaxLength, q => q.DeliveryStatus, (q, v) => q.DeliveryStatus = v!).AsSystem(),
        Field.Text<Quote>("statusReason", Quote.ReasonMaxLength, q => q.StatusReason, (q, v) => q.StatusReason = v).AsSystem(),
        Field.Date<Quote>("issueDate", q => q.IssueDate == default ? null : q.IssueDate, (q, v) => { if (v is { } d) { q.IssueDate = d; } }),
        Field.Time<Quote>("validUntil", q => q.ValidUntil, (q, v) => q.ValidUntil = v),
        Field.Currency<Quote>("currency", q => q.Currency, (q, v) => q.Currency = v),
        Field.OptionalCurrency<Quote>("reportingCurrency", q => q.ReportingCurrency, (q, v) => q.ReportingCurrency = v),
        Field.Decimal<Quote>("exchangeRate", q => q.ExchangeRate, (q, v) => q.ExchangeRate = v),
        Field.Date<Quote>("exchangeRateDate", q => q.ExchangeRateDate, (q, v) => q.ExchangeRateDate = v),
        Field.Flag<Quote>("priceIncludesTax", q => q.PriceIncludesTax, (q, v) => q.PriceIncludesTax = v),
        Field.Choice<Quote>("documentDiscountKind", DiscountKinds, q => q.DocumentDiscountKind, (q, v) => q.DocumentDiscountKind = v),
        Field.Money<Quote>("documentDiscountValue", q => q.DocumentDiscountValue, (q, v) => q.DocumentDiscountValue = v ?? 0m),
        Field.Text<Quote>("paymentTerms", Quote.TextMaxLength, q => q.PaymentTerms, (q, v) => q.PaymentTerms = v),
        Field.Text<Quote>("deliveryTerms", Quote.TextMaxLength, q => q.DeliveryTerms, (q, v) => q.DeliveryTerms = v),
        Field.Text<Quote>("commercialTerms", Quote.TextMaxLength, q => q.CommercialTerms, (q, v) => q.CommercialTerms = v),
        Field.Text<Quote>("internalNotes", Quote.TextMaxLength, q => q.InternalNotes, (q, v) => q.InternalNotes = v),
        Field.PendingJsonArray<Quote>("discountPolicyIds", (q, v) => q.PendingDiscountPolicyIds = v, CrmMessages.Quote.DiscountPoliciesInvalid),
        QuotePolicyDiscount.PoliciesField("discountPolicies"),
        Field.Money<Quote>("policyDiscountTotal", q => q.PolicyDiscountTotal, (q, v) => q.PolicyDiscountTotal = v ?? 0m).AsSystem(),
        Field.ReadOnlyFlag<Quote>("policyCapApplied", q => QuotePolicyDiscount.Read(q.DiscountPolicies).CapApplied),
        Field.Money<Quote>("policyAmountShortfall", q => QuotePolicyDiscount.Read(q.DiscountPolicies).AmountShortfall, (_, _) => { }).AsSystem(),
        Field.Money<Quote>("listTotal", q => q.ListTotal, (q, v) => q.ListTotal = v ?? 0m).AsSystem(),
        Field.Money<Quote>("discountTotal", q => q.DiscountTotal, (q, v) => q.DiscountTotal = v ?? 0m).AsSystem(),
        Field.Money<Quote>("netTotal", q => q.NetTotal, (q, v) => q.NetTotal = v ?? 0m).AsSystem(),
        Field.Money<Quote>("taxTotal", q => q.TaxTotal, (q, v) => q.TaxTotal = v ?? 0m).AsSystem(),
        Field.Money<Quote>("grossTotal", q => q.GrossTotal, (q, v) => q.GrossTotal = v ?? 0m).AsSystem(),
        Field.Rate<Quote>("discountPercent", q => q.DiscountPercent, (q, v) => q.DiscountPercent = v ?? 0m).AsSystem(),
        Field.Money<Quote>("optionalNet", q => q.OptionalNet, (q, v) => q.OptionalNet = v ?? 0m).AsSystem(),
        Field.Text<Quote>("recurringSummary", 2000, q => q.RecurringSummary, (q, v) => q.RecurringSummary = v).AsSystem(),
        Field.Time<Quote>("calculatedAt", q => q.CalculatedAt, (q, v) => q.CalculatedAt = v).AsSystem(),
        Field.Time<Quote>("presentedAt", q => q.PresentedAt, (q, v) => q.PresentedAt = v).AsSystem(),
        Field.Time<Quote>("decidedAt", q => q.DecidedAt, (q, v) => q.DecidedAt = v).AsSystem(),
        Field.Text<Quote>("customerNameSnapshot", 300, q => q.CustomerNameSnapshot, (q, v) => q.CustomerNameSnapshot = v).AsSystem(),
        Field.CodeNameList<Quote>("serviceScopeSnapshot", Quote.ServiceScopeSnapshotMaxLength, q => q.ServiceScopeSnapshot, (q, v) => q.ServiceScopeSnapshot = v).AsSystem(),
        Field.Id<Quote>("createdBy", q => q.CreatedBy, (q, v) => q.CreatedBy = v).AsSystem(),
        Field.Id<Quote>("updatedBy", q => q.UpdatedBy, (q, v) => q.UpdatedBy = v).AsSystem(),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<Quote>> Filters { get; } = new Dictionary<string, RecordFilter<Quote>>
    {
        ["companyId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(x => x.CompanyId == id) : null,
        ["contactId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(x => x.ContactId == id) : null,
        ["opportunityId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(x => x.OpportunityId == id) : null,
        ["familyId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(x => x.FamilyId == id) : null,
        // Müşteri zaman çizelgesinin sayfalama imleci (sınır hariç).
        ["createdBefore"] = (q, v, _) => FilterValue.Time(v) is { } time ? q.Where(x => x.CreatedAt < time) : null,
        [OwnerField] = (q, v, ctx) => FilterValue.User(v, ctx) is { } owner ? q.Where(x => x.OwnerId == owner) : null,
        ["number"] = (q, v, _) => v.Trim() is { Length: > 0 } number ? q.Where(x => x.QuoteNumber == number) : null,
        ["status"] = (q, v, _) => QuoteStatus.All.Contains(v) ? q.Where(x => x.Status == v) : null,
        ["approvalStatus"] = (q, v, _) => QuoteApprovalStatus.All.Contains(v) ? q.Where(x => x.ApprovalStatus == v) : null,
        ["deliveryStatus"] = (q, v, _) => QuoteDeliveryStatus.All.Contains(v) ? q.Where(x => x.DeliveryStatus == v) : null,
        ["currency"] = (q, v, _) => v.Trim().ToUpperInvariant() is { Length: Quote.CurrencyLength } code ? q.Where(x => x.Currency == code) : null,
        ["validFrom"] = (q, v, _) => FilterValue.Date(v) is { } d ? q.Where(x => x.ValidUntil >= new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)) : null,
        ["validTo"] = (q, v, _) => FilterValue.Date(v) is { } d
            ? q.Where(x => x.ValidUntil < new DateTimeOffset(d.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero))
            : null,
        // Rapor dönemleri (UTC gün sınırları): sunum ve karar tarihi.
        ["presentedFrom"] = (q, v, _) => FilterValue.Date(v) is { } d ? q.Where(x => x.PresentedAt >= new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)) : null,
        ["presentedTo"] = (q, v, _) => FilterValue.Date(v) is { } d
            ? q.Where(x => x.PresentedAt < new DateTimeOffset(d.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero))
            : null,
        ["decidedFrom"] = (q, v, _) => FilterValue.Date(v) is { } d ? q.Where(x => x.DecidedAt >= new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)) : null,
        ["decidedTo"] = (q, v, _) => FilterValue.Date(v) is { } d
            ? q.Where(x => x.DecidedAt < new DateTimeOffset(d.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero))
            : null,
        // Aile bazlı görünüm: her ailenin yalnızca son revizyonu (revizyonlar ayrı satış gibi görünmez).
        ["latestOnly"] = (q, v, ctx) => FilterValue.Bool(v) is true
            ? q.Where(x => x.RevisionNo == ctx.Data.Set<Quote>().Where(y => y.FamilyId == x.FamilyId).Max(y => y.RevisionNo))
            : null,
        // Süresi dolmuş ama hâlâ sunulmuş durumdaki teklifler (zamanlanmış iş henüz işlemediyse bile listede doğru görünür).
        ["expiredOpen"] = (q, v, _) => FilterValue.Bool(v) is true
            ? q.Where(x => x.Status == QuoteStatus.Presented && x.ValidUntil != null && x.ValidUntil <= DateTimeOffset.UtcNow)
            : null,
    };

    protected override IOrderedQueryable<Quote> Order(IQueryable<Quote> source) =>
        source.OrderByDescending(q => q.CreatedAt).ThenByDescending(q => q.RevisionNo);

    // Liste başlıklarına göre sıralama (sort=number, sort=-grossTotal ...). Varsayılan sıra "-createdAt"tir. Müşteri ve sorumlu adı bu tabloda
    // olmadığından (firma/üyelik tablolarında) onlara göre sıralama yoktur.
    protected override IReadOnlyCollection<string>? SortKeys { get; } =
    [
        "createdAt", "-createdAt", "number", "-number", "title", "-title", "status", "-status", "approvalStatus", "-approvalStatus",
        "grossTotal", "-grossTotal", "validUntil", "-validUntil", "issueDate", "-issueDate",
    ];

    protected override IOrderedQueryable<Quote> Order(IQueryable<Quote> source, string? sort) => sort switch
    {
        "createdAt" => source.OrderBy(q => q.CreatedAt).ThenBy(q => q.RevisionNo),
        "number" => source.OrderBy(q => q.QuoteNumber).ThenByDescending(q => q.RevisionNo),
        "-number" => source.OrderByDescending(q => q.QuoteNumber).ThenByDescending(q => q.RevisionNo),
        "title" => source.OrderBy(q => q.Title).ThenByDescending(q => q.RevisionNo),
        "-title" => source.OrderByDescending(q => q.Title).ThenByDescending(q => q.RevisionNo),
        "status" => source.OrderBy(q => q.Status).ThenByDescending(q => q.CreatedAt),
        "-status" => source.OrderByDescending(q => q.Status).ThenByDescending(q => q.CreatedAt),
        "approvalStatus" => source.OrderBy(q => q.ApprovalStatus).ThenByDescending(q => q.CreatedAt),
        "-approvalStatus" => source.OrderByDescending(q => q.ApprovalStatus).ThenByDescending(q => q.CreatedAt),
        "grossTotal" => source.OrderBy(q => q.GrossTotal).ThenByDescending(q => q.CreatedAt),
        "-grossTotal" => source.OrderByDescending(q => q.GrossTotal).ThenByDescending(q => q.CreatedAt),
        "validUntil" => source.OrderBy(q => q.ValidUntil == null).ThenBy(q => q.ValidUntil).ThenByDescending(q => q.CreatedAt),
        "-validUntil" => source.OrderBy(q => q.ValidUntil == null).ThenByDescending(q => q.ValidUntil).ThenByDescending(q => q.CreatedAt),
        "issueDate" => source.OrderBy(q => q.IssueDate).ThenByDescending(q => q.CreatedAt),
        "-issueDate" => source.OrderByDescending(q => q.IssueDate).ThenByDescending(q => q.CreatedAt),
        _ => Order(source),
    };

    protected override IQueryable<Quote> Search(IQueryable<Quote> source, string term) =>
        source.Where(q => q.Title.Contains(term) || q.QuoteNumber.Contains(term) || (q.Description != null && q.Description.Contains(term)));

    protected override async Task<(JsonObject Values, bool Linked)> PrepareNewAsync(Quote entity, JsonObject values, CancellationToken cancellationToken)
    {
        creating = true;
        var errors = new List<RecordFieldError>();
        var revisionOf = FieldNamed("revisionOfId").Parse(values["revisionOfId"]).Value as Guid?;
        var duplicateOf = FieldNamed("duplicateOfId").Parse(values["duplicateOfId"]).Value as Guid?;
        if (revisionOf is not null && duplicateOf is not null)
        {
            throw new RecordValidationException([new RecordFieldError("revisionOfId", CrmMessages.Quote.RevisionAndCopy)]);
        }

        if ((revisionOf ?? duplicateOf) is { } sourceId)
        {
            var name = revisionOf is not null ? "revisionOfId" : "duplicateOfId";
            if (await CanSeeAsync(sourceId, cancellationToken) is not { } source)
            {
                throw new RecordValidationException([new RecordFieldError(name, CrmMessages.Quote.NotFound)]);
            }

            if (revisionOf is not null)
            {
                var latest = await Context.Data.Set<Quote>().Where(q => q.FamilyId == source.FamilyId).MaxAsync(q => q.RevisionNo, cancellationToken);
                if (QuoteRevisionRules.CanRevise(source.Status) is { } blocked)
                {
                    errors.Add(new RecordFieldError(name, blocked));
                }
                else if (source.RevisionNo != latest)
                {
                    errors.Add(new RecordFieldError(name, CrmMessages.Quote.ReviseLatestOnly));
                }
                else if (await Context.Data.Set<Quote>().AnyAsync(q => q.FamilyId == source.FamilyId && q.Status == QuoteStatus.Draft, cancellationToken))
                {
                    errors.Add(new RecordFieldError(name, CrmMessages.Quote.DraftRevisionExists));
                }
                else
                {
                    entity.FamilyId = source.FamilyId;
                    entity.RevisionNo = latest + 1;
                    entity.QuoteNumber = source.QuoteNumber;
                }
            }

            copySource = source;
            copyMode = name;
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }

        // Fırsatlar bölümü kapalıyken teklifin fırsat bağı yok sayılır (yumuşak bağımlılık, ADR-0062): teklif fırsatsız çalışır.
        if (values.ContainsKey("opportunityId") && !await Context.IsFeatureOpenAsync(CrmModule.Features.Opportunities, cancellationToken))
        {
            values = (JsonObject)values.DeepClone();
            values.Remove("opportunityId");
        }

        return (values, false);
    }

    protected override void OnCreated(Quote entity)
    {
        if (entity.FamilyId == Guid.Empty)
        {
            entity.FamilyId = entity.Id;
            entity.RevisionNo = 1;
            numberPending = true;
        }

        if (entity.IssueDate == default)
        {
            entity.IssueDate = DateOnly.FromDateTime(DateTime.UtcNow);
        }

        entity.CreatedBy = Context.CurrentUserId;
        entity.UpdatedBy = Context.CurrentUserId;
        QuoteHistory.Add(Context, entity, copyMode == "revisionOfId" ? "Revised" : "Created", null, QuoteStatus.Draft, null);
    }

    // Yeni teklif ailesi numarasını ortak seriden alır (ADR-0049 dilim 3a); revizyon ailesinin numarasını taşır, seriden numara almaz.
    private bool numberPending;

    protected override async Task CreatedAsync(Quote entity, CancellationToken cancellationToken)
    {
        if (numberPending)
        {
            numberPending = false;
            entity.QuoteNumber = await Context.Numbers.NextAsync(CrmModule.QuoteNumberSeries, cancellationToken: cancellationToken);
        }
    }

    protected override async Task AppliedAsync(Quote entity, JsonObject values, CancellationToken cancellationToken)
    {
        var errors = new List<RecordFieldError>();
        var workflow = gate.IsOpen;
        var isNew = creating;
        creating = false;
        var original = isNew
            ? null
            : await Context.Data.Set<Quote>().AsNoTracking().Where(q => q.Id == entity.Id)
                .Select(q => new { q.Status, q.ApprovalStatus, q.DocumentDiscountKind, q.DocumentDiscountValue, q.CustomFields, q.Currency, q.ReportingCurrency, q.ExchangeRate, q.OpportunityId, q.CompanyId }).SingleOrDefaultAsync(cancellationToken);

        // Fırsatlar bölümü kapalıyken güncellemede de fırsat bağı değişmez (ADR-0062): gizli fırsata bağlanılamaz, mevcut bağ korunur.
        if (!isNew && original is not null && values.ContainsKey("opportunityId") && entity.OpportunityId != original.OpportunityId
            && !await Context.IsFeatureOpenAsync(CrmModule.Features.Opportunities, cancellationToken))
        {
            entity.OpportunityId = original.OpportunityId;
        }

        var commercialTouched = values.Any(kv => CommercialFields.Contains(kv.Key));

        // Sunulmuş ya da sonuçlanmış sürümün ticari içeriği yerinde değişmez; değişiklik için yeni revizyon açılır.
        if (!workflow && !isNew && entity.Status != QuoteStatus.Draft && values.Any(kv => !IsNonCommercial(kv.Key)))
        {
            throw new RecordValidationException([new RecordFieldError("status", CrmMessages.Quote.NotDraftLocked)]);
        }

        // Ticari işaretli ya da ek ücret kuralında kullanılan özel alan da sunulmuş teklifte yerinde değişmez (ADR-0019 kilit kararı, 2e).
        if (!workflow && !isNew && entity.Status != QuoteStatus.Draft && values.ContainsKey(RecordFields.Custom)
            && ChangedKeys(original?.CustomFields, entity.CustomFields).Overlaps(await Context.CommercialQuoteFieldsAsync(cancellationToken)))
        {
            throw new RecordValidationException([new RecordFieldError("status", CrmMessages.Quote.NotDraftLocked)]);
        }

        var policiesChanged = false;
        if (!workflow)
        {
            var revision = isNew && copySource is not null && copyMode == "revisionOfId";
            if (revision)
            {
                // Revizyon kaynağın kopyasını aynen taşır.
                entity.DiscountPolicies = copySource!.DiscountPolicies;
            }

            // Firma değiştiyse (taslakta ya da başka firmaya açılan revizyonda) yeni firmanın grubuna uymayan politikalar düşer.
            var previousCompany = revision ? copySource!.CompanyId : original?.CompanyId;
            var dropped = previousCompany is { } previous && previous != entity.CompanyId
                ? await DropForeignGroupPoliciesAsync(entity, cancellationToken)
                : false;

            // İstek seçim göndermediyse yeni teklife grubun kendiliğinden politikaları (çoğaltmada kaynağın uyanları da) eklenir.
            if (isNew && !revision && entity.PendingDiscountPolicyIds is null)
            {
                await AddDiscountPoliciesForNewAsync(entity, copySource, cancellationToken);
            }

            policiesChanged = await ApplyDiscountPoliciesAsync(entity, errors, cancellationToken) || dropped;

            if (values.ContainsKey("documentDiscountKind") || values.ContainsKey("documentDiscountValue"))
            {
                var wantsDiscount = entity.DocumentDiscountKind != "None" || entity.DocumentDiscountValue > 0m;
                var changed = original is null || original.DocumentDiscountKind != entity.DocumentDiscountKind || original.DocumentDiscountValue != entity.DocumentDiscountValue;
                if (wantsDiscount && changed && !await Context.Permissions.HasPermissionAsync(CrmModule.Permissions.QuotesDiscount, cancellationToken))
                {
                    errors.Add(new RecordFieldError("documentDiscountValue", CrmMessages.Quote.DiscountDenied));
                }
            }

            if (entity.DocumentDiscountKind == "None" && entity.DocumentDiscountValue != 0m)
            {
                entity.DocumentDiscountValue = 0m;
            }

            if (values.ContainsKey("companyId") || values.ContainsKey("contactId") || values.ContainsKey("opportunityId") || values.ContainsKey("priceListId") || values.ContainsKey("currency"))
            {
                await ValidateRelationsAsync(entity, errors, cancellationToken);
            }

            // Gösterge kuru (ADR-0049 dilim 5d devamı): gösterge para birimi verilip kur verilmemişse, ya da teklif/gösterge para birimi değişip istemci eski kuru olduğu gibi
            // geri göndermişse (kur artık başka çifte aittir), kur firmanın kur defterinden teklif tarihine göre alınır; bulunamazsa uydurulmaz, 422 döner.
            // İstemci açık bir kur gönderdiyse elle girilmiş sayılır ve korunur. Toplamlar bu kurdan etkilenmez; kur yalnızca gösterge ve rapordur.
            if (entity.ReportingCurrency is not null && entity.ReportingCurrency != entity.Currency && Context.ExchangeRates is { } rates)
            {
                var pairChanged = original is not null && (original.Currency != entity.Currency || original.ReportingCurrency != entity.ReportingCurrency);
                if (entity.ExchangeRate is null || (pairChanged && entity.ExchangeRate == original!.ExchangeRate))
                {
                    // Yeni teklifte teklif tarihi bu noktada henüz atanmamıştır (OnCreated sonra gelir); bugün alınır.
                    var quoteDay = entity.IssueDate == default ? DateOnly.FromDateTime(Context.Now.UtcDateTime) : entity.IssueDate;
                    var found = await rates.FindAsync(entity.Currency, entity.ReportingCurrency, quoteDay, cancellationToken);
                    if (found is null)
                    {
                        entity.ExchangeRate = null;
                        entity.ExchangeRateDate = null;
                        errors.Add(new RecordFieldError("reportingCurrency", CrmMessages.Quote.ExchangeRateNotFound));
                    }
                    else
                    {
                        entity.ExchangeRate = found.Rate;
                        entity.ExchangeRateDate = found.RateDate;
                    }
                }
            }

            if (errors.Count == 0 && (entity.ExchangeRate is null) != (entity.ExchangeRateDate is null || entity.ReportingCurrency is null))
            {
                errors.Add(new RecordFieldError("exchangeRate", CrmMessages.Quote.ExchangeRateTogether));
            }

            if (entity.ReportingCurrency is not null && entity.ReportingCurrency == entity.Currency)
            {
                errors.Add(new RecordFieldError("reportingCurrency", CrmMessages.Quote.ReportingCurrencyDifferent));
            }

            entity.UpdatedBy = Context.CurrentUserId;
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }

        if (workflow && !isNew && gate.EventKind is { } kind && original is not null)
        {
            QuoteHistory.Add(Context, entity, kind, original.Status, entity.Status, gate.Reason);
            if (gate.Effect is { } effect)
            {
                await effect(Context, entity, cancellationToken);
            }
        }

        // Ticari değişiklik bekleyen/verilmiş iç onayı geçersiz kılar; onay belirli içeriğe bağlıdır.
        if (!workflow && !isNew && commercialTouched && entity.ApprovalStatus is QuoteApprovalStatus.Pending or QuoteApprovalStatus.Approved)
        {
            QuoteHistory.Add(Context, entity, "ApprovalInvalidated", entity.Status, entity.Status, "Ticari içerik değişti.");
            entity.ApprovalStatus = QuoteApprovalStatus.NotRequired;
        }

        if (copySource is { } source)
        {
            var pending = await CopyLinesAsync(entity, source, duplicate: copyMode == "duplicateOfId", cancellationToken);
            copySource = null;
            await QuoteTotals.RecalculateAsync(Context.Data, entity, pending, null, "documentDiscountValue", cancellationToken);
        }
        else if (isNew || policiesChanged || values.ContainsKey("documentDiscountKind") || values.ContainsKey("documentDiscountValue") || values.ContainsKey("priceIncludesTax")
            || (entity.Status == QuoteStatus.Draft && (values.ContainsKey(RecordFields.Custom) || values.ContainsKey("currency"))))
        {
            await QuoteTotals.RecalculateAsync(Context.Data, entity, null, null, "documentDiscountValue", cancellationToken);
        }

        // Yeni sürüm sunulunca ailenin önceki sunulmuş sürümü geçersizleşir (ADR-0019 politika kararı).
        if (workflow && !isNew && entity.Status == QuoteStatus.Presented && original?.Status == QuoteStatus.Draft)
        {
            var previous = await Context.Data.Set<Quote>()
                .Where(q => q.FamilyId == entity.FamilyId && q.Id != entity.Id && q.Status == QuoteStatus.Presented)
                .ToListAsync(cancellationToken);
            foreach (Quote old in previous)
            {
                old.Status = QuoteStatus.Superseded;
                old.StatusReason = $"Revizyon {entity.RevisionNo} sunuldu.";
                old.Touch();
                QuoteHistory.Add(Context, old, "Superseded", QuoteStatus.Presented, QuoteStatus.Superseded, old.StatusReason);
            }
        }
    }

    // Yeni teklife (revizyon hariç) kendiliğinden politika ekler; çoğaltmada kaynağın politikaları da güncel tanımla yeniden seçilir.
    // Pasif, süresi dışı, para birimi ya da grubu uymayan, birleşemeyen ya da artık bulunmayan politika sessizce atlanır.
    private async Task AddDiscountPoliciesForNewAsync(Quote target, Quote? duplicateOf, CancellationToken cancellationToken)
    {
        var sourceIds = QuotePolicyDiscount.Read(duplicateOf?.DiscountPolicies).Items.Select(i => i.PolicyId).ToList();
        var group = await CompanyGroupAsync(target.CompanyId, cancellationToken);
        var found = await Context.Data.Set<DiscountPolicy>().AsNoTracking()
            .Where(d => sourceIds.Contains(d.Id) || (group != null && d.IsActive && d.AutoApply && d.CustomerGroup != null))
            .ToListAsync(cancellationToken);
        var usable = QuotePolicyDiscount.Eligible(
            found.Where(d => QuotePolicyDiscount.MatchesGroup(d.CustomerGroup, group)), DateOnly.FromDateTime(Context.Now.UtcDateTime), target.Currency);
        if (usable.Count == 0)
        {
            return;
        }

        var items = usable.Select(d => QuotePolicyDiscount.Copy(d) with { AutoApplied = !sourceIds.Contains(d.Id) }).ToList();
        target.DiscountPolicies = QuotePolicyDiscount.Write(new QuoteDiscountState(items));
        AddPolicyEvent(target, "DiscountPoliciesChanged", items.Where(i => !i.AutoApplied));
        AddPolicyEvent(target, "DiscountPoliciesAutoApplied", items.Where(i => i.AutoApplied));
    }

    private async Task<bool> DropForeignGroupPoliciesAsync(Quote entity, CancellationToken cancellationToken)
    {
        var state = QuotePolicyDiscount.Read(entity.DiscountPolicies);
        if (state.Items.All(i => string.IsNullOrEmpty(i.CustomerGroup)))
        {
            return false;
        }

        var group = await CompanyGroupAsync(entity.CompanyId, cancellationToken);
        var dropped = state.Items.Where(i => !QuotePolicyDiscount.MatchesGroup(i.CustomerGroup, group)).ToList();
        if (dropped.Count == 0)
        {
            return false;
        }

        var ids = dropped.Select(i => i.PolicyId).ToHashSet();
        entity.DiscountPolicies = QuotePolicyDiscount.Write(state with { Items = [.. state.Items.Where(i => !ids.Contains(i.PolicyId))] });

        // İstemci eski listeyi geri gönderirse düşen kopya hata vermeden atılır.
        if (entity.PendingDiscountPolicyIds is { } pending && QuotePolicyDiscount.ParseIds(pending) is { } wanted)
        {
            entity.PendingDiscountPolicyIds = new JsonArray([.. wanted.Where(id => !ids.Contains(id)).Select(id => (JsonNode?)JsonValue.Create(id.ToString()))]);
        }

        AddPolicyEvent(entity, "DiscountPoliciesDropped", dropped);
        return true;
    }

    private async Task<string?> CompanyGroupAsync(Guid companyId, CancellationToken cancellationToken)
    {
        var group = await Context.Data.Set<Company>().AsNoTracking().Where(c => c.Id == companyId)
            .Select(c => c.CustomerGroup).SingleOrDefaultAsync(cancellationToken);
        return string.IsNullOrWhiteSpace(group) ? null : group;
    }

    // Tarihçe gerekçesine politika adları yazılır; liste boşsa satır açılmaz.
    private void AddPolicyEvent(Quote quote, string kind, IEnumerable<QuoteDiscountSnapshot> items)
    {
        var names = string.Join(", ", items.Select(i => i.Name));
        if (names.Length > 0)
        {
            QuoteHistory.Add(Context, quote, kind, quote.Status, quote.Status, Truncate(names));
        }
    }

    private static string Truncate(string reason) => reason.Length <= Quote.ReasonMaxLength ? reason : reason[..Quote.ReasonMaxLength];

    // Seçilen indirim politikalarını teklife kopyalar. Kopyada zaten olan politika yeniden doğrulanmaz ve tanımdan tazelenmez; geçerlilik yalnız yeni
    // eklenenlere bakılır. Birleşebilirlik, adet sınırı ve tutarlı politikanın para birimi son kümenin tamamında denetlenir. Küme değiştiyse true döner.
    private async Task<bool> ApplyDiscountPoliciesAsync(Quote entity, List<RecordFieldError> errors, CancellationToken cancellationToken)
    {
        const string field = "discountPolicyIds";
        var pending = entity.PendingDiscountPolicyIds;
        entity.PendingDiscountPolicyIds = null;
        var state = QuotePolicyDiscount.Read(entity.DiscountPolicies);
        var items = state.Items.ToList();
        var changed = false;

        if (pending is not null)
        {
            if (QuotePolicyDiscount.ParseIds(pending) is not { } ids)
            {
                errors.Add(new RecordFieldError(field, CrmMessages.Quote.DiscountPoliciesInvalid));
                return false;
            }

            if (ids.Count > QuotePolicyDiscount.MaxPolicies)
            {
                errors.Add(new RecordFieldError(field, CrmMessages.Quote.DiscountPolicyLimit(QuotePolicyDiscount.MaxPolicies)));
                return false;
            }

            var added = ids.Where(id => items.All(i => i.PolicyId != id)).ToList();
            changed = added.Count > 0 || items.Any(i => !ids.Contains(i.PolicyId));
            items.RemoveAll(i => !ids.Contains(i.PolicyId));
            if (added.Count > 0)
            {
                var found = await Context.Data.Set<DiscountPolicy>().AsNoTracking().Where(d => added.Contains(d.Id)).ToListAsync(cancellationToken);
                // Başka tenant'ın politikası da "bulunamadı" sayılır; adı belli edilmez.
                if (found.Count != added.Count)
                {
                    errors.Add(new RecordFieldError(field, CrmMessages.Quote.DiscountPolicyNotFound));
                }

                var today = DateOnly.FromDateTime(Context.Now.UtcDateTime);
                var group = found.Any(p => p.CustomerGroup is not null) ? await CompanyGroupAsync(entity.CompanyId, cancellationToken) : null;
                foreach (var policy in found)
                {
                    if (!policy.IsActive)
                    {
                        errors.Add(new RecordFieldError(field, CrmMessages.Quote.DiscountPolicyInactive(policy.Name)));
                    }
                    else if (policy.ValidFrom > today || policy.ValidTo < today)
                    {
                        errors.Add(new RecordFieldError(field, CrmMessages.Quote.DiscountPolicyNotValid(policy.Name)));
                    }
                    else if (!QuotePolicyDiscount.MatchesGroup(policy.CustomerGroup, group))
                    {
                        errors.Add(new RecordFieldError(field, CrmMessages.Quote.DiscountPolicyGroup(policy.Name)));
                    }

                    items.Add(QuotePolicyDiscount.Copy(policy));
                }
            }
        }

        if (items.Count > 1 && items.FirstOrDefault(i => !i.Stackable) is { } exclusive)
        {
            errors.Add(new RecordFieldError(field, CrmMessages.Quote.DiscountPolicyExclusive(exclusive.Name)));
        }

        if (items.FirstOrDefault(i => i.Amount is not null && i.Currency != entity.Currency) is { } foreign)
        {
            errors.Add(new RecordFieldError(field, CrmMessages.Quote.DiscountPolicyCurrency(foreign.Name, foreign.Currency ?? string.Empty)));
        }

        if (!changed || errors.Count > 0)
        {
            return false;
        }

        items = [.. items.OrderBy(i => i.Priority).ThenBy(i => i.PolicyId)];
        entity.DiscountPolicies = QuotePolicyDiscount.Write(state with { Items = items });
        var names = items.Count == 0 ? "Tüm indirim politikaları kaldırıldı." : string.Join(", ", items.Select(i => i.Name));
        QuoteHistory.Add(
            Context, entity, "DiscountPoliciesChanged", entity.Status, entity.Status, Truncate(names));
        return true;
    }

    // İki özel alan JSON'u arasında değeri değişen (eklenen, silinen ya da farklı) anahtarlar.
    private static HashSet<string> ChangedKeys(string? before, string? after)
    {
        var old = before is null ? new JsonObject() : JsonNode.Parse(before)!.AsObject();
        var current = after is null ? new JsonObject() : JsonNode.Parse(after)!.AsObject();
        return [.. old.Select(kv => kv.Key).Union(current.Select(kv => kv.Key))
            .Where(k => old[k]?.ToJsonString() != current[k]?.ToJsonString())];
    }

    private static bool IsNonCommercial(string field) => field is "internalNotes" or "ownerId" or "opportunityId" or "contact" or RecordFields.Custom;

    protected override async Task BeforeDeleteAsync(Quote entity, CancellationToken cancellationToken)
    {
        if (entity.Status != QuoteStatus.Draft)
        {
            throw new RecordConflictException(CrmMessages.Quote.DeleteDraftOnly);
        }

        var lines = await Context.Data.Set<QuoteLine>().Where(l => l.QuoteId == entity.Id).ToListAsync(cancellationToken);
        Context.Data.Set<QuoteLine>().RemoveRange(lines);
        var events = await Context.Data.Set<QuoteEvent>().Where(e => e.QuoteId == entity.Id).ToListAsync(cancellationToken);
        Context.Data.Set<QuoteEvent>().RemoveRange(events);
    }

    private async Task<Quote?> CanSeeAsync(Guid id, CancellationToken cancellationToken)
    {
        var quote = await Context.Data.Set<Quote>().SingleOrDefaultAsync(q => q.Id == id, cancellationToken);
        if (quote is null || !await Context.Access.CanAsync(CrmModule.Entities.Quote, RecordOperation.Read, cancellationToken))
        {
            return null;
        }

        var scope = await Context.Access.GetOwnersAsync(CrmModule.Entities.Quote, RecordScopeOperation.Read, cancellationToken);
        // Kayıt paylaşımı (ADR-0069): Read hakkıyla paylaşılan teklif de görünür.
        return scope is null || (quote.OwnerId is { } owner && scope.Contains(owner))
            || (await Context.Access.GetSharedIdsAsync(CrmModule.Entities.Quote, RecordScopeOperation.Read, cancellationToken)).Contains(id)
            ? quote : null;
    }

    private async Task ValidateRelationsAsync(Quote entity, List<RecordFieldError> errors, CancellationToken cancellationToken)
    {
        if (entity.ContactId is { } contactId)
        {
            var contact = await Context.Data.Set<Contact>().AsNoTracking().Where(c => c.Id == contactId).Select(c => new { c.CompanyId }).SingleOrDefaultAsync(cancellationToken);
            var linked = contact is not null && (contact.CompanyId == entity.CompanyId
                || await Context.Data.Set<CompanyContact>().AnyAsync(l => l.CompanyId == entity.CompanyId && l.ContactId == contactId, cancellationToken));
            if (!linked)
            {
                errors.Add(new RecordFieldError("contactId", CrmMessages.Quote.ContactNotOfCompany));
            }
        }

        if (entity.OpportunityId is { } opportunityId)
        {
            var opportunityCompany = await Context.Data.Set<Opportunity>().AsNoTracking()
                .Where(o => o.Id == opportunityId).Select(o => (Guid?)o.CompanyId).SingleOrDefaultAsync(cancellationToken);
            if (opportunityCompany != entity.CompanyId)
            {
                errors.Add(new RecordFieldError("opportunityId", CrmMessages.Quote.OpportunityNotOfCompany));
            }
        }

        if (entity.PriceListId is { } listId)
        {
            var list = await Context.Data.Set<PriceList>().AsNoTracking().Where(l => l.Id == listId).Select(l => new { l.Currency }).SingleOrDefaultAsync(cancellationToken);
            if (list is not null && !string.Equals(list.Currency, entity.Currency, StringComparison.Ordinal))
            {
                errors.Add(new RecordFieldError("priceListId", CrmMessages.Quote.PriceListCurrency(list.Currency)));
            }
        }
    }

    // Revizyon: kalemler aynı kararlı anahtarlarla kopyalanır (karşılaştırma için). Çoğaltma: yeni ailedir, yeni anahtarlar üretilir.
    private async Task<List<QuoteLine>> CopyLinesAsync(Quote target, Quote source, bool duplicate, CancellationToken cancellationToken)
    {
        // Kuraldan üretilmiş satırlar kopyalanmaz: yeni taslak kendi yeniden hesabında kurallardan üretir.
        var lines = await Context.Data.Set<QuoteLine>().AsNoTracking().Where(l => l.QuoteId == source.Id && l.SourceRuleId == null).OrderBy(l => l.Position).ToListAsync(cancellationToken);
        var keys = lines.ToDictionary(l => l.StableKey, l => duplicate ? Guid.CreateVersion7() : l.StableKey);
        var copies = new List<QuoteLine>();
        var lineMap = new Dictionary<Guid, Guid>();
        foreach (QuoteLine l in lines)
        {
            var copy = new QuoteLine
            {
                QuoteId = target.Id, StableKey = keys[l.StableKey], Position = l.Position, GroupName = l.GroupName, Kind = l.Kind, ProductId = l.ProductId,
                ProductCode = l.ProductCode, Name = l.Name, Description = l.Description, Quantity = l.Quantity, UnitId = l.UnitId, UnitName = l.UnitName,
                UnitPrice = l.UnitPrice, DiscountKind = l.DiscountKind, DiscountValue = l.DiscountValue, TaxRatePercent = l.TaxRatePercent, TaxCode = l.TaxCode,
                Role = l.Role, IsSelected = l.IsSelected, ParentStableKey = l.ParentStableKey is { } p ? keys[p] : null, RecurringPeriod = l.RecurringPeriod,
                UnitCost = l.UnitCost, CustomFields = l.CustomFields, SourceComponentId = l.SourceComponentId,
                PriceOverridden = l.PriceOverridden, VolumeDiscountListId = l.VolumeDiscountListId, VolumeDiscountListName = l.VolumeDiscountListName,
                VolumeDiscountPercent = l.VolumeDiscountPercent, VolumeDiscountUnitAmount = l.VolumeDiscountUnitAmount, VolumeDiscount = l.VolumeDiscount,
            };
            Context.Data.Set<QuoteLine>().Add(copy);
            copies.Add(copy);
            lineMap[l.Id] = copy.Id;
        }

        // Ürün ailesi özellik değerleri yeni satır kimlikleriyle kopyalanır (anlık kopya aynen taşınır).
        await new QuoteLinePropertyService(Context.Data).CopyAsync(lineMap, cancellationToken);

        if (duplicate)
        {
            // Çoğaltma kaynağın alanlarını taşır ama durumu taşımaz.
            target.Status = QuoteStatus.Draft;
            target.ApprovalStatus = QuoteApprovalStatus.NotRequired;
            target.DeliveryStatus = QuoteDeliveryStatus.NotSent;
        }

        return copies;
    }
}

/// <summary>Teklif kalemi kayıt deposu. Kalem değişikliği yalnızca taslak tekliflerde yapılır ve teklif toplamlarını sunucuda yeniden hesaplar.</summary>
internal sealed class QuoteLineRecordStore(CrmStoreContext context, IPriceCalculator calculator, QuoteWorkflowGate gate)
    : CrmRecordStore<QuoteLine>(context)
{
    private bool creating;
    private Quote? quote;

    public override string EntityKey => CrmModule.Entities.QuoteLine;

    protected override string ReadPermission => CrmModule.Permissions.QuotesRead;

    protected override string WritePermission => CrmModule.Permissions.QuotesWrite;

    protected override bool UsesScope => true;

    protected override string ScopeEntityKey => CrmModule.Entities.Quote;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override bool GateOpen => gate.IsOpen;

    protected override IReadOnlyList<RecordField<QuoteLine>> Fields { get; } =
    [
        Field.SharedId<QuoteLine>("quoteId", l => l.QuoteId),
        Field.SharedId<QuoteLine>("stableKey", l => l.StableKey),
        Field.Id<QuoteLine>("sourceRuleId", l => l.SourceRuleId, (_, _) => { }).AsSystem(),
        Field.Id<QuoteLine>("sourceComponentId", l => l.SourceComponentId, (_, _) => { }).AsSystem(),
        Field.Text<QuoteLine>("surchargePresentation", 20, l => l.SurchargePresentation, (_, _) => { }).AsSystem(),
        Field.Count<QuoteLine>("position", l => l.Position, (l, v) => l.Position = v),
        Field.Text<QuoteLine>("groupName", QuoteLine.NameMaxLength, l => l.GroupName, (l, v) => l.GroupName = v),
        Field.Choice<QuoteLine>("kind", QuoteLineKind.All, l => l.Kind, (l, v) => l.Kind = v),
        Field.Reference<QuoteLine, Product>("productId", "Ürün bulunamadı.", l => l.ProductId, (l, v) => l.ProductId = v),
        Field.Text<QuoteLine>("productCode", QuoteLine.CodeMaxLength, l => l.ProductCode, (l, v) => l.ProductCode = v),
        Field.Text<QuoteLine>("name", QuoteLine.NameMaxLength, l => l.Name, (l, v) => l.Name = v ?? string.Empty),
        Field.Text<QuoteLine>("description", QuoteLine.TextMaxLength, l => l.Description, (l, v) => l.Description = v),
        Field.Quantity<QuoteLine>("quantity", l => l.Quantity, (l, v) => l.Quantity = v ?? 0m),
        Field.Reference<QuoteLine, MeasureUnit>("unitId", "Birim bulunamadı.", l => l.UnitId, (l, v) => l.UnitId = v),
        Field.Text<QuoteLine>("unitName", 100, l => l.UnitName, (l, v) => l.UnitName = v),
        Field.Quantity<QuoteLine>("unitPrice", l => l.UnitPrice, (l, v) => l.UnitPrice = v ?? 0m),
        Field.Choice<QuoteLine>("discountKind", ["None", "Percent", "Amount"], l => l.DiscountKind, (l, v) => l.DiscountKind = v),
        Field.Money<QuoteLine>("discountValue", l => l.DiscountValue, (l, v) => l.DiscountValue = v ?? 0m),
        Field.Rate<QuoteLine>("taxRatePercent", l => l.TaxRatePercent, (l, v) => l.TaxRatePercent = v ?? 0m),
        Field.Text<QuoteLine>("taxCode", 30, l => l.TaxCode, (l, v) => l.TaxCode = v),
        Field.Choice<QuoteLine>("role", ["Standard", "Optional", "Alternative", "PackageChild"], l => l.Role, (l, v) => l.Role = v),
        Field.Flag<QuoteLine>("isSelected", l => l.IsSelected, (l, v) => l.IsSelected = v),
        Field.Id<QuoteLine>("parentStableKey", l => l.ParentStableKey, (l, v) => l.ParentStableKey = v),
        Field.OptionalChoice<QuoteLine>("recurringPeriod", CatalogRules.RecurringPeriods, l => l.RecurringPeriod, (l, v) => l.RecurringPeriod = v),
        Field.Quantity<QuoteLine>("unitCost", l => l.UnitCost, (l, v) => l.UnitCost = v),
        Field.PendingJsonArray<QuoteLine>("properties", (l, v) => l.PendingProperties = v),
        Field.ReadOnly<QuoteLine>("propertySummary", l => l.PropertySummary),
        Field.Flag<QuoteLine>("included", l => l.Included, (l, v) => l.Included = v).AsSystem(),
        Field.Money<QuoteLine>("listAmount", l => l.ListAmount, (l, v) => l.ListAmount = v ?? 0m).AsSystem(),
        Field.Money<QuoteLine>("lineDiscount", l => l.LineDiscount, (l, v) => l.LineDiscount = v ?? 0m).AsSystem(),
        Field.Money<QuoteLine>("documentDiscountShare", l => l.DocumentDiscountShare, (l, v) => l.DocumentDiscountShare = v ?? 0m).AsSystem(),
        Field.Money<QuoteLine>("net", l => l.Net, (l, v) => l.Net = v ?? 0m).AsSystem(),
        Field.Money<QuoteLine>("tax", l => l.Tax, (l, v) => l.Tax = v ?? 0m).AsSystem(),
        Field.Money<QuoteLine>("gross", l => l.Gross, (l, v) => l.Gross = v ?? 0m).AsSystem(),
        Field.ReadOnlyFlag<QuoteLine>("priceOverridden", l => l.PriceOverridden),
        Field.Id<QuoteLine>("volumeDiscountListId", l => l.VolumeDiscountListId, (_, _) => { }).AsSystem(),
        Field.Text<QuoteLine>("volumeDiscountListName", DiscountList.NameMaxLength, l => l.VolumeDiscountListName, (_, _) => { }).AsSystem(),
        Field.Rate<QuoteLine>("volumeDiscountPercent", l => l.VolumeDiscountPercent, (_, _) => { }).AsSystem(),
        Field.Quantity<QuoteLine>("volumeDiscountUnitAmount", l => l.VolumeDiscountUnitAmount, (_, _) => { }).AsSystem(),
        Field.Money<QuoteLine>("volumeDiscount", l => l.VolumeDiscount, (_, _) => { }).AsSystem(),
        Field.Money<QuoteLine>("policyDiscount", l => l.PolicyDiscount, (_, _) => { }).AsSystem(),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<QuoteLine>> Filters { get; } = new Dictionary<string, RecordFilter<QuoteLine>>
    {
        ["quoteId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(l => l.QuoteId == id) : null,
        ["productId"] = (q, v, _) => FilterValue.Id(v) is { } id ? q.Where(l => l.ProductId == id) : null,
    };

    protected override IOrderedQueryable<QuoteLine> Order(IQueryable<QuoteLine> source) =>
        source.OrderBy(l => l.QuoteId).ThenBy(l => l.Position).ThenBy(l => l.CreatedAt);

    protected override IQueryable<QuoteLine> Search(IQueryable<QuoteLine> source, string term) =>
        source.Where(l => l.Name.Contains(term) || (l.ProductCode != null && l.ProductCode.Contains(term)));

    protected override IQueryable<QuoteLine> ScopeToOwners(IQueryable<QuoteLine> source, IReadOnlySet<Guid> owners)
    {
        var ids = owners.Select(id => (Guid?)id).ToList();
        var quotes = Context.Data.Set<Quote>();
        return source.Where(l => quotes.Any(q => q.Id == l.QuoteId && ids.Contains(q.OwnerId)));
    }

    protected override async Task<bool> IsInScopeAsync(RecordData record, IReadOnlySet<Guid> owners, CancellationToken cancellationToken)
    {
        if (record.Values["quoteId"]?.GetValue<string>() is not { } text || !Guid.TryParse(text, out var quoteId))
        {
            return false;
        }

        var owner = await Context.Data.Set<Quote>().AsNoTracking().Where(q => q.Id == quoteId).Select(q => q.OwnerId).SingleOrDefaultAsync(cancellationToken);
        return owner is { } ownerId && owners.Contains(ownerId);
    }

    protected override async Task LoadDerivedAsync(IReadOnlyList<QuoteLine> items, CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<Guid, string> summaries = await new QuoteLinePropertyService(Context.Data)
            .SummariesAsync(items.Select(l => l.Id).ToList(), cancellationToken);
        foreach (QuoteLine line in items)
        {
            line.PropertySummary = summaries.GetValueOrDefault(line.Id);
        }
    }

    protected override Guid? ParentIdOf(RecordData record) =>
        record.Values["quoteId"]?.GetValue<string>() is { } text && Guid.TryParse(text, out var id) ? id : null;

    protected override Expression<Func<QuoteLine, bool>>? SharedParentFilter(List<Guid> sharedParentIds) =>
        l => sharedParentIds.Contains(l.QuoteId);

    protected override async Task<(JsonObject Values, bool Linked)> PrepareNewAsync(QuoteLine entity, JsonObject values, CancellationToken cancellationToken)
    {
        var quoteId = FieldNamed("quoteId").Parse(values["quoteId"]).Value as Guid?;
        if (quoteId is null || await LoadQuoteAsync(quoteId.Value, cancellationToken) is not { } parent)
        {
            throw new RecordValidationException([new RecordFieldError("quoteId", CrmMessages.Quote.NotFound)]);
        }

        creating = true;
        quote = parent;
        entity.QuoteId = parent.Id;
        entity.StableKey = Guid.CreateVersion7();
        return (values, false);
    }

    protected override async Task AppliedAsync(QuoteLine entity, JsonObject values, CancellationToken cancellationToken)
    {
        var isNew = creating;
        creating = false;

        // Kuraldan üretilen satır kalem değildir: elle değiştirilemez (kural değiştirilir ya da kapatılır). Sunucunun kendi yeniden hesabı bu yoldan geçmez.
        if (!isNew && !gate.IsOpen && entity.SourceRuleId is not null)
        {
            throw new RecordValidationException([new RecordFieldError("name", CrmMessages.Quote.SurchargeLineLocked)]);
        }

        // Paketle gelen bileşen satırı: miktar, ürün, rol ve üst kalem elle değiştirilemez (saklı satırla karşılaştırılır). Sistemin kendi yazımı bu yoldan geçmez.
        if (!isNew && !gate.IsOpen && entity.SourceComponentId is not null)
        {
            var stored = await Context.Data.Set<QuoteLine>().AsNoTracking().Where(l => l.Id == entity.Id)
                .Select(l => new { l.Quantity, l.ProductId, l.Role, l.ParentStableKey }).SingleOrDefaultAsync(cancellationToken);
            if (stored is not null && (stored.Quantity != entity.Quantity || stored.ProductId != entity.ProductId || stored.Role != entity.Role || stored.ParentStableKey != entity.ParentStableKey))
            {
                var field = stored.Quantity != entity.Quantity ? "quantity" : stored.ProductId != entity.ProductId ? "productId" : stored.Role != entity.Role ? "role" : "parentStableKey";
                throw new RecordValidationException([new RecordFieldError(field, CrmMessages.Quote.PackageComponentLocked)]);
            }
        }

        var parent = quote?.Id == entity.QuoteId ? quote : await LoadQuoteAsync(entity.QuoteId, cancellationToken);
        quote = null;
        if (parent is null)
        {
            throw new RecordValidationException([new RecordFieldError("quoteId", CrmMessages.Quote.NotFound)]);
        }

        QuotePackageLines.Result? packageResult = null;
        var packageStoredChange = false;
        var packageProductChanged = false;
        decimal? packageStoredQuantity = null;
        if (!gate.IsOpen)
        {
            if (parent.Status != QuoteStatus.Draft)
            {
                throw new RecordValidationException([new RecordFieldError("quoteId", CrmMessages.Quote.LineLocked)]);
            }

            // Ürün değişimi saklı üründen anlaşılır (varlıkta artık yeni ürün var); ürün ailesi özellik değerleri fiyat ve koruma adımlarından sonra işlenir.
            var storedLine = isNew
                ? null
                : await Context.Data.Set<QuoteLine>().AsNoTracking().Where(l => l.Id == entity.Id).Select(l => new { l.ProductId, l.Quantity }).SingleOrDefaultAsync(cancellationToken);
            var productChanged = !isNew && storedLine?.ProductId != entity.ProductId;
            var quantityChanged = !isNew && storedLine is not null && storedLine.Quantity != entity.Quantity;
            packageStoredChange = productChanged || quantityChanged;
            packageProductChanged = productChanged;
            packageStoredQuantity = storedLine?.Quantity;

            await ApplyPricingAndGuardsAsync(entity, values, parent, isNew, cancellationToken);
            var pendingProperties = entity.PendingProperties;
            entity.PendingProperties = null;
            await new QuoteLinePropertyService(Context.Data).ApplyAsync(entity, pendingProperties, productChanged, isNew, cancellationToken);
        }

        if (isNew && entity.Position == 0)
        {
            var last = await Context.Data.Set<QuoteLine>().Where(l => l.QuoteId == parent.Id).Select(l => (int?)l.Position).MaxAsync(cancellationToken);
            entity.Position = (last ?? 0) + 1;
        }

        // Paket ürünlü kalemin zorunlu bileşenleri aynı işlemde üretilir ya da eşitlenir (kayıt hatası tüm işlemi geri alır).
        if (!gate.IsOpen && entity.Role != QuotePackageLines.ChildRole && entity.SourceRuleId is null && entity.ProductId is not null
            && (isNew || packageStoredChange))
        {
            packageResult = await QuotePackageLines.SyncAsync(Context.Data, parent, entity, isNew, packageProductChanged, packageStoredQuantity, cancellationToken);
            if (packageResult.Added.Count > 0 || packageResult.Removed.Count > 0)
            {
                QuoteHistory.Add(Context, parent, "PackageComponentsGenerated", parent.Status, parent.Status,
                    $"Eklenen: {packageResult.Added.Count}, silinen: {packageResult.Removed.Count}. Bileşenler: {string.Join(", ", packageResult.ComponentCodes)}");
            }
        }

        List<QuoteLine> pendingLines = [];
        if (isNew)
        {
            pendingLines.Add(entity);
        }

        pendingLines.AddRange(packageResult?.Added ?? []);
        List<Guid>? removedLineIds = packageResult is { Removed.Count: > 0 } ? [.. packageResult.Removed.Select(l => l.Id)] : null;
        await QuoteTotals.RecalculateAsync(Context.Data, parent, pendingLines.Count > 0 ? pendingLines : null, removedLineIds, "discountValue", cancellationToken);
        TouchParent(parent);
    }

    protected override async Task BeforeDeleteAsync(QuoteLine entity, CancellationToken cancellationToken)
    {
        var parent = await LoadQuoteAsync(entity.QuoteId, cancellationToken)
            ?? throw new RecordValidationException([new RecordFieldError("quoteId", CrmMessages.Quote.NotFound)]);
        if (parent.Status != QuoteStatus.Draft)
        {
            throw new RecordConflictException(CrmMessages.Quote.LineDeleteLocked);
        }

        if (entity.SourceRuleId is not null && !gate.IsOpen)
        {
            throw new RecordConflictException(CrmMessages.Quote.SurchargeLineDeleteLocked);
        }

        if (entity.SourceComponentId is not null && !gate.IsOpen)
        {
            throw new RecordConflictException(CrmMessages.Quote.PackageComponentDeleteLocked);
        }

        // Paket ana kalemi silinince bileşenleri de gider; toplam kalan kalemlerden yeniden hesaplanır.
        var children = await Context.Data.Set<QuoteLine>().Where(l => l.QuoteId == parent.Id && l.ParentStableKey == entity.StableKey).ToListAsync(cancellationToken);
        Context.Data.Set<QuoteLine>().RemoveRange(children);
        await QuoteTotals.RecalculateAsync(Context.Data, parent, null, [entity.Id, .. children.Select(c => c.Id)], "discountValue", cancellationToken);
        TouchParent(parent);
    }

    // Kalem değişikliği teklifin ticari içeriğidir: sürüm artar, önceki iç onay geçersizleşir.
    private void TouchParent(Quote parent)
    {
        if (!gate.IsOpen)
        {
            if (parent.ApprovalStatus is QuoteApprovalStatus.Pending or QuoteApprovalStatus.Approved)
            {
                QuoteHistory.Add(Context, parent, "ApprovalInvalidated", parent.Status, parent.Status, "Kalemler değişti.");
                parent.ApprovalStatus = QuoteApprovalStatus.NotRequired;
            }

            parent.UpdatedBy = Context.CurrentUserId;
        }

        parent.Touch();
    }

    private async Task<Quote?> LoadQuoteAsync(Guid quoteId, CancellationToken cancellationToken)
    {
        var parent = await Context.Data.Set<Quote>().SingleOrDefaultAsync(q => q.Id == quoteId, cancellationToken);
        if (parent is null || !await Context.Access.CanAsync(CrmModule.Entities.Quote, RecordOperation.Read, cancellationToken))
        {
            return null;
        }

        var scope = await Context.Access.GetOwnersAsync(CrmModule.Entities.Quote, RecordScopeOperation.Update, cancellationToken);
        // Kayıt paylaşımı (ADR-0069): kalem yazımı teklifin güncellemesidir; Update hakkıyla paylaşılan teklif de yazılabilir.
        return scope is null || (parent.OwnerId is { } owner && scope.Contains(owner))
            || (await Context.Access.GetSharedIdsAsync(CrmModule.Entities.Quote, RecordScopeOperation.Update, cancellationToken)).Contains(quoteId)
            ? parent : null;
    }

    // Fiyat kaynağı sunucudur: ürün satırında fiyat listeden hesaplanır; listeden farklı elle fiyat, serbest kalem ve indirim değişikliği
    // ayrı izin ister (izin yoksa API üzerinden de aşılamaz). Ürün kopyası (kod, ad, vergi, birim) kalemde saklanır.
    private async Task ApplyPricingAndGuardsAsync(QuoteLine entity, JsonObject values, Quote parent, bool isNew, CancellationToken cancellationToken)
    {
        var errors = new List<RecordFieldError>();
        var original = isNew
            ? null
            : await Context.Data.Set<QuoteLine>().AsNoTracking().Where(l => l.Id == entity.Id)
                .Select(l => new StoredLine(l.DiscountKind, l.DiscountValue, l.ProductId, l.UnitId, l.Quantity, l.Role, l.UnitPrice, l.PriceOverridden))
                .SingleOrDefaultAsync(cancellationToken);
        var canManual = await Context.Permissions.HasPermissionAsync(CrmModule.Permissions.QuotesManualPrice, cancellationToken);

        if (entity.DiscountKind == "None")
        {
            entity.DiscountValue = 0m;
        }

        var discountChanged = original is null
            ? entity.DiscountKind != "None"
            : original.DiscountKind != entity.DiscountKind || original.DiscountValue != entity.DiscountValue;
        if (discountChanged && !await Context.Permissions.HasPermissionAsync(CrmModule.Permissions.QuotesDiscount, cancellationToken))
        {
            errors.Add(new RecordFieldError("discountValue", CrmMessages.Quote.DiscountDenied));
        }

        if (entity.ProductId is { } productId)
        {
            var product = await Context.Data.Set<Product>().AsNoTracking().SingleOrDefaultAsync(p => p.Id == productId, cancellationToken);
            if (product is null)
            {
                errors.Add(new RecordFieldError("productId", CrmMessages.Quote.ProductNotFound));
            }
            else if (product.Status != CatalogRules.StatusActive && (isNew || values.ContainsKey("productId")) && !await ProductUnchangedAsync(entity, product.Id, cancellationToken))
            {
                errors.Add(new RecordFieldError("productId", CrmMessages.Quote.ProductNotSellable));
            }
            else
            {
                entity.ProductCode = product.Code;
                if (string.IsNullOrWhiteSpace(entity.Name))
                {
                    entity.Name = product.Name;
                }

                entity.Description ??= product.Description;
                if (entity.Kind == QuoteLineKind.Free)
                {
                    entity.Kind = product.Kind switch
                    {
                        CatalogRules.KindService => QuoteLineKind.Service,
                        CatalogRules.KindExpense => QuoteLineKind.Expense,
                        _ => QuoteLineKind.Product,
                    };
                }

                await PriceFromCatalogAsync(
                    entity, original, product, parent, values["unitPrice"] is not null ? entity.UnitPrice : null, canManual, errors, cancellationToken);
            }
        }
        else
        {
            // Ürünsüz (serbest) satırın katalog fiyatı ve hacim indirimi yoktur.
            entity.PriceOverridden = null;
            ClearVolumeDiscount(entity);
            if (string.IsNullOrWhiteSpace(entity.Name))
            {
                errors.Add(new RecordFieldError("name", CrmMessages.Quote.LineNameRequired));
            }

            // Katalog dışı (serbest) kalem ve fiyatı elle girmek yetkiye bağlıdır.
            if (!canManual && (isNew || values["unitPrice"] is not null || entity.Kind == QuoteLineKind.Free))
            {
                errors.Add(new RecordFieldError("unitPrice", CrmMessages.Quote.FreeLineDenied));
            }
        }

        if (entity.Role == "PackageChild" && entity.ParentStableKey is null)
        {
            errors.Add(new RecordFieldError("parentStableKey", CrmMessages.Quote.ParentRequired));
        }

        if (entity.ParentStableKey is { } parentKey
            && !await Context.Data.Set<QuoteLine>().AnyAsync(l => l.QuoteId == parent.Id && l.StableKey == parentKey, cancellationToken))
        {
            errors.Add(new RecordFieldError("parentStableKey", CrmMessages.Quote.ParentNotFound));
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }
    }

    private async Task<bool> ProductUnchangedAsync(QuoteLine entity, Guid productId, CancellationToken cancellationToken) =>
        await Context.Data.Set<QuoteLine>().AsNoTracking().AnyAsync(l => l.Id == entity.Id && l.ProductId == productId, cancellationToken);

    private async Task PriceFromCatalogAsync(
        QuoteLine entity, StoredLine? original, Product product, Quote parent, decimal? suppliedPrice, bool canManual, List<RecordFieldError> errors,
        CancellationToken cancellationToken)
    {
        var quantity = entity.Quantity <= 0 ? 1m : entity.Quantity;
        PriceCalculationOutcome result = await calculator.CalculateAsync(
            new PriceCalculationRequest(product.Id, quantity, parent.Currency, entity.UnitId, null, parent.PriceListId, parent.CompanyId), cancellationToken);

        PriceCalculationLine? line = result.Line;
        if (line is null)
        {
            // Liste fiyatı yoksa yalnızca elle fiyat yetkisi olan kullanıcı kendi fiyatıyla devam edebilir.
            if (!(canManual && suppliedPrice is not null))
            {
                errors.Add(result.Message is { } priceError
                    ? new RecordFieldError("productId", priceError)
                    : new RecordFieldError("productId", CrmMessages.Quote.PriceNotFound));
                return;
            }
        }
        else if (line.PriceIncludesTax != parent.PriceIncludesTax)
        {
            errors.Add(new RecordFieldError("productId", CrmMessages.Quote.TaxModeMismatch));
            return;
        }

        LinePriceInput input = new(
            IsNew: original is null,
            ProductChanged: original is not null && original.ProductId != entity.ProductId,
            UnitChanged: original is not null && original.UnitId != entity.UnitId,
            QuantityChanged: original is not null && original.Quantity != entity.Quantity,
            PackageRoleChanged: original is not null && original.Role != entity.Role
                && (original.Role == QuotePackageLines.ChildRole || entity.Role == QuotePackageLines.ChildRole),
            SuppliedPrice: suppliedPrice,
            StoredPrice: original?.UnitPrice,
            StoredOverridden: original?.PriceOverridden,
            CatalogPrice: line is null ? null : LinePricing.UnitPriceOf(line.ListTotal, quantity),
            PreviousCatalogPrice: null,
            CanManual: canManual);

        // Bu alandan önceki satır: fiyatın elle mi verildiği eski miktar ve birimin güncel katalog fiyatıyla anlaşılır.
        if (original is not null && LinePricing.NeedsPreviousCatalogPrice(input))
        {
            PriceCalculationOutcome previous = await calculator.CalculateAsync(
                new PriceCalculationRequest(product.Id, original.Quantity, parent.Currency, original.UnitId, null, parent.PriceListId, parent.CompanyId),
                cancellationToken);
            input = input with
            {
                PreviousCatalogPrice = previous.Line is { } old ? LinePricing.UnitPriceOf(old.ListTotal, original.Quantity) : null,
            };
        }

        LinePriceDecision decision = LinePricing.Decide(input);
        if (decision.Denied)
        {
            errors.Add(new RecordFieldError("unitPrice", CrmMessages.Quote.ManualPriceDenied));
            return;
        }

        entity.UnitPrice = decision.UnitPrice;
        entity.PriceOverridden = decision.Overridden;

        // Paket bileşeni indirim almaz (bedel paketin ana kalemindedir).
        if (entity.Role == QuotePackageLines.ChildRole || decision.Discount == LineVolumeAction.Clear)
        {
            ClearVolumeDiscount(entity);
        }
        else if (decision.Discount == LineVolumeAction.Apply && line is not null)
        {
            entity.VolumeDiscountListId = line.VolumeDiscountListId;
            entity.VolumeDiscountListName = line.VolumeDiscountListName;
            entity.VolumeDiscountPercent = line.VolumeDiscountPercent;
            entity.VolumeDiscountUnitAmount = line.VolumeDiscountAmount;
            entity.VolumeDiscount = line.VolumeDiscountListId is null ? 0m : line.ListTotal - line.DiscountedTotal;
        }

        if (line is null)
        {
            return;
        }

        entity.TaxRatePercent = line.TaxRatePercent;
        if (entity.UnitId is { } unitId)
        {
            entity.UnitName = await Context.Data.Set<MeasureUnit>().AsNoTracking().Where(u => u.Id == unitId).Select(u => u.Name).SingleOrDefaultAsync();
        }

        if (product.ChargeType == CatalogRules.ChargeRecurring)
        {
            entity.RecurringPeriod ??= product.RecurringPeriod;
        }
    }

    private static void ClearVolumeDiscount(QuoteLine entity)
    {
        entity.VolumeDiscountListId = null;
        entity.VolumeDiscountListName = null;
        entity.VolumeDiscountPercent = 0m;
        entity.VolumeDiscountUnitAmount = 0m;
        entity.VolumeDiscount = 0m;
    }

    private sealed record StoredLine(
        string DiscountKind, decimal DiscountValue, Guid? ProductId, Guid? UnitId, decimal Quantity, string Role, decimal UnitPrice, bool? PriceOverridden);
}
