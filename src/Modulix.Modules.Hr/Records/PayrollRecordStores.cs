using System.Linq.Expressions;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Modules.Hr.Domain;
using Modulix.Modules.Hr.Payroll;

namespace Modulix.Modules.Hr.Records;

// Bordro kayıt depoları (ADR-0063). Ücret kartı ve mevzuat tablosu ortak (HrRecordStore), dönem, satır ve kalem şirket kapsamlıdır
// (PayrollCompanyRecordStore). Hiçbir tür silinmez; yalnızca taslak dönemin satırı ve kalemi silinebilir. Özel alan, hassas alan ve otomasyon
// yoktur; yazma izni hr.payroll.manage, okuma hr.payroll.view'dir. Kimse kendi ücret kartını, satırını ya da kalemini yazamaz (403).

/// <summary>Bordro sunucu iletileri (<c>hr.server.payroll.*</c>, ADR-0034 §6).</summary>
internal static class PayrollMessages
{
    public static ServerMessage OwnRecord => ServerMessage.Of("hr.server.payroll.own-record", "Kendi ücret kartınız ve bordro satırınız üzerinde işlem yapamazsınız.");

    public static ServerMessage CardNoDelete => ServerMessage.Of("hr.server.payroll.card-no-delete", "Ücret kartları silinmez; kartı iptal edin.");

    public static ServerMessage CardCancelledLocked => ServerMessage.Of("hr.server.payroll.card-cancelled-locked", "İptal edilmiş ücret kartı değiştirilemez.");

    public static ServerMessage CardUsed => ServerMessage.Of("hr.server.payroll.card-used", "Kilitli bordroda kullanılan ücret kartı değiştirilemez ve iptal edilemez.");

    public static ServerMessage CardDuplicate => ServerMessage.Of("hr.server.payroll.card-duplicate", "Bu çalışanın aynı geçerlilik başlangıcıyla etkin bir ücret kartı var.");

    public static ServerMessage SetNoDelete => ServerMessage.Of("hr.server.payroll.set-no-delete", "Mevzuat tablosu kayıtları silinmez.");

    public static ServerMessage SetUsed => ServerMessage.Of("hr.server.payroll.set-used", "Kilitli bir bordro döneminde kullanılan mevzuat tablosu kaydı değiştirilemez; yeni geçerlilik tarihli kayıt açın.");

    public static ServerMessage SetDuplicate => ServerMessage.Of("hr.server.payroll.set-duplicate", "Bu geçerlilik başlangıcıyla bir mevzuat tablosu kaydı zaten var.");

    public static ServerMessage SetFirstOfMonth => ServerMessage.Of("hr.server.payroll.set-first-of-month", "Geçerlilik başlangıcı ayın ilk günü olmalıdır.");

    public static ServerMessage SetDiscount => ServerMessage.Of("hr.server.payroll.set-discount", "İşveren indirimi işveren SGK oranından büyük olamaz.");

    public static ServerMessage PeriodNoDelete => ServerMessage.Of("hr.server.payroll.period-no-delete", "Bordro dönemleri silinmez; dönemi iptal edin.");

    public static ServerMessage PeriodDuplicate => ServerMessage.Of("hr.server.payroll.period-duplicate", "Bu şirket için bu yıl ve ayda iptal edilmemiş bir bordro dönemi zaten var.");

    public static ServerMessage CancelLaterLocked => ServerMessage.Of("hr.server.payroll.cancel-later-locked", "Aynı yıl ve şirkette sonraki bir ay kilitli; önce sonraki ayların iptal edilmesi gerekir.");

    public static ServerMessage PeriodDraftOnly => ServerMessage.Of("hr.server.payroll.period-draft-only", "Yalnızca taslak bordro dönemi değiştirilebilir.");

    public static ServerMessage PeriodLockedOnly => ServerMessage.Of("hr.server.payroll.period-locked-only", "Bu işlem yalnızca kilitli bordro döneminde yapılır.");

    public static ServerMessage AlreadyPaid => ServerMessage.Of("hr.server.payroll.already-paid", "Bu dönem zaten ödendi olarak işaretlenmiş.");

    public static ServerMessage PaidCancel => ServerMessage.Of("hr.server.payroll.paid-cancel", "Ödenmiş bordro dönemi iptal edilemez; önce ödemeyi geri alın.");

    public static ServerMessage PeriodNotFound => ServerMessage.Of("hr.server.payroll.period-not-found", "Bordro dönemi bulunamadı.");

    public static ServerMessage LineNotFound => ServerMessage.Of("hr.server.payroll.line-not-found", "Bordro satırı bulunamadı.");

    public static ServerMessage LinesDraftOnly => ServerMessage.Of("hr.server.payroll.lines-draft-only", "Bordro satırı ve kalemi yalnızca taslak dönemde eklenir, değiştirilir ve silinir.");

    public static ServerMessage LineDuplicate => ServerMessage.Of("hr.server.payroll.line-duplicate", "Bu çalışanın bu dönemde zaten bir bordro satırı var.");

    public static ServerMessage HalfStep => ServerMessage.Of("hr.server.payroll.half-step", "Gün sayısı 0,5 adımlarla girilir.");

    public static ServerMessage DaysOverMonth(int days) => ServerMessage.Of("hr.server.payroll.days-over-month", "Çalışılan, ücretli ve ücretsiz izin günlerinin toplamı ayın gün sayısını ({0}) aşamaz.", days);

    public static ServerMessage ItemLimit => ServerMessage.Of("hr.server.payroll.item-limit", "Bir bordro satırına en çok {0} kalem eklenebilir.", PayrollLineItem.MaxPerLine);

    public static ServerMessage BracketsTooLong => ServerMessage.Of("hr.server.payroll.brackets-too-long", "Gelir vergisi dilimleri çok uzun.");

    public static ServerMessage BracketsFormat => ServerMessage.Of("hr.server.payroll.brackets-format", "Gelir vergisi dilimleri [{\"upTo\": sayı, \"rate\": oran}, ...] biçiminde bir liste olmalıdır.");

    public static ServerMessage BracketsEmpty => ServerMessage.Of("hr.server.payroll.brackets-empty", "En az bir gelir vergisi dilimi gerekir.");

    public static ServerMessage BracketRate => ServerMessage.Of("hr.server.payroll.bracket-rate", "Dilim oranı 0 ile 1 arasında olmalıdır.");

    public static ServerMessage BracketLastUnbounded => ServerMessage.Of("hr.server.payroll.bracket-last-unbounded", "Son dilim sınırsız olmalıdır.");

    public static ServerMessage BracketAscending => ServerMessage.Of("hr.server.payroll.bracket-ascending", "Dilim üst sınırları artan sırada olmalıdır.");

    public static ServerMessage TemplateNotFound => ServerMessage.Of("hr.server.payroll.template-not-found", "Bu yıl için mevzuat şablonu yok.");

    public static ServerMessage ReasonRequired => ServerMessage.Of("hr.server.payroll.reason-required", "Gerekçe zorunludur.");
}

/// <summary>
/// Kilit anında hesaplanan satır sonuçlarının satır deposuna taşınması (istek ömürlü). Satır güncellemesi boru hattından geçer (izin, audit, sürüm);
/// depo, sonuçları yalnızca burada kayıtlı satıra ve yalnızca taslak dönemdeyken yazar. Kilitte kullanılan mevzuat kaydı dönem deposuna da buradan gider.
/// </summary>
internal sealed class PayrollFreeze
{
    public Guid? ParameterSetId { get; set; }

    public Dictionary<Guid, FrozenPayrollLine> Lines { get; } = [];

    /// <summary>Ödemede dönem deposuna giden özet: tamamı ödendiyse tarih ve yöntem, aksi halde boş.</summary>
    public PayrollPaymentDecision? Payment { get; set; }
}

internal sealed record PayrollPaymentDecision(DateOnly? PaidOn, string? Method);

/// <summary>Dönem durumu olmayan komut adımları (kapının "durum" değeri).</summary>
internal static class PayrollGateSteps
{
    public const string Paid = "paid";
    public const string Unpaid = "unpaid";
    public const string Journal = "journal";

    // Ödeme kaydının adımları (hr.payroll-payment).
    public const string PaymentCreate = "payment-create";
    public const string PaymentCancel = "payment-cancel";

    /// <summary>Eski tam ödeme geri alınırken geçmişte görünsün diye geri alınmış olarak açılan kayıt.</summary>
    public const string PaymentLegacy = "payment-legacy";
}

internal sealed record FrozenPayrollLine(Guid SalaryCardId, decimal MonthlyGross, PayrollResult Result);

/// <summary>Bordro alanlarının ortak yardımcıları (İK alan kalıbına eklenen şirket ve kimlik alanları).</summary>
internal static class PayrollFields
{
    public const string CompanyField = "companyId";

    /// <summary>Kaydın işletici şirketi (ADR-0008): boru hattı verilmeyen değeri aktif şirkete düşürür; oluşturulduktan sonra değişmez.</summary>
    public static RecordField<T> Company<T>(Func<T, Guid> get, Action<T, Guid> set) =>
        new(CompanyField, required: false, nullable: true, ParseId,
            e => get(e) is var value && value != Guid.Empty ? value.ToString() : null,
            (e, v) => set(e, v is Guid id ? id : Guid.Empty))
        {
            CreateOnly = true,
        };

    /// <summary>Zorunlu, yalnızca oluştururken verilen üst kayıt kimliği; varlığı depo denetler.</summary>
    public static RecordField<T> Parent<T>(string name, Func<T, Guid> get, Action<T, Guid> set) =>
        new(name, required: true, nullable: false, ParseId,
            e => get(e) is var value && value != Guid.Empty ? value.ToString() : null,
            (e, v) => set(e, v is Guid id ? id : Guid.Empty))
        {
            CreateOnly = true,
        };

    /// <summary>Gün alanı: 0 ile en çok <paramref name="max"/> arasında, 0,5 adımlı, bir ondalık basamaklı.</summary>
    public static RecordField<T> Days<T>(string name, Func<T, decimal> get, Action<T, decimal> set, decimal max) =>
        Field.Decimal<T>(name, e => get(e), (e, v) => set(e, v ?? 0m), 1, 0m, max);

    public static JsonNode? Money(decimal value) => JsonValue.Create(value);

    private static ParsedValue ParseId(JsonNode node) =>
        node.GetValueKind() == JsonValueKind.String && Guid.TryParse(node.GetValue<string>(), out Guid id) && id != Guid.Empty
            ? ParsedValue.Of(id)
            : ParsedValue.Fail(ServerMessages.Validation.RecordId);
}

/// <summary>Bordro yazma kuralları: görev ayrımı (kimse kendi ücretini yazamaz).</summary>
internal static class PayrollGuard
{
    /// <summary>Oturum kullanıcısı çalışanın kullanıcısıysa 403.</summary>
    public static async Task EnsureNotOwnAsync(HrStoreContext context, Guid employeeId, CancellationToken cancellationToken)
    {
        if (context.CurrentUserId is not { } me)
        {
            return;
        }

        if (await context.Data.Set<Employee>().AsNoTracking().AnyAsync(e => e.Id == employeeId && e.UserId == me, cancellationToken))
        {
            throw new RecordAccessDeniedException(PayrollMessages.OwnRecord);
        }
    }

    /// <summary>Kimliği verilen dönem tenant'ta (ve oturumun erişimindeki kayıtlarda) var mı; yoksa null.</summary>
    public static Task<PayrollPeriod?> FindPeriodAsync(HrStoreContext context, Guid periodId, CancellationToken cancellationToken) =>
        context.Data.Set<PayrollPeriod>().AsNoTracking().SingleOrDefaultAsync(p => p.Id == periodId, cancellationToken);
}

// ---------------------------------------------------------------------------------------------------------------------------------------------
// Ücret kartı
// ---------------------------------------------------------------------------------------------------------------------------------------------

/// <summary>
/// Ücret kartları: çalışan başına tarihli brüt ya da net aylık ücret. Aynı çalışanda aynı başlangıçla tek etkin kart olur. Silinmez; iptal yalnızca
/// <see cref="PayrollWorkflow"/> komutuyla ve kilitli bir dönemin satırında kullanılmamışsa yapılır. Kilitli bordroda kullanılan kart değişmez.
/// Kimse kendi kartını yazamaz.
/// </summary>
internal sealed class SalaryCardRecordStore(HrStoreContext context) : HrRecordStore<SalaryCard>(context)
{
    private readonly Dictionary<Guid, string> names = [];

    public override string EntityKey => HrModule.Entities.SalaryCard;

    public override bool SupportsCustomFields => false;

    protected override string ReadPermission => HrModule.Permissions.PayrollView;

    protected override string WritePermission => HrModule.Permissions.PayrollManage;

    protected override IReadOnlyList<RecordField<SalaryCard>> Fields => fields ??=
    [
        Field.Reference<SalaryCard, Employee>("employeeId", HrMessages.NotFound.Employee, c => c.EmployeeId, (c, v) => c.EmployeeId = v!.Value, required: true, createOnly: true),
        Field.Date<SalaryCard>("effectiveFrom", c => c.EffectiveFrom, (c, v) => c.EffectiveFrom = v!.Value, required: true),
        Field.Choice<SalaryCard>("kind", SalaryCard.Kinds.All, c => c.Kind, (c, v) => c.Kind = v),
        Field.Decimal<SalaryCard>("amount", c => c.Amount, (c, v) => c.Amount = v ?? 0m, 2, 0.01m, SalaryCard.MaxAmount, required: true),
        Field.Choice<SalaryCard>("currency", [SalaryCard.CurrencyTry], c => c.Currency, (c, v) => c.Currency = v),
        Field.Choice<SalaryCard>("frequency", [SalaryCard.FrequencyMonthly], c => c.Frequency, (c, v) => c.Frequency = v),
        Field.Computed<SalaryCard>("status", c => c.Status),
        Field.Computed<SalaryCard>("cancelReason", c => c.CancelReason),
        Field.Computed<SalaryCard>("employeeName", c => names.GetValueOrDefault(c.EmployeeId)),
    ];

    private IReadOnlyList<RecordField<SalaryCard>>? fields;

    protected override IReadOnlyDictionary<string, RecordFilter<SalaryCard>> Filters { get; } = new Dictionary<string, RecordFilter<SalaryCard>>
    {
        ["employeeId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(c => c.EmployeeId == id) : null,
        ["status"] = (q, v) => SalaryCard.Statuses.All.Contains(v) ? q.Where(c => c.Status == v) : null,
        ["kind"] = (q, v) => SalaryCard.Kinds.All.Contains(v) ? q.Where(c => c.Kind == v) : null,
    };

    private IQueryable<Person> People => Context.Data.Set<Person>().AsNoTracking();

    private IQueryable<Employee> Employees => Context.Data.Set<Employee>().AsNoTracking();

    protected override IOrderedQueryable<SalaryCard> Order(IQueryable<SalaryCard> source) =>
        source.OrderByDescending(c => c.EffectiveFrom).ThenByDescending(c => c.CreatedAt);

    protected override IReadOnlyCollection<string>? SortKeys { get; } = WithDescending("effectiveFrom", "amount", "status", "employee");

    protected override IOrderedQueryable<SalaryCard> Order(IQueryable<SalaryCard> source, string? sort)
    {
        bool desc = sort?.StartsWith('-') == true;
        return sort?.TrimStart('-') switch
        {
            "effectiveFrom" => By(source, c => c.EffectiveFrom, desc).ThenBy(c => c.CreatedAt),
            "amount" => By(source, c => c.Amount, desc).ThenBy(c => c.EffectiveFrom),
            "status" => By(source, c => c.Status, desc).ThenByDescending(c => c.EffectiveFrom),
            "employee" => By(source, c => Employees.Where(e => e.Id == c.EmployeeId)
                .Join(People, e => e.PersonId, p => p.Id, (e, p) => p.FirstName + " " + p.LastName).FirstOrDefault(), desc).ThenByDescending(c => c.EffectiveFrom),
            _ => Order(source),
        };
    }

    protected override IQueryable<SalaryCard> Search(IQueryable<SalaryCard> source, string term)
    {
        IQueryable<Guid> people = People.Where(p => p.FirstName.Contains(term) || p.LastName.Contains(term) || (p.FirstName + " " + p.LastName).Contains(term)).Select(p => p.Id);
        IQueryable<Guid> employees = Employees.Where(e => people.Contains(e.PersonId)).Select(e => e.Id);
        return source.Where(c => employees.Contains(c.EmployeeId));
    }

    protected override Task PrepareAsync(IReadOnlyCollection<SalaryCard> entities, CancellationToken cancellationToken) =>
        EmployeeNames.LoadAsync(Context, entities.Select(c => c.EmployeeId), names, cancellationToken);

    protected override Task BeforeDeleteAsync(SalaryCard entity, CancellationToken cancellationToken) =>
        throw new RecordConflictException(PayrollMessages.CardNoDelete);

    protected override async Task AppliedAsync(SalaryCard entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        await PayrollGuard.EnsureNotOwnAsync(Context, entity.EmployeeId, cancellationToken);

        if (!isNew && Context.Gate.IsOpen)
        {
            // Komutla gelen iptal (kapı açık): kilitli bordroda kullanılmamış, etkin kart.
            if (entity.Status == SalaryCard.Statuses.Cancelled)
            {
                throw new RecordConflictException(PayrollMessages.CardCancelledLocked);
            }

            if (await IsUsedAsync(entity.Id, cancellationToken))
            {
                throw new RecordConflictException(PayrollMessages.CardUsed);
            }

            entity.Status = SalaryCard.Statuses.Cancelled;
            entity.CancelReason = Context.Gate.Reason;
            return;
        }

        if (!isNew)
        {
            if (entity.Status == SalaryCard.Statuses.Cancelled)
            {
                throw new RecordConflictException(PayrollMessages.CardCancelledLocked);
            }

            if (await IsUsedAsync(entity.Id, cancellationToken))
            {
                throw new RecordConflictException(PayrollMessages.CardUsed);
            }
        }

        if (await Context.Data.Set<SalaryCard>().AsNoTracking().AnyAsync(
                c => c.Id != entity.Id && c.EmployeeId == entity.EmployeeId && c.EffectiveFrom == entity.EffectiveFrom && c.Status != SalaryCard.Statuses.Cancelled,
                cancellationToken))
        {
            throw new RecordValidationException([new RecordFieldError("effectiveFrom", PayrollMessages.CardDuplicate)]);
        }
    }

    private Task<bool> IsUsedAsync(Guid cardId, CancellationToken cancellationToken) =>
        Context.Data.Set<PayrollLine>().AsNoTracking().AnyAsync(
            l => l.SalaryCardId == cardId
                && Context.Data.Set<PayrollPeriod>().Any(p => p.Id == l.PeriodId && p.Status == PayrollPeriod.Statuses.Locked),
            cancellationToken);
}

// ---------------------------------------------------------------------------------------------------------------------------------------------
// Mevzuat tablosu
// ---------------------------------------------------------------------------------------------------------------------------------------------

/// <summary>
/// Yıllık mevzuat parametreleri (geçerlilik başlangıcı ayın ilk günü, tenant içinde tekil). Değerler koda yazılmaz; kullanıcı şablonla açar ve düzenler.
/// Kilitli bir dönemde kullanılan kayıt değişmez (yeni geçerlilik tarihli kayıt açılır). Silinmez.
/// </summary>
internal sealed class PayrollParameterSetRecordStore(HrStoreContext context) : HrRecordStore<PayrollParameterSet>(context)
{
    private static readonly JsonSerializerOptions BracketJson = new(JsonSerializerDefaults.Web);

    public override string EntityKey => HrModule.Entities.PayrollParameterSet;

    public override bool SupportsCustomFields => false;

    protected override string ReadPermission => HrModule.Permissions.PayrollView;

    protected override string WritePermission => HrModule.Permissions.PayrollManage;

    protected override IReadOnlyList<RecordField<PayrollParameterSet>> Fields => fields ??=
    [
        Field.Date<PayrollParameterSet>("effectiveFrom", p => p.EffectiveFrom, (p, v) => p.EffectiveFrom = v!.Value, required: true),
        Field.Decimal<PayrollParameterSet>("minWageGross", p => p.MinWageGross, (p, v) => p.MinWageGross = v ?? 0m, 2, 0.01m, PayrollParameterSet.MaxAmount, required: true),
        Rate("sgkEmployeeRate", p => p.SgkEmployeeRate, (p, v) => p.SgkEmployeeRate = v),
        Rate("unemploymentEmployeeRate", p => p.UnemploymentEmployeeRate, (p, v) => p.UnemploymentEmployeeRate = v),
        Rate("sgkEmployerRate", p => p.SgkEmployerRate, (p, v) => p.SgkEmployerRate = v),
        Rate("employerDiscountRate", p => p.EmployerDiscountRate, (p, v) => p.EmployerDiscountRate = v),
        Rate("unemploymentEmployerRate", p => p.UnemploymentEmployerRate, (p, v) => p.UnemploymentEmployerRate = v),
        Field.Decimal<PayrollParameterSet>("sgkCeilingMultiplier", p => p.SgkCeilingMultiplier, (p, v) => p.SgkCeilingMultiplier = v ?? 0m, 4, 1m, 100m, required: true),
        Rate("stampTaxRate", p => p.StampTaxRate, (p, v) => p.StampTaxRate = v),
        new RecordField<PayrollParameterSet>("incomeTaxBrackets", required: true, nullable: false, ParseBrackets,
            p => JsonNode.Parse(p.IncomeTaxBrackets), (p, v) => p.IncomeTaxBrackets = (string)v!),
        Field.Text<PayrollParameterSet>("notes", PayrollParameterSet.NotesMaxLength, p => p.Notes, (p, v) => p.Notes = v),
    ];

    private IReadOnlyList<RecordField<PayrollParameterSet>>? fields;

    private static RecordField<PayrollParameterSet> Rate(string name, Func<PayrollParameterSet, decimal> get, Action<PayrollParameterSet, decimal> set) =>
        Field.Decimal<PayrollParameterSet>(name, p => get(p), (p, v) => set(p, v ?? 0m), 6, 0m, 1m, required: true);

    private static ParsedValue ParseBrackets(JsonNode node)
    {
        if (node is not JsonArray)
        {
            return ParsedValue.Fail(PayrollMessages.BracketsFormat);
        }

        List<IncomeTaxBracket>? brackets;
        try
        {
            brackets = node.Deserialize<List<IncomeTaxBracket>>(BracketJson);
        }
        catch (JsonException)
        {
            return ParsedValue.Fail(PayrollMessages.BracketsFormat);
        }

        if (IncomeTaxBrackets.Validate(brackets) is { } problem)
        {
            return ParsedValue.Fail(problem);
        }

        string json = IncomeTaxBrackets.Serialize(brackets!);
        return json.Length > PayrollParameterSet.BracketsMaxLength ? ParsedValue.Fail(PayrollMessages.BracketsTooLong) : ParsedValue.Of(json);
    }

    protected override IReadOnlyDictionary<string, RecordFilter<PayrollParameterSet>> Filters { get; } = new Dictionary<string, RecordFilter<PayrollParameterSet>>
    {
        ["year"] = (q, v) => int.TryParse(v, out int year) && year is >= 1900 and <= 2200 ? q.Where(p => p.EffectiveFrom.Year == year) : null,
    };

    protected override IOrderedQueryable<PayrollParameterSet> Order(IQueryable<PayrollParameterSet> source) => source.OrderByDescending(p => p.EffectiveFrom);

    protected override IQueryable<PayrollParameterSet> Search(IQueryable<PayrollParameterSet> source, string term) =>
        source.Where(p => p.Notes != null && p.Notes.Contains(term));

    protected override Task BeforeDeleteAsync(PayrollParameterSet entity, CancellationToken cancellationToken) =>
        throw new RecordConflictException(PayrollMessages.SetNoDelete);

    protected override async Task AppliedAsync(PayrollParameterSet entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        List<RecordFieldError> errors = [];
        if (entity.EffectiveFrom.Day != 1)
        {
            errors.Add(new RecordFieldError("effectiveFrom", PayrollMessages.SetFirstOfMonth));
        }

        if (entity.EmployerDiscountRate > entity.SgkEmployerRate)
        {
            errors.Add(new RecordFieldError("employerDiscountRate", PayrollMessages.SetDiscount));
        }

        if (!isNew && await Context.Data.Set<PayrollPeriod>().AsNoTracking().AnyAsync(
                p => p.ParameterSetId == entity.Id && p.Status == PayrollPeriod.Statuses.Locked, cancellationToken))
        {
            throw new RecordConflictException(PayrollMessages.SetUsed);
        }

        if (errors.Count == 0 && await Context.Data.Set<PayrollParameterSet>().AsNoTracking().AnyAsync(
                p => p.Id != entity.Id && p.EffectiveFrom == entity.EffectiveFrom, cancellationToken))
        {
            errors.Add(new RecordFieldError("effectiveFrom", PayrollMessages.SetDuplicate));
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }
    }
}

// ---------------------------------------------------------------------------------------------------------------------------------------------
// Şirket kapsamlı kayıt deposu tabanı
// ---------------------------------------------------------------------------------------------------------------------------------------------

/// <summary>
/// Şirket kapsamlı bordro kayıtlarının ortak kalıbı (Muhasebe kalıbı; <see cref="HrRecordStore{TEntity}"/> yalnızca şirketler arası ortak
/// <see cref="HrEntity"/> içindir). Liste erişilebilir şirketlerle süzülür; şirket oluştururken belirlenir ve sonra değişmez (boru hattı denetler).
/// Kaydetmez: boru hattı kaydı, audit'i ve olayı tek seferde yazar. Özel alan ve sorumlu kapsamı yoktur.
/// </summary>
internal abstract class PayrollCompanyRecordStore<TEntity>(HrStoreContext context) : IRecordStore
    where TEntity : HrCompanyScopedEntity, new()
{
    private static readonly IReadOnlyDictionary<string, RecordFilter<TEntity>> NoFilters = new Dictionary<string, RecordFilter<TEntity>>();

    private Dictionary<string, RecordField<TEntity>>? fieldsByName;

    public abstract string EntityKey { get; }

    public string FeatureKey => EntityKey;

    string? IRecordStore.CompanyField => PayrollFields.CompanyField;

    public bool SupportsCustomFields => false;

    protected abstract IReadOnlyList<RecordField<TEntity>> Fields { get; }

    protected virtual IReadOnlyDictionary<string, RecordFilter<TEntity>> Filters => NoFilters;

    protected HrStoreContext Context => context;

    private IModuleData Data => context.Data;

    private Dictionary<string, RecordField<TEntity>> FieldsByName => fieldsByName ??= Fields.ToDictionary(f => f.Name, StringComparer.Ordinal);

    public string? PermissionFor(RecordOperation operation) => operation == RecordOperation.Read ? HrModule.Permissions.PayrollView : HrModule.Permissions.PayrollManage;

    public virtual IReadOnlyList<RecordFieldError> Validate(RecordOperation operation, JsonObject values)
    {
        List<RecordFieldError> errors = [];
        foreach ((string name, JsonNode? node) in values)
        {
            if (name == RecordFields.Custom)
            {
                continue;
            }

            if (!FieldsByName.TryGetValue(name, out RecordField<TEntity>? field))
            {
                errors.Add(new RecordFieldError(name, ServerMessages.Validation.UnknownField));
            }
            else if (!field.IsOmitted(node) && field.Parse(node).Error is { } error)
            {
                errors.Add(new RecordFieldError(name, error));
            }
        }

        if (operation == RecordOperation.Create)
        {
            errors.AddRange(Fields.Where(f => f.Required && !values.ContainsKey(f.Name)).Select(f => new RecordFieldError(f.Name, ServerMessages.Validation.Required)));
        }

        return errors;
    }

    public async Task<RecordData?> FindAsync(Guid id, CancellationToken cancellationToken)
    {
        TEntity? entity = await Data.Set<TEntity>().AsNoTracking().SingleOrDefaultAsync(e => e.Id == id, cancellationToken);
        if (entity is null)
        {
            return null;
        }

        await PrepareAsync([entity], cancellationToken);
        return ToData(entity);
    }

    public async Task<RecordPage> QueryAsync(RecordQuery query, CancellationToken cancellationToken)
    {
        (IReadOnlyDictionary<string, string>? filters, string? sort) = SplitSort(query.Filters);
        IQueryable<TEntity> source = ApplyFilters(Data.Set<TEntity>().AsNoTracking(), filters);

        // Şirket kapsamı (ADR-0008): yalnızca erişilebilir şirketlerin kayıtları; null = süzgeç yok.
        if (query.Companies is { } companies)
        {
            List<Guid> ids = [.. companies];
            source = source.Where(e => ids.Contains(e.CompanyId));
        }

        if (query.Search is { } term)
        {
            source = Search(source, term);
        }

        int total = await source.CountAsync(cancellationToken);
        List<TEntity> items = await Order(source, sort).ThenBy(e => e.Id).Skip((query.Page - 1) * query.PageSize).Take(query.PageSize).ToListAsync(cancellationToken);
        await PrepareAsync(items, cancellationToken);
        return new RecordPage([.. items.Select(ToData)], query.Page, query.PageSize, total);
    }

    public async Task<RecordData> CreateAsync(JsonObject values, CancellationToken cancellationToken)
    {
        TEntity entity = new() { CreatedBy = context.CurrentUserId, UpdatedBy = context.CurrentUserId };
        await ApplyAsync(entity, values, isNew: true, cancellationToken);

        // Şirketsiz bordro kaydı olmaz: boru hattı şirket bağlamı yoksa değeri doldurmaz.
        if (entity.CompanyId == Guid.Empty)
        {
            throw new RecordValidationException([new RecordFieldError(PayrollFields.CompanyField, ServerMessages.Record.CompanyRequired)]);
        }

        Data.Set<TEntity>().Add(entity);
        await PrepareAsync([entity], cancellationToken);
        return ToData(entity);
    }

    public async Task<RecordData?> UpdateAsync(Guid id, JsonObject values, long? expectedVersion, CancellationToken cancellationToken)
    {
        TEntity? entity = await Data.Set<TEntity>().SingleOrDefaultAsync(e => e.Id == id, cancellationToken);
        if (entity is null)
        {
            return null;
        }

        EnsureVersion(entity, expectedVersion);
        await PrepareAsync([entity], cancellationToken);
        JsonObject before = ToData(entity).Values;
        await ApplyAsync(entity, values, isNew: false, cancellationToken);
        if (!JsonNode.DeepEquals(before, ToData(entity).Values))
        {
            entity.UpdatedBy = context.CurrentUserId;
            entity.Touch();
        }

        return ToData(entity);
    }

    public async Task<bool> DeleteAsync(Guid id, long? expectedVersion, CancellationToken cancellationToken)
    {
        TEntity? entity = await Data.Set<TEntity>().SingleOrDefaultAsync(e => e.Id == id, cancellationToken);
        if (entity is null)
        {
            return false;
        }

        EnsureVersion(entity, expectedVersion);
        await BeforeDeleteAsync(entity, cancellationToken);
        Data.Set<TEntity>().Remove(entity);
        return true;
    }

    /// <summary>Okunan kayıtlara saklanmayan görüntü bilgisini ekler (ör. çalışanın adı); toplu çalışır.</summary>
    protected virtual Task PrepareAsync(IReadOnlyCollection<TEntity> entities, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Kayıt silinmeden önce (silme kuralı ve bağlı kayıtlar).</summary>
    protected abstract Task BeforeDeleteAsync(TEntity entity, CancellationToken cancellationToken);

    /// <summary>Alanlar yazıldıktan sonra (çapraz alan kuralları, benzersizlik); oluşturma ve güncellemede çağrılır.</summary>
    protected abstract Task AppliedAsync(TEntity entity, JsonObject values, bool isNew, CancellationToken cancellationToken);

    protected abstract IOrderedQueryable<TEntity> Order(IQueryable<TEntity> source);

    protected virtual IReadOnlyCollection<string>? SortKeys => null;

    protected virtual IOrderedQueryable<TEntity> Order(IQueryable<TEntity> source, string? sort) => Order(source);

    protected static IReadOnlyCollection<string> WithDescending(params string[] keys) => [.. keys, .. keys.Select(k => "-" + k)];

    protected static IOrderedQueryable<TEntity> By<TKey>(IQueryable<TEntity> source, Expression<Func<TEntity, TKey>> key, bool descending) =>
        descending ? source.OrderByDescending(key) : source.OrderBy(key);

    protected abstract IQueryable<TEntity> Search(IQueryable<TEntity> source, string term);

    private (IReadOnlyDictionary<string, string>? Filters, string? Sort) SplitSort(IReadOnlyDictionary<string, string>? filters)
    {
        if (filters is null || SortKeys is not { } keys || !filters.TryGetValue("sort", out string? sort))
        {
            return (filters, null);
        }

        if (!keys.Contains(sort, StringComparer.Ordinal))
        {
            throw new RecordValidationException([new RecordFieldError("sort", ServerMessages.Validation.InvalidSort)]);
        }

        return (filters.Where(f => f.Key != "sort").ToDictionary(f => f.Key, f => f.Value), sort);
    }

    private IQueryable<TEntity> ApplyFilters(IQueryable<TEntity> source, IReadOnlyDictionary<string, string>? filters)
    {
        if (filters is null)
        {
            return source;
        }

        List<RecordFieldError> errors = [];
        foreach ((string name, string value) in filters)
        {
            if (!Filters.TryGetValue(name, out RecordFilter<TEntity>? filter))
            {
                errors.Add(new RecordFieldError(name, ServerMessages.Validation.UnknownFilter));
            }
            else if (filter(source, value) is { } filtered)
            {
                source = filtered;
            }
            else
            {
                errors.Add(new RecordFieldError(name, ServerMessages.Validation.InvalidFilterValue));
            }
        }

        return errors.Count > 0 ? throw new RecordValidationException(errors) : source;
    }

    protected RecordData ToData(TEntity entity)
    {
        JsonObject values = [];
        foreach (RecordField<TEntity> field in Fields)
        {
            values[field.Name] = field.Read(entity);
        }

        return new RecordData(EntityKey, entity.Id, entity.Version, values);
    }

    /// <summary>Yalnızca verilen alanları yazar (kısmi güncelleme). Değerler <see cref="Validate"/>'ten geçmiştir.</summary>
    private async Task ApplyAsync(TEntity entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        List<RecordFieldError> errors = [];
        foreach ((string name, JsonNode? node) in values)
        {
            if (name == RecordFields.Custom)
            {
                continue;
            }

            RecordField<TEntity> field = FieldsByName[name];
            if (field.IsOmitted(node) || field.SystemOnly)
            {
                continue;
            }

            object? value = field.Parse(node).Value;
            if (field.CreateOnly && !isNew)
            {
                if (value is not null && !JsonNode.DeepEquals(field.Read(entity), JsonValue.Create(value.ToString())))
                {
                    errors.Add(new RecordFieldError(name, ServerMessages.Validation.CreateOnly));
                }

                continue;
            }

            if (field.Exists is not null && value is Guid)
            {
                // Bu kalıpta yalnızca İK kayıt bağları (çalışan) denetlenir; Exists HrStoreContext ister.
                if (!await field.Exists(context, (Guid)value, cancellationToken))
                {
                    errors.Add(new RecordFieldError(name, field.NotFoundMessage ?? ServerMessages.Record.NotFound));
                    continue;
                }
            }

            field.Write(entity, value);
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }

        await AppliedAsync(entity, values, isNew, cancellationToken);
    }

    private static void EnsureVersion(TEntity entity, long? expectedVersion)
    {
        if (expectedVersion is { } expected && expected != entity.Version)
        {
            throw new RecordConflictException(ServerMessages.Record.ConcurrencyVersion(expected, entity.Version));
        }
    }
}

// ---------------------------------------------------------------------------------------------------------------------------------------------
// Bordro dönemi
// ---------------------------------------------------------------------------------------------------------------------------------------------

/// <summary>
/// Bordro dönemleri (yıl + ay): taslak → kilitli → iptal. Yıl ve ay yalnızca oluştururken verilir; iptal olmayanlar arasında (şirket, yıl, ay) tekildir.
/// Durum yalnızca <see cref="PayrollWorkflow"/> komutlarıyla değişir (kapı açıkken). Taslakta yalnızca not değişir. Silinmez.
/// </summary>
internal sealed class PayrollPeriodRecordStore(HrStoreContext context, PayrollFreeze freeze) : PayrollCompanyRecordStore<PayrollPeriod>(context)
{
    public override string EntityKey => HrModule.Entities.PayrollPeriod;

    protected override IReadOnlyList<RecordField<PayrollPeriod>> Fields => fields ??=
    [
        PayrollFields.Company<PayrollPeriod>(p => p.CompanyId, (p, v) => p.CompanyId = v),
        Field.Integer<PayrollPeriod>("year", p => p.Year, (p, v) => p.Year = v ?? 0, 2000, 2100, required: true, createOnly: true),
        Field.Integer<PayrollPeriod>("month", p => p.Month, (p, v) => p.Month = v ?? 0, 1, 12, required: true, createOnly: true),
        Field.Text<PayrollPeriod>("notes", PayrollPeriod.NotesMaxLength, p => p.Notes, (p, v) => p.Notes = v),
        Field.Computed<PayrollPeriod>("status", p => p.Status),
        Field.Computed<PayrollPeriod>("lockedAt", p => p.LockedAt?.ToString("O")),
        Field.Computed<PayrollPeriod>("lockedByUserId", p => p.LockedByUserId?.ToString()),
        Field.Computed<PayrollPeriod>("parameterSetId", p => p.ParameterSetId?.ToString()),
        Field.Computed<PayrollPeriod>("cancelReason", p => p.CancelReason),
        Field.Computed<PayrollPeriod>("paidOn", p => p.PaidOn?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)),
        Field.Computed<PayrollPeriod>("paymentMethod", p => p.PaymentMethod),
        Field.Computed<PayrollPeriod>("paymentUndoReason", p => p.PaymentUndoReason),
        Field.Computed<PayrollPeriod>("paymentRevision", p => p.PaymentRevision),
        Field.Computed<PayrollPeriod>("journalRequestedAt", p => p.JournalRequestedAt?.ToString("O")),
    ];

    private IReadOnlyList<RecordField<PayrollPeriod>>? fields;

    protected override IReadOnlyDictionary<string, RecordFilter<PayrollPeriod>> Filters { get; } = new Dictionary<string, RecordFilter<PayrollPeriod>>
    {
        ["status"] = (q, v) => v.Split(',') is var statuses && statuses.All(PayrollPeriod.Statuses.All.Contains) ? q.Where(p => statuses.Contains(p.Status)) : null,
        ["year"] = (q, v) => int.TryParse(v, out int year) && year is >= 2000 and <= 2100 ? q.Where(p => p.Year == year) : null,
        ["month"] = (q, v) => int.TryParse(v, out int month) && month is >= 1 and <= 12 ? q.Where(p => p.Month == month) : null,
    };

    protected override IOrderedQueryable<PayrollPeriod> Order(IQueryable<PayrollPeriod> source) =>
        source.OrderByDescending(p => p.Year).ThenByDescending(p => p.Month).ThenByDescending(p => p.CreatedAt);

    protected override IReadOnlyCollection<string>? SortKeys { get; } = WithDescending("period", "status");

    protected override IOrderedQueryable<PayrollPeriod> Order(IQueryable<PayrollPeriod> source, string? sort)
    {
        bool desc = sort?.StartsWith('-') == true;
        return sort?.TrimStart('-') switch
        {
            "period" => desc
                ? source.OrderByDescending(p => p.Year).ThenByDescending(p => p.Month)
                : source.OrderBy(p => p.Year).ThenBy(p => p.Month),
            "status" => By(source, p => p.Status, desc).ThenByDescending(p => p.Year).ThenByDescending(p => p.Month),
            _ => Order(source),
        };
    }

    protected override IQueryable<PayrollPeriod> Search(IQueryable<PayrollPeriod> source, string term) =>
        source.Where(p => p.Notes != null && p.Notes.Contains(term));

    protected override Task BeforeDeleteAsync(PayrollPeriod entity, CancellationToken cancellationToken) =>
        throw new RecordConflictException(PayrollMessages.PeriodNoDelete);

    protected override async Task AppliedAsync(PayrollPeriod entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        if (!isNew && Context.Gate.IsOpen)
        {
            await ApplyDecisionAsync(entity, cancellationToken);
            return;
        }

        if (!isNew)
        {
            if (entity.Status != PayrollPeriod.Statuses.Draft)
            {
                throw new RecordConflictException(PayrollMessages.PeriodDraftOnly);
            }

            return;
        }

        if (await Context.Data.Set<PayrollPeriod>().AsNoTracking().AnyAsync(
                p => p.CompanyId == entity.CompanyId && p.Year == entity.Year && p.Month == entity.Month && p.Status != PayrollPeriod.Statuses.Cancelled,
                cancellationToken))
        {
            throw new RecordValidationException([new RecordFieldError("month", PayrollMessages.PeriodDuplicate)]);
        }
    }

    /// <summary>Komutla gelen değişiklik (kapı açık): kilit, iptal, ödeme, ödemeyi geri alma ve fiş üretme.</summary>
    private async Task ApplyDecisionAsync(PayrollPeriod entity, CancellationToken cancellationToken)
    {
        if (Context.Gate.Status is not { } status)
        {
            return;
        }

        switch (status)
        {
            case PayrollPeriod.Statuses.Locked:
                if (entity.Status != PayrollPeriod.Statuses.Draft)
                {
                    throw new RecordConflictException(PayrollMessages.PeriodDraftOnly);
                }

                entity.LockedAt = DateTimeOffset.UtcNow;
                entity.LockedByUserId = Context.CurrentUserId;
                entity.ParameterSetId = freeze.ParameterSetId;
                break;
            case PayrollPeriod.Statuses.Cancelled:
                if (entity.Status == PayrollPeriod.Statuses.Cancelled)
                {
                    throw new RecordConflictException(PayrollMessages.PeriodDraftOnly);
                }

                // Kümülatif matrah zinciri: kilitli bir dönem, sonraki bir ay hâlâ kilitliyken iptal edilemez. Taslak iptali serbesttir.
                if (entity.Status == PayrollPeriod.Statuses.Locked && await Context.Data.Set<PayrollPeriod>().AsNoTracking().AnyAsync(
                        p => p.CompanyId == entity.CompanyId && p.Year == entity.Year && p.Month > entity.Month && p.Status == PayrollPeriod.Statuses.Locked,
                        cancellationToken))
                {
                    throw new RecordConflictException(PayrollMessages.CancelLaterLocked);
                }

                // Kısmi ödeme de iptali engeller (PaidOn yalnız tamamı ödenince doludur).
                if (entity.PaidOn is not null || await Context.Data.Set<PayrollPayment>().AsNoTracking().AnyAsync(
                        p => p.PeriodId == entity.Id && p.Status == PayrollPayment.Statuses.Active, cancellationToken))
                {
                    throw new RecordConflictException(PayrollMessages.PaidCancel);
                }

                entity.CancelReason = Context.Gate.Reason;
                break;
            // Aşağıdaki üç adım dönemin durumunu değiştirmez (ödenmiş dönem kilitli kalır).
            case PayrollGateSteps.Paid:
                EnsureLocked(entity);
                if (entity.PaidOn is not null || freeze.Payment is not { } payment)
                {
                    throw new RecordConflictException(PayrollMessages.AlreadyPaid);
                }

                entity.PaidOn = payment.PaidOn;
                entity.PaymentMethod = payment.Method;
                entity.PaymentUndoReason = null;
                entity.PaymentRevision++;
                return;
            case PayrollGateSteps.Unpaid:
                EnsureLocked(entity);
                // Geri alınan ödeme kalanı yeniden açar: dönem artık tam ödenmiş değildir.
                entity.PaidOn = null;
                entity.PaymentMethod = null;
                entity.PaymentUndoReason = Context.Gate.Reason;
                entity.PaymentRevision++;
                return;
            case PayrollGateSteps.Journal:
                EnsureLocked(entity);
                entity.JournalRequestedAt = DateTimeOffset.UtcNow;
                return;
            default:
                return;
        }

        entity.Status = status;
    }

    private static void EnsureLocked(PayrollPeriod entity)
    {
        if (entity.Status != PayrollPeriod.Statuses.Locked)
        {
            throw new RecordConflictException(PayrollMessages.PeriodLockedOnly);
        }
    }
}

// ---------------------------------------------------------------------------------------------------------------------------------------------
// Bordro satırı
// ---------------------------------------------------------------------------------------------------------------------------------------------

/// <summary>
/// Bordro satırları (dönem + çalışan tekil). Satır yalnızca taslak dönemde eklenir, değiştirilir ve silinir; şirket dönemden kopyalanır. Gün girdileri
/// 0,5 adımlıdır ve toplamı ayın gün sayısını aşamaz. Ücret ve hesap sonuçları yalnızca kilitte (<see cref="PayrollFreeze"/>) yazılır. Kimse kendi satırını
/// yazamaz.
/// </summary>
internal sealed class PayrollLineRecordStore(HrStoreContext context, PayrollFreeze freeze) : PayrollCompanyRecordStore<PayrollLine>(context)
{
    private readonly Dictionary<Guid, string> names = [];

    public override string EntityKey => HrModule.Entities.PayrollLine;

    protected override IReadOnlyList<RecordField<PayrollLine>> Fields => fields ??=
    [
        PayrollFields.Company<PayrollLine>(l => l.CompanyId, (l, v) => l.CompanyId = v),
        PayrollFields.Parent<PayrollLine>("periodId", l => l.PeriodId, (l, v) => l.PeriodId = v),
        Field.Reference<PayrollLine, Employee>("employeeId", HrMessages.NotFound.Employee, l => l.EmployeeId, (l, v) => l.EmployeeId = v!.Value, required: true, createOnly: true),
        PayrollFields.Days<PayrollLine>("workedDays", l => l.WorkedDays, (l, v) => l.WorkedDays = v, 31m),
        PayrollFields.Days<PayrollLine>("paidLeaveDays", l => l.PaidLeaveDays, (l, v) => l.PaidLeaveDays = v, 31m),
        PayrollFields.Days<PayrollLine>("unpaidLeaveDays", l => l.UnpaidLeaveDays, (l, v) => l.UnpaidLeaveDays = v, 31m),
        PayrollFields.Days<PayrollLine>("overtimeHours", l => l.OvertimeHours, (l, v) => l.OvertimeHours = v, PayrollLine.MaxOvertimeHours),
        Field.Text<PayrollLine>("note", PayrollLine.NoteMaxLength, l => l.Note, (l, v) => l.Note = v),
        Field.Computed<PayrollLine>("employeeName", l => names.GetValueOrDefault(l.EmployeeId)),

        // Kilitte dondurulan ücret ve hesap sonuçları (taslakta sıfır; canlı hesap /calculation ucundadır).
        Field.Computed<PayrollLine>("salaryCardId", l => l.SalaryCardId?.ToString()),
        Field.Computed<PayrollLine>("monthlyGross", l => PayrollFields.Money(l.MonthlyGross)),
        Field.Computed<PayrollLine>("payableDays", l => PayrollFields.Money(l.PayableDays)),
        Field.Computed<PayrollLine>("grossPay", l => PayrollFields.Money(l.GrossPay)),
        Field.Computed<PayrollLine>("additionsTotal", l => PayrollFields.Money(l.AdditionsTotal)),
        Field.Computed<PayrollLine>("totalGross", l => PayrollFields.Money(l.TotalGross)),
        Field.Computed<PayrollLine>("sgkBase", l => PayrollFields.Money(l.SgkBase)),
        Field.Computed<PayrollLine>("sgkEmployee", l => PayrollFields.Money(l.SgkEmployee)),
        Field.Computed<PayrollLine>("unemploymentEmployee", l => PayrollFields.Money(l.UnemploymentEmployee)),
        Field.Computed<PayrollLine>("gvBase", l => PayrollFields.Money(l.GvBase)),
        Field.Computed<PayrollLine>("cumulativeGvBase", l => PayrollFields.Money(l.CumulativeGvBase)),
        Field.Computed<PayrollLine>("minWageGvBase", l => PayrollFields.Money(l.MinWageGvBase)),
        Field.Computed<PayrollLine>("cumulativeMinWageBase", l => PayrollFields.Money(l.CumulativeMinWageBase)),
        Field.Computed<PayrollLine>("incomeTax", l => PayrollFields.Money(l.IncomeTax)),
        Field.Computed<PayrollLine>("incomeTaxExemption", l => PayrollFields.Money(l.IncomeTaxExemption)),
        Field.Computed<PayrollLine>("stampTax", l => PayrollFields.Money(l.StampTax)),
        Field.Computed<PayrollLine>("stampTaxExemption", l => PayrollFields.Money(l.StampTaxExemption)),
        Field.Computed<PayrollLine>("deductionsTotal", l => PayrollFields.Money(l.DeductionsTotal)),
        Field.Computed<PayrollLine>("netPay", l => PayrollFields.Money(l.NetPay)),
        Field.Computed<PayrollLine>("sgkEmployer", l => PayrollFields.Money(l.SgkEmployer)),
        Field.Computed<PayrollLine>("unemploymentEmployer", l => PayrollFields.Money(l.UnemploymentEmployer)),
        Field.Computed<PayrollLine>("employerCost", l => PayrollFields.Money(l.EmployerCost)),
    ];

    private IReadOnlyList<RecordField<PayrollLine>>? fields;

    protected override IReadOnlyDictionary<string, RecordFilter<PayrollLine>> Filters { get; } = new Dictionary<string, RecordFilter<PayrollLine>>
    {
        ["periodId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(l => l.PeriodId == id) : null,
        ["employeeId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(l => l.EmployeeId == id) : null,
    };

    private IQueryable<Person> People => Context.Data.Set<Person>().AsNoTracking();

    private IQueryable<Employee> Employees => Context.Data.Set<Employee>().AsNoTracking();

    protected override IOrderedQueryable<PayrollLine> Order(IQueryable<PayrollLine> source) => source.OrderBy(l => l.CreatedAt);

    protected override IReadOnlyCollection<string>? SortKeys { get; } = WithDescending("employee", "createdAt");

    protected override IOrderedQueryable<PayrollLine> Order(IQueryable<PayrollLine> source, string? sort)
    {
        bool desc = sort?.StartsWith('-') == true;
        return sort?.TrimStart('-') switch
        {
            "createdAt" => By(source, l => l.CreatedAt, desc),
            "employee" => By(source, l => Employees.Where(e => e.Id == l.EmployeeId)
                .Join(People, e => e.PersonId, p => p.Id, (e, p) => p.FirstName + " " + p.LastName).FirstOrDefault(), desc).ThenBy(l => l.CreatedAt),
            _ => Order(source),
        };
    }

    protected override IQueryable<PayrollLine> Search(IQueryable<PayrollLine> source, string term)
    {
        IQueryable<Guid> people = People.Where(p => p.FirstName.Contains(term) || p.LastName.Contains(term) || (p.FirstName + " " + p.LastName).Contains(term)).Select(p => p.Id);
        IQueryable<Guid> employees = Employees.Where(e => people.Contains(e.PersonId)).Select(e => e.Id);
        return source.Where(l => employees.Contains(l.EmployeeId));
    }

    protected override Task PrepareAsync(IReadOnlyCollection<PayrollLine> entities, CancellationToken cancellationToken) =>
        EmployeeNames.LoadAsync(Context, entities.Select(l => l.EmployeeId), names, cancellationToken);

    protected override async Task BeforeDeleteAsync(PayrollLine entity, CancellationToken cancellationToken)
    {
        PayrollPeriod period = await PeriodAsync(entity.PeriodId, cancellationToken);
        if (period.Status != PayrollPeriod.Statuses.Draft)
        {
            throw new RecordConflictException(PayrollMessages.LinesDraftOnly);
        }

        await PayrollGuard.EnsureNotOwnAsync(Context, entity.EmployeeId, cancellationToken);
        Context.Data.Set<PayrollLineItem>().RemoveRange(await Context.Data.Set<PayrollLineItem>().Where(i => i.LineId == entity.Id).ToListAsync(cancellationToken));
    }

    protected override async Task AppliedAsync(PayrollLine entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        PayrollPeriod period = await PeriodAsync(entity.PeriodId, cancellationToken, field: "periodId");
        if (period.Status != PayrollPeriod.Statuses.Draft)
        {
            throw new RecordConflictException(PayrollMessages.LinesDraftOnly);
        }

        await PayrollGuard.EnsureNotOwnAsync(Context, entity.EmployeeId, cancellationToken);
        entity.CompanyId = period.CompanyId;

        // Kilit: sonuçlar hesaplayıcıdan gelir ve yalnızca kayıtlı satıra yazılır.
        if (!isNew && freeze.Lines.TryGetValue(entity.Id, out FrozenPayrollLine? frozen))
        {
            Freeze(entity, frozen);
            return;
        }

        List<RecordFieldError> errors = [];
        foreach (string name in new[] { "workedDays", "paidLeaveDays", "unpaidLeaveDays", "overtimeHours" })
        {
            if (values.ContainsKey(name) && Value(entity, name) * 2m != decimal.Truncate(Value(entity, name) * 2m))
            {
                errors.Add(new RecordFieldError(name, PayrollMessages.HalfStep));
            }
        }

        int daysInMonth = DateTime.DaysInMonth(period.Year, period.Month);
        if (entity.WorkedDays + entity.PaidLeaveDays + entity.UnpaidLeaveDays > daysInMonth)
        {
            errors.Add(new RecordFieldError("workedDays", PayrollMessages.DaysOverMonth(daysInMonth)));
        }

        if (isNew && await Context.Data.Set<PayrollLine>().AsNoTracking().AnyAsync(
                l => l.PeriodId == entity.PeriodId && l.EmployeeId == entity.EmployeeId, cancellationToken))
        {
            errors.Add(new RecordFieldError("employeeId", PayrollMessages.LineDuplicate));
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }
    }

    private static decimal Value(PayrollLine line, string name) => name switch
    {
        "workedDays" => line.WorkedDays,
        "paidLeaveDays" => line.PaidLeaveDays,
        "unpaidLeaveDays" => line.UnpaidLeaveDays,
        _ => line.OvertimeHours,
    };

    private static void Freeze(PayrollLine line, FrozenPayrollLine frozen)
    {
        PayrollResult r = frozen.Result;
        line.SalaryCardId = frozen.SalaryCardId;
        line.MonthlyGross = frozen.MonthlyGross;
        line.PayableDays = r.PayableDays;
        line.GrossPay = r.GrossPay;
        line.AdditionsTotal = r.AdditionsTotal;
        line.TotalGross = r.TotalGross;
        line.SgkBase = r.SgkBase;
        line.SgkEmployee = r.SgkEmployee;
        line.UnemploymentEmployee = r.UnemploymentEmployee;
        line.GvBase = r.GvBase;
        line.CumulativeGvBase = r.CumulativeGvBase;
        line.MinWageGvBase = r.MinWageGvBase;
        line.CumulativeMinWageBase = r.CumulativeMinWageBase;
        line.IncomeTax = r.IncomeTax;
        line.IncomeTaxExemption = r.IncomeTaxExemption;
        line.StampTax = r.StampTax;
        line.StampTaxExemption = r.StampTaxExemption;
        line.DeductionsTotal = r.DeductionsTotal;
        line.NetPay = r.NetPay;
        line.SgkEmployer = r.SgkEmployer;
        line.UnemploymentEmployer = r.UnemploymentEmployer;
        line.EmployerCost = r.EmployerCost;
    }

    private async Task<PayrollPeriod> PeriodAsync(Guid periodId, CancellationToken cancellationToken, string? field = null) =>
        await PayrollGuard.FindPeriodAsync(Context, periodId, cancellationToken)
        ?? (field is null
            ? throw new RecordConflictException(PayrollMessages.PeriodNotFound)
            : throw new RecordValidationException([new RecordFieldError(field, PayrollMessages.PeriodNotFound)]));
}

// ---------------------------------------------------------------------------------------------------------------------------------------------
// Bordro kalemi
// ---------------------------------------------------------------------------------------------------------------------------------------------

/// <summary>
/// Bordro kalemleri: ek ödeme (brüte eklenir) ya da kesinti (netten düşer). Kalem yalnızca taslak dönemde eklenir, değiştirilir ve silinir; satır başına
/// en çok <see cref="PayrollLineItem.MaxPerLine"/> kalem. Şirket satırdan kopyalanır. Kimse kendi satırının kalemini yazamaz.
/// </summary>
internal sealed class PayrollLineItemRecordStore(HrStoreContext context) : PayrollCompanyRecordStore<PayrollLineItem>(context)
{
    public override string EntityKey => HrModule.Entities.PayrollLineItem;

    protected override IReadOnlyList<RecordField<PayrollLineItem>> Fields => fields ??=
    [
        PayrollFields.Company<PayrollLineItem>(i => i.CompanyId, (i, v) => i.CompanyId = v),
        PayrollFields.Parent<PayrollLineItem>("lineId", i => i.LineId, (i, v) => i.LineId = v),
        Field.Choice<PayrollLineItem>("kind", PayrollLineItem.Kinds.All, i => i.Kind, (i, v) => i.Kind = v),
        Field.Text<PayrollLineItem>("description", PayrollLineItem.DescriptionMaxLength, i => i.Description, (i, v) => i.Description = v!, required: true),
        Field.Decimal<PayrollLineItem>("amount", i => i.Amount, (i, v) => i.Amount = v ?? 0m, 2, 0m, PayrollLineItem.MaxAmount, required: true),
    ];

    private IReadOnlyList<RecordField<PayrollLineItem>>? fields;

    protected override IReadOnlyDictionary<string, RecordFilter<PayrollLineItem>> Filters => filters ??= new Dictionary<string, RecordFilter<PayrollLineItem>>
    {
        ["lineId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(i => i.LineId == id) : null,
        ["periodId"] = (q, v) => FilterValue.Id(v) is { } id
            ? q.Where(i => Context.Data.Set<PayrollLine>().Any(l => l.Id == i.LineId && l.PeriodId == id))
            : null,
        ["kind"] = (q, v) => PayrollLineItem.Kinds.All.Contains(v) ? q.Where(i => i.Kind == v) : null,
    };

    private IReadOnlyDictionary<string, RecordFilter<PayrollLineItem>>? filters;

    protected override IOrderedQueryable<PayrollLineItem> Order(IQueryable<PayrollLineItem> source) => source.OrderBy(i => i.CreatedAt);

    protected override IQueryable<PayrollLineItem> Search(IQueryable<PayrollLineItem> source, string term) =>
        source.Where(i => i.Description.Contains(term));

    protected override async Task BeforeDeleteAsync(PayrollLineItem entity, CancellationToken cancellationToken) =>
        await EnsureWritableAsync(entity.LineId, cancellationToken);

    protected override async Task AppliedAsync(PayrollLineItem entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        PayrollLine line = await EnsureWritableAsync(entity.LineId, cancellationToken, field: "lineId");
        entity.CompanyId = line.CompanyId;

        if (isNew && await Context.Data.Set<PayrollLineItem>().AsNoTracking().CountAsync(i => i.LineId == entity.LineId, cancellationToken) >= PayrollLineItem.MaxPerLine)
        {
            throw new RecordValidationException([new RecordFieldError("lineId", PayrollMessages.ItemLimit)]);
        }
    }

    /// <summary>Satır ve dönem bulunmalı, dönem taslak olmalı ve satır oturum kullanıcısının kendisinin olmamalı.</summary>
    private async Task<PayrollLine> EnsureWritableAsync(Guid lineId, CancellationToken cancellationToken, string? field = null)
    {
        PayrollLine? line = await Context.Data.Set<PayrollLine>().AsNoTracking().SingleOrDefaultAsync(l => l.Id == lineId, cancellationToken);
        PayrollPeriod? period = line is null ? null : await PayrollGuard.FindPeriodAsync(Context, line.PeriodId, cancellationToken);

        // Satır ya da dönemi göremeyen için satır yoktur (başka şirketin satırının varlığı sızmaz).
        if (line is null || period is null)
        {
            throw field is null
                ? new RecordConflictException(PayrollMessages.LineNotFound)
                : new RecordValidationException([new RecordFieldError(field, PayrollMessages.LineNotFound)]);
        }

        if (period.Status != PayrollPeriod.Statuses.Draft)
        {
            throw new RecordConflictException(PayrollMessages.LinesDraftOnly);
        }

        await PayrollGuard.EnsureNotOwnAsync(Context, line.EmployeeId, cancellationToken);
        return line;
    }
}
