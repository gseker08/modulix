using Modulix.Shared.Reporting;

namespace Modulix.Web.Services;

/// <summary>
/// Rapor oluşturucudaki koşul ağacının düğümü: grup (VE/VEYA) ya da koşul. Sunucu sözleşmesine (<see cref="ReportFilterDto"/>) dönüşüm buradadır:
/// kök VE ise düz liste yazılır (eski raporların tanımı değişmez), kök VEYA ise tek bir <c>anyOf</c> grubu olur. Doğrulama sunucudadır.
/// </summary>
public sealed class ReportConditionNode
{
    public const string AllOf = "allOf";
    public const string AnyOf = "anyOf";
    public const string Relative = "relative";
    public const string LastDays = "lastDays";
    public const string NextDays = "nextDays";

    /// <summary>Sunucudaki <c>ReportLimits.MaxFilters</c> ile aynı (koşul sayısı, gruplar sayılmaz).</summary>
    public const int MaxLeaves = 20;

    /// <summary>Sunucudaki <c>ReportLimits.MaxFilterDepth</c> ile aynı; kök (örtük VE listesi) 1. seviyedir.</summary>
    public const int MaxDepth = 3;

    public const int MaxDays = 365;

    private const string DefaultDays = "30";
    private const string DefaultPeriod = "thisMonth";

    public string Id { get; } = Guid.NewGuid().ToString("N")[..8];

    public bool IsGroup { get; private init; }

    /// <summary>Yalnızca grupta: allOf ya da anyOf.</summary>
    public string Combinator { get; set; } = AllOf;

    public List<ReportConditionNode> Items { get; } = [];

    public string Field { get; set; } = string.Empty;

    public string Operator { get; set; } = "equals";

    public string Value { get; set; } = string.Empty;

    public List<string> InValues { get; set; } = [];

    public string InText { get; set; } = string.Empty;

    public static ReportConditionNode NewLeaf() => new();

    public static ReportConditionNode NewGroup(string combinator = AllOf) => new() { IsGroup = true, Combinator = combinator };

    /// <summary>Göreli tarihin dönem kısmı ("lastDays:30" için "lastDays").</summary>
    public string Period => Value.Split(':')[0];

    /// <summary>"Son/Önümüzdeki … gün" için girilen gün sayısı.</summary>
    public string Days => Value.IndexOf(':') is var at && at >= 0 ? Value[(at + 1)..] : string.Empty;

    public bool NeedsDays => Period is LastDays or NextDays;

    public bool HasValidDays => int.TryParse(Days, out int days) && days is >= 1 and <= MaxDays;

    public void SetPeriod(string period) =>
        Value = period is LastDays or NextDays ? $"{period}:{(Days.Length > 0 ? Days : DefaultDays)}" : period;

    public void SetDays(string days) => Value = $"{Period}:{days.Trim()}";

    public void SetOperator(string next)
    {
        if (next == Operator)
        {
            return;
        }

        // Değerin biçimi yalnızca "şunlardan biri" ve "şu dönemde" işleçlerinde farklıdır.
        if (next is "in" or Relative || Operator is "in" or Relative)
        {
            ClearValue();
        }

        Operator = next;
        if (next == Relative)
        {
            Value = DefaultPeriod;
        }
    }

    /// <summary>Alan değişince işleç sütun türüne uydurulur, değer boşaltılır.</summary>
    public void SetField(string field, IReadOnlyList<string> operators)
    {
        Field = field;
        if (!operators.Contains(Operator))
        {
            Operator = operators[0];
        }

        ClearValue();
        if (Operator == Relative)
        {
            Value = DefaultPeriod;
        }
    }

    private void ClearValue()
    {
        Value = string.Empty;
        InValues = [];
        InText = string.Empty;
    }

    public IEnumerable<ReportConditionNode> Leaves() => IsGroup ? Items.SelectMany(i => i.Leaves()) : [this];

    /// <summary>Bu grubun altındaki iç içe grup seviyesi (kendisi dahil); koşul 0'dır.</summary>
    public int Height => IsGroup ? 1 + (Items.Count == 0 ? 0 : Items.Max(i => i.Height)) : 0;

    /// <summary>Ağacın sunucuda tutacağı derinlik: kök VEYA ise bir grup seviyesi daha harcanır.</summary>
    public int ServerDepth => Combinator == AnyOf ? Height + 1 : Height;

    public static ReportConditionNode FromFilters(IReadOnlyList<ReportFilterDto> filters)
    {
        // Yalnızca tek VEYA grubundan oluşan liste kök VEYA olarak açılır; başka her biçim kök VE'dir.
        bool anyRoot = filters.Count == 1 && filters[0].Operator == AnyOf;
        ReportConditionNode root = NewGroup(anyRoot ? AnyOf : AllOf);
        root.Items.AddRange((anyRoot ? filters[0].Items ?? [] : filters).Select(FromFilter));
        return root;
    }

    public List<ReportFilterDto> ToFilters()
    {
        List<ReportFilterDto> items = [.. Items.Select(i => i.ToFilter())];
        return Combinator == AnyOf && items.Count > 0
            ? [new ReportFilterDto { Field = string.Empty, Operator = AnyOf, Items = items }]
            : items;
    }

    private static ReportConditionNode FromFilter(ReportFilterDto filter)
    {
        if (filter.Operator is AllOf or AnyOf)
        {
            ReportConditionNode group = NewGroup(filter.Operator);
            group.Items.AddRange((filter.Items ?? []).Select(FromFilter));
            return group;
        }

        return new ReportConditionNode
        {
            Field = filter.Field,
            Operator = filter.Operator,
            Value = filter.Value ?? string.Empty,
            InValues = [.. filter.Values ?? []],
            InText = string.Join('\n', filter.Values ?? []),
        };
    }

    private ReportFilterDto ToFilter()
    {
        if (IsGroup)
        {
            return new ReportFilterDto { Field = string.Empty, Operator = Combinator, Items = [.. Items.Select(i => i.ToFilter())] };
        }

        var filter = new ReportFilterDto { Field = Field, Operator = Operator };
        if (!ReportCenterLabels.NeedsValue(Operator))
        {
            return filter;
        }

        if (Operator == "in")
        {
            filter.Values = [.. InValues];
        }
        else
        {
            filter.Value = Value;
        }

        return filter;
    }
}
