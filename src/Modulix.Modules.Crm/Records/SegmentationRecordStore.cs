using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;
using Modulix.Shared.Access;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Segmentasyon ayarı deposu (tenant başına bir satır). Yazma çekirdek ayar izniyle yapılır. Sınıf anahtarını sunucu üretir;
/// firmada ya da fiyat listesinde kullanılan sınıf silinemez, pasife alınır. Satır silinmez.
/// </summary>
internal sealed class SegmentationRecordStore(CrmStoreContext context) : CrmRecordStore<SegmentationPolicy>(context)
{
    private static readonly StringComparer NameComparer = StringComparer.Create(CultureInfo.GetCultureInfo("tr-TR"), ignoreCase: true);

    public override string EntityKey => CrmModule.Entities.SegmentationPolicy;

    protected override string ReadPermission => CrmModule.Permissions.CompaniesRead;

    protected override string WritePermission => CoreAccess.ManageSettings;

    protected override bool DefaultsOwnerToCurrentUser => false;

    protected override IReadOnlyList<RecordField<SegmentationPolicy>> Fields { get; } =
    [
        Field.Choice<SegmentationPolicy>("pricingField", SegmentationRules.PricingFields, p => p.PricingField, (p, v) => p.PricingField = v),
        new("classes", required: false, nullable: false, ParseClasses, p => JsonNode.Parse(p.ClassesJson),
            (p, v) => p.ClassesJson = JsonSerializer.Serialize((List<CustomerClassDefinition>)v!, JsonSerializerOptions.Web)),
    ];

    protected override IOrderedQueryable<SegmentationPolicy> Order(IQueryable<SegmentationPolicy> source) => source.OrderBy(p => p.CreatedAt);

    protected override IQueryable<SegmentationPolicy> Search(IQueryable<SegmentationPolicy> source, string term) => source.Where(p => false);

    protected override Task BeforeDeleteAsync(SegmentationPolicy entity, CancellationToken cancellationToken) =>
        throw new RecordConflictException(CrmMessages.Segmentation.CannotDelete);

    protected override async Task AppliedAsync(SegmentationPolicy entity, JsonObject values, CancellationToken cancellationToken)
    {
        var storedJson = await Context.Data.Set<SegmentationPolicy>().AsNoTracking()
            .Where(p => p.Id == entity.Id).Select(p => p.ClassesJson).SingleOrDefaultAsync(cancellationToken);
        var previous = storedJson is null ? [] : SegmentationReader.Classes(storedJson);
        var classes = SegmentationReader.Classes(entity.ClassesJson)
            .Select(c => c with { Key = c.Key?.Trim() ?? string.Empty, Name = c.Name?.Trim() ?? string.Empty })
            .ToList();

        if (Check(classes, entity.PricingField, entity.ClassMethod) is { } problem)
        {
            Fail(problem);
        }

        var given = classes.Where(c => c.Key.Length > 0).Select(c => c.Key).ToList();
        if (given.Distinct(StringComparer.Ordinal).Count() != given.Count || given.Any(k => previous.All(p => p.Key != k)))
        {
            Fail(CrmMessages.Segmentation.UnknownClass);
        }

        var removed = previous.Where(p => !given.Contains(p.Key)).Select(p => p.Key).ToList();
        if (removed.Count > 0
            && (await Context.Data.Set<Company>().AnyAsync(c => c.CustomerClass != null && removed.Contains(c.CustomerClass), cancellationToken)
                || await Context.Data.Set<PriceList>().AnyAsync(
                    l => l.SegmentField == SegmentationRules.FieldCustomerClass && l.Segment != null && removed.Contains(l.Segment), cancellationToken)))
        {
            Fail(CrmMessages.Segmentation.ClassInUse);
        }

        // Anahtar oluşturma sırasıyla artar: firma listesinde sınıfa göre sıralama tanım sırasını verir.
        var stamp = DateTimeOffset.UtcNow.UtcTicks;
        for (var i = 0; i < classes.Count; i++)
        {
            if (classes[i].Key.Length == 0)
            {
                classes[i] = classes[i] with { Key = string.Create(CultureInfo.InvariantCulture, $"c{stamp:x16}{i:d2}") };
            }
        }

        entity.ClassesJson = JsonSerializer.Serialize(classes, JsonSerializerOptions.Web);
    }

    /// <summary>Sınıf kümesinin kendi kuralları (ad, tekrar, sayı); uygunsa null. Adlar kırpılmış gelir.</summary>
    internal static ServerMessage? Check(IReadOnlyList<CustomerClassDefinition> classes, string pricingField, string method)
    {
        if (classes.Count > SegmentationRules.MaxStoredClasses)
        {
            return CrmMessages.Segmentation.ClassCount;
        }

        if (classes.Any(c => c.Name.Length is 0 or > SegmentationRules.ClassNameMaxLength))
        {
            return CrmMessages.Segmentation.ClassName;
        }

        if (classes.Select(c => c.Name).Distinct(NameComparer).Count() != classes.Count)
        {
            return CrmMessages.Segmentation.DuplicateName;
        }

        // Sınıf kümesi yalnız yöntem elle ve fiyat alanı sınıf değilken boş kalabilir.
        var optional = classes.Count == 0 && method == SegmentationRules.MethodManual && pricingField != SegmentationRules.FieldCustomerClass;
        return !optional && classes.Count(c => c.Active) is < SegmentationRules.MinClasses or > SegmentationRules.MaxClasses
            ? CrmMessages.Segmentation.ClassCount
            : null;
    }

    private static void Fail(ServerMessage message) =>
        throw new RecordValidationException([new RecordFieldError("classes", message)]);

    private static ParsedValue ParseClasses(JsonNode node)
    {
        try
        {
            return node is JsonArray array && array.All(i => i is JsonObject)
                ? ParsedValue.Of(array.Deserialize<List<CustomerClassDefinition>>(JsonSerializerOptions.Web))
                : ParsedValue.Fail(CrmMessages.Segmentation.ClassName);
        }
        catch (JsonException)
        {
            return ParsedValue.Fail(CrmMessages.Segmentation.ClassName);
        }
    }
}
