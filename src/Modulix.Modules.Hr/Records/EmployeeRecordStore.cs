using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Credentials;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Hr.Domain;

namespace Modulix.Modules.Hr.Records;

/// <summary>
/// Çalışan kartları (ADR-0042 K2, dilim 1). Kişi yalnızca oluştururken seçilir ve bir kişinin tek kartı olur; ad, iş e-postası ve iş telefonu
/// kişi kaydından okunur (yalnızca okunur hesaplanan alanlar: rehber ve organizasyon şeması tek istekle çizilir). Sicil numarası, bağlı
/// kullanıcı ve T.C. kimlik numarası verilirse tenant içinde benzersizdir. Yönetici başka bir çalışandır, kendisi ya da astı olamaz.
/// "Ayrıldı" durumunda ayrılış tarihi zorunludur ve işe giriş tarihinden önce olamaz. Kart silinmez (K9). Unvan, departman, yönetici ve çalışma şekli
/// değişiklikleri görev geçmişine dönem olarak yazılır (<see cref="EmployeePositions"/>, bölüm 20).
/// <para>Kayıt kapsamı (ADR-0082): kartın sahibi bağlı kullanıcı hesabıdır (<c>userId</c>); hesabı olmayan kart yalnız "Tümü" kapsamında görünür.
/// Kart paylaşılamaz. Hesap bağlamak ya da değiştirmek güncelleme kapsamının "Tümü" olmasını ister (yoksa kart başkasının kapsamına taşınabilir).
/// Rehber ve organizasyon şeması ayrı, dar alanlı uçlardan okur. Bütünlük okumaları (tekillik, yönetici döngüsü, diğer İK depoları) kapsamsızdır.</para>
/// </summary>
internal sealed partial class EmployeeRecordStore(HrStoreContext context)
    : HrRecordStore<Employee>(context), IRecordLabelProvider, ICredentialOwnerAccess
{
    /// <summary>Yönetici zincirinde en çok bu kadar basamak izlenir (döngü denetimi; gerçek şemalarda derinlik çok daha azdır).</summary>
    private const int MaxChainDepth = 100;

    /// <summary>Alan yetkisiyle gizlenebilecek, aramada kullanılan alanlar.</summary>
    private static readonly IReadOnlySet<string> SearchableContactFields = new HashSet<string> { "email", "phone", "jobTitle" };

    private readonly Dictionary<Guid, PersonInfo> people = [];
    private IReadOnlySet<string> hiddenFields = SearchableContactFields;
    private bool searchesBeyondScope;
    private Dictionary<Guid, BusinessUnitInfo> units = [];
    private DateOnly? positionEffectiveDate;
    private string? requestedUnitName;
    private IReadOnlyDictionary<Guid, Guid> accountUnits = new Dictionary<Guid, Guid>();

    public override string EntityKey => HrModule.Entities.Employee;

    protected override string ReadPermission => HrModule.Permissions.EmployeesRead;

    protected override string WritePermission => HrModule.Permissions.EmployeesWrite;

    protected override string? OwnerFieldName => "userId";

    public override bool SupportsSharing => false;

    protected override IQueryable<Employee> ScopeToOwners(IQueryable<Employee> source, IReadOnlySet<Guid> owners) => Restrict(source, owners);

    /// <summary>Kartı sahip kümesindeki kullanıcılardan birine bağlı olan çalışanlar.</summary>
    internal static IQueryable<Employee> Restrict(IQueryable<Employee> source, IReadOnlySet<Guid> owners)
    {
        List<Guid?> ids = [.. owners.Select(id => (Guid?)id)];
        return source.Where(e => ids.Contains(e.UserId));
    }

    /// <summary>Kart güncelleme kapsamının sahip kümesi; <c>null</c> "Tümü" demektir.</summary>
    internal static Task<IReadOnlySet<Guid>?> UpdateOwnersAsync(HrStoreContext context, CancellationToken cancellationToken) =>
        context.Records.GetOwnersAsync(HrModule.Entities.Employee, RecordScopeOperation.Update, cancellationToken);

    /// <summary>Karta dosya ve not yazmak kartı güncelleme kapsamı ister (yönetici hiyerarşisi yalnız okutur, ADR-0070).</summary>
    protected override async Task<ServerMessage?> FileWriteDeniedAsync(Employee entity, CancellationToken cancellationToken) =>
        await UpdateOwnersAsync(Context, cancellationToken) is not { } owners || (entity.UserId is { } user && owners.Contains(user))
            ? null
            : ServerMessages.Record.PermissionDenied;

    /// <summary>Çalışanı başka listelerde (süreli belge, izin, zimmet) kişinin adı soyadıyla tanıtır.</summary>
    public async Task<IReadOnlyDictionary<Guid, string>> LabelsAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        Guid[] wanted = [.. ids];
        return await Context.Data.Set<Employee>().AsNoTracking().Where(e => wanted.Contains(e.Id))
            .Join(People, e => e.PersonId, p => p.Id, (e, p) => new { e.Id, Name = p.FirstName + " " + p.LastName })
            .ToDictionaryAsync(x => x.Id, x => x.Name, cancellationToken);
    }

    /// <summary>
    /// Özlük belgeleri (ADR-0079, ADR-0082): özlük izni olan, çalışan kartını kendi kayıt kapsamında gördüğü (yazmada güncelleyebildiği) kişilerin
    /// belgelerini okur ve yazar. Olmayan yalnızca kendi kartının (kullanıcısına bağlı, etkin üyelik; destek erişimi sayılmaz) belgelerini okur,
    /// hiçbirini yazamaz. Kural ve arka plan (sistem) kimliğinde kullanıcı yoktur (<see cref="Guid.Empty"/>): okuma sınırlanmaz, yoksa belge süresi
    /// işi özlük belgelerini atlar. Sorguda AsNoTracking yoktur: alt sorgudaki ayar belge sorgusunun tümüne geçer.
    /// </summary>
    public async Task<IQueryable<Guid>?> OwnerIdsAsync(RecordOperation operation, CancellationToken cancellationToken)
    {
        if (operation == RecordOperation.Read && Context.CurrentUserId == Guid.Empty)
        {
            return null;
        }

        IQueryable<Employee> cards = Context.Data.Set<Employee>();
        if (await Context.Access.HasPermissionAsync(HrModule.Permissions.EmployeesPersonal, cancellationToken))
        {
            var scope = operation == RecordOperation.Read ? RecordScopeOperation.Read : RecordScopeOperation.Update;
            return await Context.Records.GetOwnersAsync(EntityKey, scope, cancellationToken) is { } owners
                ? Restrict(cards, owners).Select(e => e.Id)
                : null;
        }

        return operation == RecordOperation.Read && Context.CurrentUserId is { } user
            && await Context.Members.IsActiveMemberAsync(user, cancellationToken)
                ? cards.Where(e => e.UserId == user).Select(e => e.Id)
                : cards.Where(e => false).Select(e => e.Id);
    }

    protected override IReadOnlyList<RecordField<Employee>> Fields => fields ??=
    [
        Field.PersonRef<Employee>("personId", HrMessages.NotFound.Person, e => e.PersonId, (e, v) => e.PersonId = v!.Value, required: true, createOnly: true),
        Field.Text<Employee>("employeeNumber", Employee.EmployeeNumberMaxLength, e => e.EmployeeNumber, (e, v) => e.EmployeeNumber = v, upperCase: true),
        Field.Member<Employee>("userId", e => e.UserId, (e, v) => e.UserId = v),
        Field.Text<Employee>("jobTitle", Employee.JobTitleMaxLength, e => e.JobTitle, (e, v) => e.JobTitle = v),
        Field.ListChoice<Employee>("departmentKey", HrModule.Lists.Department, e => e.DepartmentKey, (e, v) => e.DepartmentKey = v, required: false),

        // Core departmanı (bölüm 22); hesabı bağlı çalışanda kullanıcının departmanından alınır. Ad okunurken ağaç yoludur; yazılırsa (içe aktarma)
        // departman adına ya da ağaç yoluna göre bulunur.
        Field.Id<Employee>("businessUnitId", e => e.BusinessUnitId, (e, v) => e.BusinessUnitId = v),
        Field.Text<Employee>("businessUnitName", 400,
            e => e.BusinessUnitId is { } unit && units.TryGetValue(unit, out var info) ? info.PathNames : null, (_, v) => requestedUnitName = v),
        Field.Computed<Employee>("businessUnitFromAccount", e => JsonValue.Create(e.UserId is { } user && accountUnits.ContainsKey(user))),
        Field.Reference<Employee, Employee>("managerEmployeeId", HrMessages.NotFound.Manager, e => e.ManagerEmployeeId, (e, v) => e.ManagerEmployeeId = v),
        Field.Choice<Employee>("employmentType", Employee.EmploymentTypes.All, e => e.EmploymentType, (e, v) => e.EmploymentType = v),
        Field.Text<Employee>("workLocation", Employee.WorkLocationMaxLength, e => e.WorkLocation, (e, v) => e.WorkLocation = v),
        Field.Date<Employee>("hireDate", e => e.HireDate, (e, v) => e.HireDate = v!.Value, required: true),
        Field.Date<Employee>("terminationDate", e => e.TerminationDate, (e, v) => e.TerminationDate = v),
        Field.Choice<Employee>("status", Employee.Statuses.All, e => e.Status, (e, v) => e.Status = v),
        Field.Text<Employee>("nationalId", Employee.NationalIdLength, e => e.NationalId, (e, v) => e.NationalId = v),
        Field.Date<Employee>("birthDate", e => e.BirthDate, (e, v) => e.BirthDate = v),
        Field.Text<Employee>("homeAddress", Employee.AddressMaxLength, e => e.HomeAddress, (e, v) => e.HomeAddress = v),
        Field.Text<Employee>("emergencyContactName", Employee.EmergencyNameMaxLength, e => e.EmergencyContactName, (e, v) => e.EmergencyContactName = v),
        Field.Text<Employee>("emergencyContactPhone", Employee.PhoneMaxLength, e => e.EmergencyContactPhone, (e, v) => e.EmergencyContactPhone = v),
        Field.Text<Employee>("iban", 34, e => e.Iban, (e, v) => e.Iban = v, upperCase: true),
        Field.Text<Employee>("notes", Employee.NotesMaxLength, e => e.Notes, (e, v) => e.Notes = v),

        // Görev geçmişi (bölüm 20): unvan, departman, yönetici ya da çalışma şekli değişince yeni dönemin başladığı gün; kartta saklanmaz.
        Field.Date<Employee>("positionEffectiveDate", _ => null, (_, v) => positionEffectiveDate = v),

        // Kişi kaydından okunur (PrepareAsync ile toplu yüklenir); genel uçtan gelen değer yok sayılır. Kişi kaydına buradan yazılmaz.
        Field.Computed<Employee>("firstName", e => Person(e)?.FirstName),
        Field.Computed<Employee>("lastName", e => Person(e)?.LastName),
        Field.Computed<Employee>("fullName", e => Person(e) is { } p ? $"{p.FirstName} {p.LastName}".Trim() : null),
        Field.Computed<Employee>("email", e => Person(e)?.Email),
        Field.Computed<Employee>("phone", e => Person(e)?.Phone),
    ];

    private IReadOnlyList<RecordField<Employee>>? fields;

    private IReadOnlyDictionary<string, RecordFilter<Employee>>? filters;

    protected override IReadOnlyDictionary<string, RecordFilter<Employee>> Filters => filters ??= new Dictionary<string, RecordFilter<Employee>>
    {
        // Kimlik listesi (virgülle): rehberin ad çözümlemesi (ADR-0082).
        ["ids"] = (q, v) => Ids(v) is { } ids ? q.Where(e => ids.Contains(e.Id)) : null,

        // Sicil numarasıyla eşleşmeyen arama: rehber sicili göstermez, sicille sınanmasına da izin vermez (ADR-0082).
        ["q"] = (q, v) => v.Trim() is { Length: > 0 and <= RecordQuery.MaxSearchLength } term ? Match(q, term, number: null) : null,
        ["status"] = (q, v) => Employee.Statuses.All.Contains(v) ? q.Where(e => e.Status == v) : null,
        ["employmentType"] = (q, v) => Employee.EmploymentTypes.All.Contains(v) ? q.Where(e => e.EmploymentType == v) : null,
        ["departmentKey"] = (q, v) => v.Length is > 0 and <= 100 ? q.Where(e => e.DepartmentKey == v) : null,
        ["managerEmployeeId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(e => e.ManagerEmployeeId == id) : null,
        ["personId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(e => e.PersonId == id) : null,
        ["userId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(e => e.UserId == id) : null,

        // Sicil numarası büyük harfle saklanır; içe aktarmada çalışan bağlantısı bununla çözülür.
        ["businessUnitId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(e => e.BusinessUnitId == id) : null,

        ["employeeNumber"] = (q, v) => v.Trim().ToUpperInvariant() is { Length: > 0 and <= Employee.EmployeeNumberMaxLength } number
            ? q.Where(e => e.EmployeeNumber == number)
            : null,

        // "Çalışanlar" ve rehber görünümü: ayrılmamış (etkin ya da izinde) çalışanlar.
        ["current"] = (q, v) => v switch { "true" => q.Where(e => e.Status != Employee.Statuses.Terminated), "false" => q, _ => null },
    };

    private IQueryable<Person> People => Context.Data.Set<Person>().AsNoTracking();

    protected override IOrderedQueryable<Employee> Order(IQueryable<Employee> source) =>
        source.OrderBy(e => People.Where(p => p.Id == e.PersonId).Select(p => p.FirstName).FirstOrDefault())
            .ThenBy(e => People.Where(p => p.Id == e.PersonId).Select(p => p.LastName).FirstOrDefault());

    // Başlığa göre sıralama: ad soyad, sicil no, unvan, departman, işe giriş, durum, kayıt zamanı; eşitler ada göre.
    protected override IReadOnlyCollection<string>? SortKeys { get; } =
        WithDescending("name", "employeeNumber", "jobTitle", "departmentKey", "hireDate", "status", "createdAt");

    protected override IOrderedQueryable<Employee> Order(IQueryable<Employee> source, string? sort)
    {
        var desc = sort?.StartsWith('-') == true;
        return sort?.TrimStart('-') switch
        {
            "name" => By(source, e => People.Where(p => p.Id == e.PersonId).Select(p => p.FirstName + " " + p.LastName).FirstOrDefault(), desc),
            "employeeNumber" => ByNullsLast(source, e => e.EmployeeNumber, desc).ThenBy(e => e.CreatedAt),
            "jobTitle" => ByNullsLast(source, e => e.JobTitle, desc).ThenBy(e => e.CreatedAt),
            "departmentKey" => ByNullsLast(source, e => e.DepartmentKey, desc).ThenBy(e => e.CreatedAt),
            "hireDate" => By(source, e => e.HireDate, desc).ThenBy(e => e.CreatedAt),
            "status" => By(source, e => e.Status, desc).ThenBy(e => e.CreatedAt),
            "createdAt" => By(source, e => e.CreatedAt, desc),
            _ => Order(source),
        };
    }

    protected override async Task BeforeQueryAsync(RecordQuery query, CancellationToken cancellationToken)
    {
        // Gizli alanla arama değerini sezdirir; sorumlu kapsamı dışını arayan sorgu (yönetici seçicisi) sicille de eşleşmez (ADR-0082).
        hiddenFields = await Context.Records.GetHiddenFieldsAsync(EntityKey, SearchableContactFields, cancellationToken);
        searchesBeyondScope = query.IgnoreOwnerScope;
    }

    /// <summary>Ad, soyad, iş e-postası, iş telefonu, sicil numarası ve unvanla arar (hassas alanlarla aranmaz).</summary>
    protected override IQueryable<Employee> Search(IQueryable<Employee> source, string term) =>
        Match(source, term, searchesBeyondScope ? null : term.Trim().ToUpperInvariant());

    /// <summary>Ad, soyad ve görülebilen iletişim alanlarıyla unvanda, <paramref name="number"/> verilirse sicil numarasında da arar.</summary>
    private IQueryable<Employee> Match(IQueryable<Employee> source, string term, string? number)
    {
        var byEmail = !hiddenFields.Contains("email");
        var byPhone = !hiddenFields.Contains("phone");
        var byTitle = !hiddenFields.Contains("jobTitle");
        var matches = People.Where(p => p.FirstName.Contains(term) || p.LastName.Contains(term) || (p.FirstName + " " + p.LastName).Contains(term)
            || (byPhone && p.Phone != null && p.Phone.Contains(term)) || (byEmail && p.Email != null && p.Email.Contains(term))).Select(p => p.Id);
        return source.Where(e => matches.Contains(e.PersonId) || (number != null && e.EmployeeNumber != null && e.EmployeeNumber.Contains(number))
            || (byTitle && e.JobTitle != null && e.JobTitle.Contains(term)));
    }

    /// <summary>Virgülle ayrılmış en çok 200 kimlik; biri geçersizse null.</summary>
    private static List<Guid>? Ids(string value)
    {
        var parts = value.Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is 0 or > RecordQuery.MaxPageSize)
        {
            return null;
        }

        var ids = new List<Guid>(parts.Length);
        foreach (var part in parts)
        {
            if (!Guid.TryParse(part, out var id))
            {
                return null;
            }

            ids.Add(id);
        }

        return ids;
    }

    protected override async Task PrepareAsync(IReadOnlyCollection<Employee> entities, CancellationToken cancellationToken)
    {
        await LoadUnitsAsync(entities.Select(e => e.BusinessUnitId), cancellationToken);

        Guid[] users = [.. entities.Select(e => e.UserId).OfType<Guid>().Distinct()];
        accountUnits = users.Length == 0 ? new Dictionary<Guid, Guid>() : await Context.BusinessUnits.UnitsOfUsersAsync(users, cancellationToken);

        Guid[] missing = [.. entities.Select(e => e.PersonId).Where(id => id != Guid.Empty && !people.ContainsKey(id)).Distinct()];
        if (missing.Length == 0)
        {
            return;
        }

        foreach (var person in await People.Where(p => missing.Contains(p.Id))
                     .Select(p => new PersonInfo(p.Id, p.FirstName, p.LastName, p.Email, p.Phone)).ToListAsync(cancellationToken))
        {
            people[person.Id] = person;
        }
    }

    protected override async Task AppliedAsync(Employee entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        var errors = new List<RecordFieldError>();
        var employees = Context.Data.Set<Employee>().AsNoTracking();

        if (isNew && await employees.AnyAsync(e => e.PersonId == entity.PersonId && e.Id != entity.Id, cancellationToken))
        {
            errors.Add(new RecordFieldError("personId", HrMessages.Employee.PersonTaken));
        }

        if (entity.EmployeeNumber is { } number && await employees.AnyAsync(e => e.EmployeeNumber == number && e.Id != entity.Id, cancellationToken))
        {
            errors.Add(new RecordFieldError("employeeNumber", HrMessages.Employee.NumberTaken));
        }

        if (entity.UserId is { } user && await employees.AnyAsync(e => e.UserId == user && e.Id != entity.Id, cancellationToken))
        {
            errors.Add(new RecordFieldError("userId", HrMessages.Employee.UserTaken));
        }

        // Hesap bağlantısı kartın sahibidir: bağlamak ya da değiştirmek "Tümü" güncelleme kapsamı ister (ADR-0082).
        var previousUser = isNew ? null : await employees.Where(e => e.Id == entity.Id).Select(e => e.UserId).SingleOrDefaultAsync(cancellationToken);
        if (entity.UserId != previousUser && await UpdateOwnersAsync(Context, cancellationToken) is not null)
        {
            errors.Add(new RecordFieldError("userId", HrMessages.Employee.UserLinkScope));
        }

        if (entity.NationalId is { } nationalId)
        {
            if (!IsValidNationalId(nationalId))
            {
                errors.Add(new RecordFieldError("nationalId", HrMessages.Employee.NationalIdInvalid));
            }
            else if (await employees.AnyAsync(e => e.NationalId == nationalId && e.Id != entity.Id, cancellationToken))
            {
                errors.Add(new RecordFieldError("nationalId", HrMessages.Employee.NationalIdTaken));
            }
        }

        if (entity.Iban is { } iban)
        {
            entity.Iban = string.Concat(iban.Where(c => !char.IsWhiteSpace(c)));
            if (!IsValidIban(entity.Iban))
            {
                errors.Add(new RecordFieldError("iban", HrMessages.Employee.IbanInvalid));
            }
        }

        if (entity.Status == Employee.Statuses.Terminated && entity.TerminationDate is null)
        {
            errors.Add(new RecordFieldError("terminationDate", HrMessages.Employee.TerminationDateRequired));
        }

        if (entity.TerminationDate is { } left && left < entity.HireDate)
        {
            errors.Add(new RecordFieldError("terminationDate", HrMessages.Employee.TerminationBeforeHire));
        }

        if (entity.BirthDate is { } born && born >= entity.HireDate)
        {
            errors.Add(new RecordFieldError("birthDate", HrMessages.Employee.BirthAfterHire));
        }

        if (entity.ManagerEmployeeId is { } manager && (isNew || values.ContainsKey("managerEmployeeId")))
        {
            if (manager == entity.Id)
            {
                errors.Add(new RecordFieldError("managerEmployeeId", HrMessages.Employee.OwnManager));
            }
            else if (await ReportsToAsync(manager, entity.Id, cancellationToken))
            {
                errors.Add(new RecordFieldError("managerEmployeeId", HrMessages.Employee.ManagerCycle));
            }
        }

        await ApplyBusinessUnitAsync(entity, values, isNew, errors, cancellationToken);
        await LoadUnitsAsync([entity.BusinessUnitId], cancellationToken);

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }

        // Aynı kapsamda birden çok kart yazılabilir (ör. içe aktarma): geçerlilik günü yalnızca bu yazma içindir.
        var effective = positionEffectiveDate;
        positionEffectiveDate = null;
        await EmployeePositions.RecordAsync(Context, entity, isNew, effective, cancellationToken);
    }

    /// <summary>
    /// Departman Core'dandır (bölüm 22). Hesabı bağlı çalışanın departmanı kullanıcının Core departmanıdır: kart ondan alır, farklı bir değer gönderilirse
    /// reddedilir (departman değişikliği kayıt görünürlüğünü etkilediği için kullanıcı yönetimindeki akışla yapılır). Hesabı olmayan çalışanın departmanı
    /// ağaçta bulunmalı ve yeni seçimde etkin olmalıdır.
    /// </summary>
    private async Task ApplyBusinessUnitAsync(Employee entity, JsonObject values, bool isNew, List<RecordFieldError> errors, CancellationToken cancellationToken)
    {
        var requested = values.ContainsKey("businessUnitId");
        var name = requestedUnitName;
        requestedUnitName = null;
        if (!requested && !string.IsNullOrWhiteSpace(name))
        {
            var matches = BusinessUnitNames.Find(await Context.BusinessUnits.ListAsync(cancellationToken), name);
            if (matches.Count != 1)
            {
                errors.Add(new RecordFieldError("businessUnitName", matches.Count == 0
                    ? HrMessages.Employee.UnitNameMissing(name)
                    : HrMessages.Employee.UnitNameAmbiguous(name)));
                return;
            }

            entity.BusinessUnitId = matches[0].Id;
            requested = true;
        }

        if (entity.UserId is { } user
            && (await Context.BusinessUnits.UnitsOfUsersAsync([user], cancellationToken)).TryGetValue(user, out var memberUnit))
        {
            var sent = requested ? entity.BusinessUnitId : null;
            if (sent is { } chosen && chosen != memberUnit)
            {
                errors.Add(new RecordFieldError("businessUnitId",
                    HrMessages.Employee.UnitLockedByUser));
                return;
            }

            entity.BusinessUnitId = memberUnit;
            return;
        }

        if (entity.BusinessUnitId is { } unit && (isNew || requested))
        {
            var info = (await Context.BusinessUnits.ListAsync(cancellationToken)).FirstOrDefault(u => u.Id == unit);
            if (info is null)
            {
                errors.Add(new RecordFieldError("businessUnitId", HrMessages.Unit.NotFound));
            }
            else if (!info.IsActive && (isNew || await Context.Data.Set<Employee>().AsNoTracking()
                         .Where(e => e.Id == entity.Id).Select(e => e.BusinessUnitId).SingleOrDefaultAsync(cancellationToken) != unit))
            {
                errors.Add(new RecordFieldError("businessUnitId", HrMessages.Unit.Closed));
            }
        }
    }

    /// <summary>Departman adları için ağaç (istek başına önbellekli); yalnızca bilinmeyen bir departman varsa yeniden okunur.</summary>
    private async Task LoadUnitsAsync(IEnumerable<Guid?> ids, CancellationToken cancellationToken)
    {
        if (ids.Any(id => id is { } unit && !units.ContainsKey(unit)))
        {
            units = (await Context.BusinessUnits.ListAsync(cancellationToken)).ToDictionary(u => u.Id);
        }
    }

    protected override Task BeforeDeleteAsync(Employee entity, CancellationToken cancellationToken) =>
        throw new RecordConflictException(HrMessages.Employee.NoDelete);

    /// <summary>T.C. kimlik numarası: 11 hane, ilk hane 0 değil; 10. hane = ((tek sıradakiler × 7) − çift sıradakiler) mod 10, 11. hane = ilk 10'un toplamı mod 10.</summary>
    internal static bool IsValidNationalId(string value)
    {
        if (!NationalIdPattern().IsMatch(value))
        {
            return false;
        }

        var d = value.Select(c => c - '0').ToArray();
        var odd = d[0] + d[2] + d[4] + d[6] + d[8];
        var even = d[1] + d[3] + d[5] + d[7];
        var tenth = (((odd * 7) - even) % 10 + 10) % 10;
        return d[9] == tenth && d[10] == d.Take(10).Sum() % 10;
    }

    /// <summary>Türkiye IBAN'ı: "TR" + 24 karakter (26), ISO 13616 mod 97 denetimi.</summary>
    internal static bool IsValidIban(string value)
    {
        if (!IbanPattern().IsMatch(value))
        {
            return false;
        }

        var rearranged = value[4..] + value[..4];
        var digits = string.Concat(rearranged.Select(c => char.IsLetter(c) ? (c - 'A' + 10).ToString(CultureInfo.InvariantCulture) : c.ToString()));
        return BigInteger.Parse(digits, CultureInfo.InvariantCulture) % 97 == 1;
    }

    /// <summary><paramref name="employeeId"/>, yönetici zincirinde (üste doğru) <paramref name="ancestorId"/>'ye ulaşıyor mu?</summary>
    private async Task<bool> ReportsToAsync(Guid employeeId, Guid ancestorId, CancellationToken cancellationToken)
    {
        Guid? current = employeeId;
        var seen = new HashSet<Guid>();
        for (var depth = 0; current is { } id && depth < MaxChainDepth && seen.Add(id); depth++)
        {
            if (id == ancestorId)
            {
                return true;
            }

            current = await Context.Data.Set<Employee>().AsNoTracking().Where(e => e.Id == id).Select(e => e.ManagerEmployeeId).SingleOrDefaultAsync(cancellationToken);
        }

        return false;
    }

    private PersonInfo? Person(Employee employee) => people.GetValueOrDefault(employee.PersonId);

    [GeneratedRegex("^[1-9][0-9]{10}$")]
    private static partial Regex NationalIdPattern();

    [GeneratedRegex("^TR[0-9]{24}$")]
    private static partial Regex IbanPattern();

    private sealed record PersonInfo(Guid Id, string FirstName, string LastName, string? Email, string? Phone);
}
