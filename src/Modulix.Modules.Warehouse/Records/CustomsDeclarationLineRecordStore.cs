using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Customization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Warehouse.Contracts.Customs;
using Modulix.Modules.Warehouse.Domain;

namespace Modulix.Modules.Warehouse.Records;

/// <summary>
/// Beyanname satırı (K6, K10, K17): yasal çekirdek alanlar (GTİP, kap cinsi ve adedi, brüt/net kilo, menşe, miktar ve birim) oluştururken
/// zorunludur ve liste alanları sessizce varsayılana düşmez. Net kilo brüt kilodan büyük olamaz, satır numarası beyanname içinde
/// benzersizdir, GTİP yalnızca rakamdır. İptal kategorisindeki beyannamenin satırları değiştirilemez. GTİP'in katalogda bulunması
/// engel değil uyarıdır (K9; formda gösterilir).
/// <para>Kayıt kapsamı beyannameyi izler (ADR-0083): satır ekleme, güncelleme ve silme beyanname güncellemesidir. Satır numarası tekilliği ve
/// iptal kuralı kapsamsız doğrulanır.</para>
/// </summary>
internal sealed class CustomsDeclarationLineRecordStore(WarehouseStoreContext context)
    : WarehouseRecordStore<CustomsDeclarationLine>(context), IRecordWriteGuard
{
    private static readonly string[] RequiredLists = ["containerTypeKey", "originCountryKey", "unitKey"];

    public override string EntityKey => WarehouseModule.Entities.CustomsDeclarationLine;

    public override bool UsesOwnerScope => true;

    public override string ScopeEntityKey => WarehouseModule.Entities.CustomsDeclaration;

    public override bool SupportsSharing => false;

    public override async Task<bool> IsInOwnerScopeAsync(RecordData record, IReadOnlySet<Guid> owners, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(record.Values["declarationId"]?.GetValue<string>(), out var declarationId))
        {
            return false;
        }

        return await WarehouseOwnerScope.Restrict(Context.Data.Set<CustomsDeclaration>().AsNoTracking(), owners)
            .AnyAsync(d => d.Id == declarationId, cancellationToken);
    }

    protected override IQueryable<CustomsDeclarationLine> ScopeToOwners(IQueryable<CustomsDeclarationLine> source, IReadOnlySet<Guid> owners)
    {
        var declarations = WarehouseOwnerScope.Restrict(Context.Data.Set<CustomsDeclaration>().AsNoTracking(), owners).Select(d => d.Id);
        return source.Where(l => declarations.Contains(l.DeclarationId));
    }

    protected override async Task EnsureCanCreateAsync(CustomsDeclarationLine entity, CancellationToken cancellationToken)
    {
        if (!await WarehouseOwnerScope.CanUpdateAsync(Context, entity.DeclarationId, cancellationToken))
        {
            throw new RecordAccessDeniedException(ServerMessages.Record.PermissionDenied);
        }
    }

    /// <summary>Satıra bağlı dosya ve not yazımı beyannamenin güncelleme kapsamını ister (ADR-0040).</summary>
    public async Task<ServerMessage?> WriteDeniedAsync(Guid id, CancellationToken cancellationToken) =>
        await Context.Data.Set<CustomsDeclarationLine>().AsNoTracking().Where(l => l.Id == id).Select(l => (Guid?)l.DeclarationId)
            .SingleOrDefaultAsync(cancellationToken) is { } declarationId
            && !await WarehouseOwnerScope.CanUpdateAsync(Context, declarationId, cancellationToken)
            ? ServerMessages.Record.PermissionDenied
            : null;

    protected override string ReadPermission => WarehouseModule.Permissions.DeclarationsRead;

    protected override string WritePermission => WarehouseModule.Permissions.DeclarationsWrite;

    protected override IReadOnlyList<RecordField<CustomsDeclarationLine>> Fields { get; } =
    [
        Field.Reference<CustomsDeclarationLine, CustomsDeclaration>("declarationId", WarehouseMessages.NotFound.Declaration, l => l.DeclarationId, (l, v) => l.DeclarationId = v!.Value, required: true, createOnly: true),
        Field.Integer<CustomsDeclarationLine>("lineNo", l => l.LineNo, (l, v) => l.LineNo = v!.Value, min: 1, max: 9999, required: true),
        // Biçim ve uzunluk denetimi AppliedAsync'te (normalleştirme ve ileti tek yerde); burada yalnızca metin sınırı.
        Field.Text<CustomsDeclarationLine>("gtip", 40, l => l.Gtip, (l, v) => l.Gtip = v!, required: true),
        Field.Text<CustomsDeclarationLine>("description", CustomsDeclarationLine.DescriptionMaxLength, l => l.Description, (l, v) => l.Description = v!, required: true),
        Field.ListChoice<CustomsDeclarationLine>("containerTypeKey", WarehouseModule.Lists.ContainerType, l => l.ContainerTypeKey, (l, v) => l.ContainerTypeKey = v ?? string.Empty),
        Field.Integer<CustomsDeclarationLine>("containerCount", l => l.ContainerCount, (l, v) => l.ContainerCount = v!.Value, min: 1, max: 9_999_999, required: true),
        Field.Decimal<CustomsDeclarationLine>("grossKg", l => l.GrossKg, (l, v) => l.GrossKg = v!.Value, scale: 3, min: 0.001m, max: 999_999_999_999m, required: true),
        Field.Decimal<CustomsDeclarationLine>("netKg", l => l.NetKg, (l, v) => l.NetKg = v!.Value, scale: 3, min: 0m, max: 999_999_999_999m, required: true),
        Field.ListChoice<CustomsDeclarationLine>("originCountryKey", WarehouseModule.Lists.OriginCountry, l => l.OriginCountryKey, (l, v) => l.OriginCountryKey = v ?? string.Empty),
        Field.Decimal<CustomsDeclarationLine>("quantity", l => l.Quantity, (l, v) => l.Quantity = v!.Value, scale: 3, min: 0.001m, max: 999_999_999_999m, required: true),
        Field.ListChoice<CustomsDeclarationLine>("unitKey", WarehouseModule.Lists.DeclarationLineUnit, l => l.UnitKey, (l, v) => l.UnitKey = v ?? string.Empty),
    ];

    protected override IReadOnlyDictionary<string, RecordFilter<CustomsDeclarationLine>> Filters { get; } = new Dictionary<string, RecordFilter<CustomsDeclarationLine>>
    {
        ["declarationId"] = (q, v) => FilterValue.Id(v) is { } id ? q.Where(l => l.DeclarationId == id) : null,
        ["originCountryKey"] = (q, v) => ChoiceValueKeys.IsValid(v) ? q.Where(l => l.OriginCountryKey == v) : null,
        // "gtip": kodun bu rakamlarla başladığı satırlar (fasıl veya pozisyon ön eki).
        ["gtip"] = (q, v) => v.Length is > 0 and <= GtipRules.MaxLength && v.All(char.IsAsciiDigit) ? q.Where(l => l.Gtip.StartsWith(v)) : null,
    };

    protected override IOrderedQueryable<CustomsDeclarationLine> Order(IQueryable<CustomsDeclarationLine> source) =>
        source.OrderBy(l => l.DeclarationId).ThenBy(l => l.LineNo);

    protected override IQueryable<CustomsDeclarationLine> Search(IQueryable<CustomsDeclarationLine> source, string term) =>
        source.Where(l => l.Gtip.Contains(term) || l.Description.Contains(term));

    protected override async Task AppliedAsync(CustomsDeclarationLine entity, JsonObject values, bool isNew, CancellationToken cancellationToken)
    {
        var errors = new List<RecordFieldError>();

        // Yasal çekirdek liste alanları (kap cinsi, menşe, birim) yeni satırda açıkça seçilir; sessizce listenin ilk değerine düşmez (K17).
        if (isNew)
        {
            foreach (var name in RequiredLists.Where(n => values[n] is not JsonValue { } v || string.IsNullOrWhiteSpace(v.ToString())))
            {
                errors.Add(new RecordFieldError(name, ServerMessages.Validation.Required));
            }
        }

        var (gtip, gtipError) = GtipRules.Normalize(entity.Gtip);
        if (gtipError is not null || gtip is null)
        {
            errors.Add(new RecordFieldError("gtip", gtipError ?? WarehouseMessages.DeclarationLine.GtipRequired));
        }
        else
        {
            entity.Gtip = gtip;
        }

        if (!DeclarationLineRules.NetWithinGross(entity.GrossKg, entity.NetKg))
        {
            errors.Add(new RecordFieldError("netKg", WarehouseMessages.DeclarationLine.NetOverGross));
        }

        var declaration = await Context.Data.Set<CustomsDeclaration>().AsNoTracking().SingleAsync(d => d.Id == entity.DeclarationId, cancellationToken);
        if (await DeclarationRules.IsCancelledAsync(Context, declaration, cancellationToken))
        {
            errors.Add(new RecordFieldError("declarationId", WarehouseMessages.DeclarationLine.Cancelled));
        }

        if (await Context.Data.Set<CustomsDeclarationLine>().AsNoTracking()
            .AnyAsync(l => l.DeclarationId == entity.DeclarationId && l.LineNo == entity.LineNo && l.Id != entity.Id, cancellationToken))
        {
            errors.Add(new RecordFieldError("lineNo", WarehouseMessages.DeclarationLine.LineNoTaken));
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }
    }

    protected override async Task BeforeDeleteAsync(CustomsDeclarationLine entity, CancellationToken cancellationToken)
    {
        var declaration = await Context.Data.Set<CustomsDeclaration>().AsNoTracking().SingleAsync(d => d.Id == entity.DeclarationId, cancellationToken);
        if (await DeclarationRules.IsCancelledAsync(Context, declaration, cancellationToken))
        {
            throw new RecordConflictException(WarehouseMessages.DeclarationLine.CancelledDelete);
        }
    }
}
