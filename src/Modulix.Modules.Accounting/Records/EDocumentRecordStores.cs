using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Accounting.Domain;
using Modulix.Modules.Accounting.Records;

namespace Modulix.Modules.Accounting.EDocuments;

/// <summary>Gönderim isteğinin iş akışında önceden çözülen girdileri: alıcının mükellef sorgusu ve istenen senaryo.</summary>
internal sealed record EDocumentDraft(TaxpayerLookup Lookup, string? Scenario);

/// <summary>
/// e-belge oluşturma kapısı (istek ömürlü): e-belge yalnızca gönderim iş akışı kapıyı açtığında oluşturulur; genel kayıt uçlarından gelen
/// oluşturma isteği reddedilir. Durum değişiklikleri muhasebenin ortak iş akışı kapısıyla (<see cref="InvoiceWorkflowGate"/>) yapılır.
/// </summary>
internal sealed class EDocumentGate
{
    public EDocumentDraft? Draft { get; private set; }

    public IDisposable Open(EDocumentDraft draft)
    {
        Draft = draft;
        return new Closer(this);
    }

    private sealed class Closer(EDocumentGate gate) : IDisposable
    {
        public void Dispose() => gate.Draft = null;
    }
}

/// <summary>
/// Şirket e-belge ayarı (dilim 7). Bir şirketin tek ayarı olur; şirket oluştururken belirlenir ve değişmez. Sayaçlar kayıt alanı değildir
/// (genel uçlardan okunmaz ve yazılmaz). e-belge gönderilmiş şirketin ayarı silinmez.
/// </summary>
internal sealed class EDocumentProfileRecordStore(AccountingStoreContext context) : AccountingRecordStore<EDocumentProfile>(context)
{
    public override string EntityKey => AccountingModule.Entities.EDocumentProfile;

    protected override string ReadPermission => AccountingModule.Permissions.EDocumentsRead;

    protected override string WritePermission => AccountingModule.Permissions.EDocumentsSettings;

    protected override IReadOnlyList<RecordField<EDocumentProfile>> Fields { get; } =
    [
        Field.Company<EDocumentProfile>(CompanyField, p => p.CompanyId, (p, v) => p.CompanyId = v),
        Field.Text<EDocumentProfile>("sellerName", EDocumentProfile.SellerNameMaxLength, p => p.SellerName, (p, v) => p.SellerName = v ?? string.Empty, required: true),
        Field.Text<EDocumentProfile>("taxNumber", 11, p => p.TaxNumber, (p, v) => p.TaxNumber = v ?? string.Empty, required: true),
        Field.Text<EDocumentProfile>("taxOffice", EDocumentProfile.TaxOfficeMaxLength, p => p.TaxOffice, (p, v) => p.TaxOffice = v),
        Field.Text<EDocumentProfile>("address", EDocumentProfile.AddressMaxLength, p => p.Address, (p, v) => p.Address = v ?? string.Empty, required: true),
        Field.Text<EDocumentProfile>("district", EDocumentProfile.CityMaxLength, p => p.District, (p, v) => p.District = v ?? string.Empty, required: true),
        Field.Text<EDocumentProfile>("city", EDocumentProfile.CityMaxLength, p => p.City, (p, v) => p.City = v ?? string.Empty, required: true),
        Field.Flag<EDocumentProfile>("eInvoiceEnabled", p => p.EInvoiceEnabled, (p, v) => p.EInvoiceEnabled = v),
        Field.Text<EDocumentProfile>("senderAlias", EDocumentProfile.AliasMaxLength, p => p.SenderAlias, (p, v) => p.SenderAlias = v),
        Field.Text<EDocumentProfile>("invoicePrefix", EDocumentRules.PrefixLength, p => p.InvoicePrefix, (p, v) => p.InvoicePrefix = v ?? string.Empty, required: true, upperCase: true),
        Field.Text<EDocumentProfile>("archivePrefix", EDocumentRules.PrefixLength, p => p.ArchivePrefix, (p, v) => p.ArchivePrefix = v ?? string.Empty, required: true, upperCase: true),
        Field.Choice<EDocumentProfile>("defaultScenario", EDocument.Scenarios.All, p => p.DefaultScenario, (p, v) => p.DefaultScenario = v),
        Field.Text<EDocumentProfile>("provider", EDocumentProfile.ProviderMaxLength, p => p.Provider, (p, v) => p.Provider = (v ?? string.Empty).ToLowerInvariant(), required: true),
    ];

    protected override IOrderedQueryable<EDocumentProfile> Order(IQueryable<EDocumentProfile> source) => source.OrderBy(p => p.SellerName);

    protected override IQueryable<EDocumentProfile> Search(IQueryable<EDocumentProfile> source, string term) =>
        source.Where(p => p.SellerName.Contains(term) || p.TaxNumber.StartsWith(term));

    protected override async Task AppliedAsync(EDocumentProfile entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        List<RecordFieldError> errors = [];
        if (!EDocumentRules.IsTaxNumber(entity.TaxNumber))
        {
            errors.Add(new RecordFieldError("taxNumber", EDocumentMessages.TaxNumberFormat));
        }

        if (!EDocumentRules.IsValidPrefix(entity.InvoicePrefix))
        {
            errors.Add(new RecordFieldError("invoicePrefix", EDocumentMessages.PrefixFormat));
        }

        if (!EDocumentRules.IsValidPrefix(entity.ArchivePrefix))
        {
            errors.Add(new RecordFieldError("archivePrefix", EDocumentMessages.PrefixFormat));
        }
        else if (entity.ArchivePrefix == entity.InvoicePrefix)
        {
            errors.Add(new RecordFieldError("archivePrefix", EDocumentMessages.PrefixSame));
        }

        if (entity.EInvoiceEnabled && string.IsNullOrWhiteSpace(entity.SenderAlias))
        {
            errors.Add(new RecordFieldError("senderAlias", EDocumentMessages.AliasRequired));
        }

        if (Context.EDocumentProviders.Find(entity.Provider) is null)
        {
            errors.Add(new RecordFieldError("provider", EDocumentMessages.ProviderUnknown));
        }

        Guid companyId = entity.CompanyId;
        Guid id = entity.Id;
        if (isNew && await Context.Data.Set<EDocumentProfile>().AnyAsync(p => p.CompanyId == companyId && p.Id != id, cancellationToken))
        {
            errors.Add(new RecordFieldError(CompanyField, EDocumentMessages.ProfileExists));
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }
    }

    protected override async Task BeforeDeleteAsync(EDocumentProfile entity, CancellationToken cancellationToken)
    {
        Guid companyId = entity.CompanyId;
        if (await Context.Data.Set<EDocument>().AnyAsync(d => d.CompanyId == companyId, cancellationToken))
        {
            throw new RecordConflictException(EDocumentMessages.ProfileInUse);
        }
    }
}

/// <summary>
/// e-belge kaydı (dilim 7). Salt okunur bir kayıt türüdür: yalnızca gönderim iş akışı oluşturur (<see cref="EDocumentGate"/>), durumunu
/// yalnızca iş akışı ve gönderim işi değiştirir (<see cref="InvoiceWorkflowGate"/>); elle düzenlenmez ve silinmez. Oluşturma tek adımdır:
/// fatura denetimi, tek etkin belge kuralı, belge türü, numara (şirket sayacından) ve UBL-TR içeriği. UBL içeriği kayıt alanı değildir
/// (denetim kaydına ve listeye girmez); ayrı uçtan indirilir.
/// </summary>
internal sealed class EDocumentRecordStore(AccountingStoreContext context) : AccountingRecordStore<EDocument>(context)
{
    public override string EntityKey => AccountingModule.Entities.EDocument;

    protected override string ReadPermission => AccountingModule.Permissions.EDocumentsRead;

    protected override string WritePermission => AccountingModule.Permissions.EDocumentsSend;

    protected override IReadOnlyList<RecordField<EDocument>> Fields { get; } =
    [
        Field.Company<EDocument>(CompanyField, d => d.CompanyId, (d, v) => d.CompanyId = v),
        Field.Reference<EDocument, Invoice>("invoiceId", EDocumentMessages.InvoiceNotFound, d => d.InvoiceId, (d, v) => d.InvoiceId = v ?? Guid.Empty, required: true, createOnly: true),
        Field.Computed<EDocument>("invoiceNumber", d => d.InvoiceNumber),
        Field.Computed<EDocument>("kind", d => d.Kind),
        Field.Computed<EDocument>("scenario", d => d.Scenario),
        Field.Computed<EDocument>("ettn", d => d.Ettn.ToString("D")),
        Field.Computed<EDocument>("number", d => d.Number),
        Field.Computed<EDocument>("status", d => d.Status),
        Field.Computed<EDocument>("provider", d => d.Provider),
        Field.Computed<EDocument>("isSimulation", d => JsonValue.Create(d.IsSimulation)),
        Field.Computed<EDocument>("providerReference", d => d.ProviderReference),
        Field.Computed<EDocument>("issueDate", d => d.IssueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
        Field.Computed<EDocument>("currency", d => d.Currency),
        Field.Computed<EDocument>("grossTotal", d => JsonValue.Create(d.GrossTotal)),
        Field.Computed<EDocument>("receiverName", d => d.ReceiverName),
        Field.Computed<EDocument>("receiverTaxNumber", d => d.ReceiverTaxNumber),
        Field.Computed<EDocument>("receiverAlias", d => d.ReceiverAlias),
        Field.Computed<EDocument>("xmlSha256", d => d.XmlSha256),
        Field.Computed<EDocument>("attempts", d => JsonValue.Create(d.Attempts)),
        Field.Computed<EDocument>("lastError", d => d.LastError),
        Field.Computed<EDocument>("sentAt", d => d.SentAt is { } at ? JsonValue.Create(at) : null),
        Field.Computed<EDocument>("completedAt", d => d.CompletedAt is { } at ? JsonValue.Create(at) : null),
        Field.Computed<EDocument>("cancelledAt", d => d.CancelledAt is { } at ? JsonValue.Create(at) : null),
        Field.Computed<EDocument>("cancelledBy", d => d.CancelledBy?.ToString()),
        Field.Computed<EDocument>("cancelReason", d => d.CancelReason),
        Field.Computed<EDocument>("createdAt", d => JsonValue.Create(d.CreatedAt)),
        Field.Computed<EDocument>("createdBy", d => d.CreatedBy?.ToString()),
        Field.Computed<EDocument>("events", d => new JsonArray([.. d.Events.OrderBy(e => e.OccurredAt).ThenBy(e => e.Id).Select(e => (JsonNode)new JsonObject
        {
            ["fromStatus"] = e.FromStatus,
            ["toStatus"] = e.ToStatus,
            ["message"] = e.Message,
            ["occurredAt"] = JsonValue.Create(e.OccurredAt),
            ["actorId"] = e.ActorId?.ToString(),
        })])),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<EDocument>> Filters { get; } = new Dictionary<string, RecordFilter<EDocument>>
    {
        ["invoiceId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(d => d.InvoiceId == id) : null,
        ["status"] = (q, v) => EDocument.Statuses.All.Contains(v) ? q.Where(d => d.Status == v) : null,
        ["kind"] = (q, v) => EDocument.Kinds.All.Contains(v) ? q.Where(d => d.Kind == v) : null,
    };

    protected override IQueryable<EDocument> Load(IQueryable<EDocument> source) => source.Include(d => d.Events);

    protected override IOrderedQueryable<EDocument> Order(IQueryable<EDocument> source) => source.OrderByDescending(d => d.CreatedAt);

    protected override IReadOnlyCollection<string>? SortKeys { get; } = WithDescending("number", "issueDate", "status", "receiverName", "grossTotal", "createdAt");

    protected override IOrderedQueryable<EDocument> Order(IQueryable<EDocument> source, string? sort)
    {
        bool desc = sort?.StartsWith('-') == true;
        return sort?.TrimStart('-') switch
        {
            "number" => By(source, d => d.Number, desc),
            "issueDate" => By(source, d => d.IssueDate, desc).ThenByDescending(d => d.CreatedAt),
            "status" => By(source, d => d.Status, desc).ThenByDescending(d => d.CreatedAt),
            "receiverName" => By(source, d => d.ReceiverName, desc).ThenByDescending(d => d.CreatedAt),
            "grossTotal" => By(source, d => d.GrossTotal, desc).ThenByDescending(d => d.CreatedAt),
            "createdAt" => By(source, d => d.CreatedAt, desc),
            _ => Order(source),
        };
    }

    protected override IQueryable<EDocument> Search(IQueryable<EDocument> source, string term) =>
        source.Where(d => d.Number.StartsWith(term) || (d.InvoiceNumber != null && d.InvoiceNumber.Contains(term))
            || (d.ReceiverName != null && d.ReceiverName.Contains(term)) || (d.ReceiverTaxNumber != null && d.ReceiverTaxNumber.StartsWith(term)));

    protected override Task BeforeDeleteAsync(EDocument entity, CancellationToken cancellationToken) =>
        throw new RecordConflictException(EDocumentMessages.ReadOnly);

    protected override async Task AppliedAsync(EDocument entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        if (!isNew)
        {
            if (!Context.Gate.IsOpen || Context.Gate.Effect is not { } effect)
            {
                throw new RecordConflictException(EDocumentMessages.ReadOnly);
            }

            await effect(Context, entity, cancellationToken);
            return;
        }

        if (Context.EDocumentDrafts.Draft is not { } draft)
        {
            throw new RecordConflictException(EDocumentMessages.ReadOnly);
        }

        await CreateFromInvoiceAsync(entity, draft, cancellationToken);
    }

    private async Task CreateFromInvoiceAsync(EDocument entity, EDocumentDraft draft, CancellationToken cancellationToken)
    {
        Guid invoiceId = entity.InvoiceId;
        Invoice? invoice = await Context.Data.Set<Invoice>().AsNoTracking().Include(i => i.Lines).SingleOrDefaultAsync(i => i.Id == invoiceId, cancellationToken);
        if (invoice is null)
        {
            throw new RecordValidationException([new RecordFieldError("invoiceId", EDocumentMessages.InvoiceNotFound)]);
        }

        // Belgenin şirketi faturanın şirketidir; istekten gelen değer kullanılmaz.
        if (entity.CompanyId != invoice.CompanyId)
        {
            throw new RecordValidationException([new RecordFieldError(CompanyField, ServerMessages.Record.CompanyDenied)]);
        }

        IReadOnlyList<EDocumentIssue> issues = EDocumentRules.Check(EDocumentWorkflow.CandidateOf(invoice));
        if (issues.Count > 0)
        {
            throw new RecordValidationException([.. issues.Select(EDocumentWorkflow.ToFieldError)]);
        }

        Guid id = entity.Id;
        List<string> statuses = await Context.Data.Set<EDocument>().Where(d => d.InvoiceId == invoiceId && d.Id != id).Select(d => d.Status).ToListAsync(cancellationToken);
        if (statuses.Any(EDocumentRules.IsActive))
        {
            throw new RecordConflictException(EDocumentMessages.ActiveExists);
        }

        Guid companyId = invoice.CompanyId;
        EDocumentProfile? profile = await Context.Data.Set<EDocumentProfile>().SingleOrDefaultAsync(p => p.CompanyId == companyId, cancellationToken);
        if (profile is null)
        {
            throw new RecordValidationException([new RecordFieldError(CompanyField, EDocumentMessages.ProfileMissing)]);
        }

        IEDocumentProvider provider = Context.EDocumentProviders.Find(profile.Provider)
            ?? throw new RecordValidationException([new RecordFieldError("provider", EDocumentMessages.ProviderUnknown)]);

        string kind = EDocumentRules.KindFor(profile.EInvoiceEnabled, draft.Lookup.IsEInvoiceUser);
        string? scenario = kind == EDocument.Kinds.EInvoice ? draft.Scenario ?? profile.DefaultScenario : null;
        int year = invoice.InvoiceDate.Year;
        long last = kind == EDocument.Kinds.EInvoice ? profile.InvoiceLastSequence : profile.ArchiveLastSequence;
        int lastYear = kind == EDocument.Kinds.EInvoice ? profile.InvoiceCounterYear : profile.ArchiveCounterYear;
        if (lastYear == year && last >= EDocumentRules.MaxSequence)
        {
            throw new RecordConflictException(EDocumentMessages.SequenceExhausted);
        }

        // Numaranın yılı fatura tarihinin yılıdır. Sayaç ileri yıla geçtikten sonra önceki yıla ait bir fatura gönderilirse sayaç geri alınmaz:
        // o yılın sıradaki numarası, şirket kilidi altında, o yılın verilmiş son numarasından bulunur.
        string? pastYearNumber = null;
        if (year < lastYear)
        {
            string head = (kind == EDocument.Kinds.EInvoice ? profile.InvoicePrefix : profile.ArchivePrefix) + year.ToString("D4", CultureInfo.InvariantCulture);
            Guid numberCompanyId = invoice.CompanyId;
            string? highest = await Context.Data.Set<EDocument>().AsNoTracking()
                .Where(d => d.CompanyId == numberCompanyId && d.Number.StartsWith(head)).MaxAsync(d => (string?)d.Number, cancellationToken);
            long next = highest is null ? 1 : long.Parse(highest.AsSpan(head.Length), NumberStyles.None, CultureInfo.InvariantCulture) + 1;
            if (next > EDocumentRules.MaxSequence)
            {
                throw new RecordConflictException(EDocumentMessages.SequenceExhausted);
            }

            pastYearNumber = EDocumentRules.FormatNumber(head[..EDocumentRules.PrefixLength], year, next);
        }

        // Alıcının ili fatura anlık görüntüsünde yoktur; firma kartından okunur (yoksa boş kalır).
        Guid accountId = invoice.AccountId;
        string? receiverCity = await (
            from account in Context.Data.Set<Account>().AsNoTracking()
            join party in Context.Data.Set<Party>().AsNoTracking() on account.PartyId equals party.Id
            where account.Id == accountId
            select party.City).FirstOrDefaultAsync(cancellationToken);

        TenantDay now = await Context.Clock.GetAsync(cancellationToken);
        entity.InvoiceNumber = invoice.Number;
        entity.Kind = kind;
        entity.Scenario = scenario;
        entity.Ettn = Guid.NewGuid();
        entity.Number = pastYearNumber ?? profile.TakeNumber(kind, year);
        entity.Provider = provider.Name;
        entity.IsSimulation = provider.IsSimulation;
        entity.IssueDate = invoice.InvoiceDate;
        entity.Currency = invoice.Currency;
        entity.GrossTotal = invoice.GrossTotal;
        entity.ReceiverName = invoice.AccountName;
        entity.ReceiverTaxNumber = invoice.TaxNumber;
        entity.ReceiverAlias = kind == EDocument.Kinds.EInvoice ? draft.Lookup.Alias : null;

        UblInvoice ubl = new(
            EDocumentRules.ProfileId(kind, scenario), entity.Number, entity.Ettn, invoice.InvoiceDate,
            TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(now.UtcNow, now.Zone).DateTime), invoice.Currency, invoice.ExchangeRate, invoice.ExchangeRateDate,
            new UblParty(profile.SellerName, profile.TaxNumber, profile.TaxOffice, profile.Address, profile.District, profile.City, profile.EInvoiceEnabled ? profile.SenderAlias : null),
            new UblParty(invoice.AccountName!, invoice.TaxNumber!, invoice.TaxOffice, invoice.Address, null, receiverCity, entity.ReceiverAlias),
            [.. invoice.Lines.OrderBy(l => l.Position).Select(l => new UblLine(
                l.Position, l.Name, l.Description, l.Quantity, l.UnitName, l.UnitPrice, l.DiscountPercent, l.TaxRatePercent, l.Net, l.Tax, l.Gross))],
            invoice.NetTotal, invoice.TaxTotal, invoice.GrossTotal,
            provider.IsSimulation ? ["SİMÜLASYON: bu belge test amaçlıdır, hukuki değeri yoktur."] : []);
        entity.Xml = UblTrInvoiceBuilder.Build(ubl);
        entity.XmlSha256 = UblTrInvoiceBuilder.Sha256(entity.Xml);
        entity.Status = EDocument.Statuses.Queued;
        entity.MoveTo(EDocument.Statuses.Queued, null, Context.CurrentUserId);
    }
}
