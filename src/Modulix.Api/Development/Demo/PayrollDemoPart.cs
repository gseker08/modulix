using System.Globalization;
using System.Text.Json.Nodes;
using Modulix.Shared.Records;

namespace Modulix.Api.Development.Demo;

/// <summary>
/// İK bordro örnek verisi: yılın mevzuat parametre seti (şablondan), her çalışana ücret kartı (unvana göre brüt; biri asgari ücretli,
/// biri net ücretli) ve üç bordro dönemi: iki ay öncesi ve geçen ay kilitli (kesinleşmiş; eskisi
/// toplu ödenmiş, yenisi kısmen ödenmiş), bu ay hesaplanmış taslak (iki satırda prim eki).
/// İK bölümünün oluşturduğu çalışanları kullanır.
/// </summary>
public sealed class PayrollDemoPart : IDemoSeedPart
{
    private const string EmployeeKey = "hr.employee";
    private const string CardKey = "hr.salary-card";
    private const string SetKey = "hr.payroll-parameter-set";
    private const string PeriodKey = "hr.payroll-period";
    private const string LineKey = "hr.payroll-line";
    private const string ItemKey = "hr.payroll-line-item";
    private const string Api = "/api/hr/payroll";

    public string Name => "İK bordro (mevzuat parametreleri, ücret kartları, dönemler)";

    public string? ModuleKey => "hr";

    public int Order => 62;

    public Task<bool> IsSeededAsync(DemoSeedContext context, CancellationToken cancellationToken) =>
        context.Api.AnyRecordAsync(PeriodKey, cancellationToken);

    public async Task SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        CancellationToken ct = cancellationToken;
        DemoApi hr = await context.AsAsync(context.UserOrAdmin("zeynep").Key);

        // Dönemler: iki ay önce, geçen ay, bu ay. Parametre seti ve ücret kartları en eski dönemin yılından başlar.
        DateOnly thisMonth = new(context.Today.Year, context.Today.Month, 1);
        DateOnly[] months = [thisMonth.AddMonths(-2), thisMonth.AddMonths(-1), thisMonth];

        decimal minimumWage = 0m;
        foreach (int year in months.Select(m => m.Year).Distinct())
        {
            minimumWage = await EnsureParameterSetAsync(hr, year, ct);
        }

        JsonArray employees = (await hr.GetAsync($"/api/records/{EmployeeKey}?pageSize=100", ct))!["items"]!.AsArray();
        if (employees.Count == 0)
        {
            return;
        }

        if (!await hr.AnyRecordAsync(CardKey, ct))
        {
            string effectiveFrom = $"{months[0].Year}-01-01";
            for (int i = 0; i < employees.Count; i++)
            {
                JsonNode employee = employees[i]!;
                (string kind, decimal amount) = SalaryOf(employee, i, minimumWage);
                await WriteAsync(context, hr, CardKey, new JsonObject
                {
                    ["employeeId"] = employee["id"]!.GetValue<Guid>().ToString(),
                    ["effectiveFrom"] = effectiveFrom,
                    ["kind"] = kind,
                    ["amount"] = amount,
                    ["currency"] = "TRY",
                }, ct);
            }
        }

        Guid companyId = (await context.Api.GetAsync("/api/companies", ct))!.AsArray()
            .First(c => c!["isDefault"]!.GetValue<bool>())!["id"]!.GetValue<Guid>();
        for (int i = 0; i < months.Length; i++)
        {
            JsonNode period = (await hr.PostAsync($"/api/records/{PeriodKey}", new RecordWriteRequest(new JsonObject
            {
                ["companyId"] = companyId.ToString(), ["year"] = months[i].Year, ["month"] = months[i].Month,
            }), ct))!;
            Guid periodId = period["id"]!.GetValue<Guid>();
            await hr.PostAsync($"{Api}/periods/{periodId}/fetch-employees", null, ct);
            await hr.PostAsync($"{Api}/periods/{periodId}/suggest-leaves", null, ct);

            bool current = i == months.Length - 1;
            if (current)
            {
                await AddBonusesAsync(context, hr, periodId, ct);
                continue;
            }

            long version = (await hr.GetAsync($"/api/records/{PeriodKey}/{periodId}", ct))!["version"]!.GetValue<long>();
            await hr.PostAsync($"{Api}/periods/{periodId}/lock", new { version }, ct);
            await PayAsync(context, hr, periodId, months[i], partial: i > 0, ct);
        }
    }

    /// <summary>
    /// Kilitli dönemi bankadan öder: toplu (bütün kalanlar) ya da kısmi (çalışanların yarısına kalanın tamamı, birine yarısı). Kimse kendi satırını
    /// ödeyemez: İK uzmanının satırı varsa firma yöneticisi öder; onun da satırı varsa kendi satırı dışındakiler seçilir.
    /// </summary>
    private static async Task PayAsync(DemoSeedContext context, DemoApi hr, Guid periodId, DateOnly month, bool partial, CancellationToken ct)
    {
        string url = $"{Api}/periods/{periodId}";
        DemoApi payer = hr;
        JsonNode status = (await payer.GetAsync($"{url}/payment", ct))!;
        if (HasOwnDue(status) && payer != context.Api)
        {
            JsonNode adminStatus = (await context.Api.GetAsync($"{url}/payment", ct))!;
            if (!HasOwnDue(adminStatus))
            {
                (payer, status) = (context.Api, adminStatus);
            }
        }

        List<(Guid LineId, decimal Remaining)> due = [.. status["lines"]!.AsArray()
            .Where(l => !l!["isOwn"]!.GetValue<bool>() && l["remaining"]!.GetValue<decimal>() > 0m)
            .Select(l => (l!["lineId"]!.GetValue<Guid>(), l["remaining"]!.GetValue<decimal>()))];
        if (due.Count == 0)
        {
            return;
        }

        object[]? lines = null;
        if (partial)
        {
            int full = due.Count / 2;
            lines = [.. due.Take(full).Select(l => new { lineId = l.LineId, amount = l.Remaining }),
                new { lineId = due[full].LineId, amount = Math.Max(Math.Round(due[full].Remaining / 2m, 2), 0.01m) }];
        }
        else if (HasOwnDue(status))
        {
            lines = [.. due.Select(l => new { lineId = l.LineId, amount = l.Remaining })];
        }

        // Ödeme günü izleyen ayın beşidir; henüz gelmediyse bugün.
        DateOnly today = DateOnly.Parse(status["today"]!.GetValue<string>(), CultureInfo.InvariantCulture);
        DateOnly payDay = month.AddMonths(1).AddDays(4);
        try
        {
            await payer.PostAsync($"{url}/payments", new
            {
                version = status["version"]!.GetValue<long>(),
                paidOn = (payDay > today ? today : payDay).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                method = "bank",
                lines,
            }, ct);
        }
        catch (DemoSeedException exception)
        {
            // Ödeme yazılamazsa örnek dönem ödenmemiş kalır; veri yüklemesi sürer.
            context.Services.GetRequiredService<ILogger<PayrollDemoPart>>().LogWarning("Örnek bordro ödemesi yazılamadı: {Reason}", exception.Message);
        }
    }

    private static bool HasOwnDue(JsonNode status) =>
        status["lines"]!.AsArray().Any(l => l!["isOwn"]!.GetValue<bool>() && l["remaining"]!.GetValue<decimal>() > 0m);

    /// <summary>Yılın parametre seti yoksa mevzuat şablonundan oluşturur; asgari brüt ücreti döner.</summary>
    private static async Task<decimal> EnsureParameterSetAsync(DemoApi api, int year, CancellationToken ct)
    {
        JsonObject values = (JsonObject)(await api.PostAsync($"{Api}/parameter-sets/template/preview", new { year }, ct))!["values"]!.DeepClone();
        decimal minimumWage = values["minWageGross"]!.GetValue<decimal>();
        JsonArray existing = (await api.GetAsync($"/api/records/{SetKey}?pageSize=50", ct))!["items"]!.AsArray();
        string effectiveFrom = values["effectiveFrom"]!.GetValue<string>();
        if (!existing.Any(s => s!["values"]?["effectiveFrom"]?.GetValue<string>() == effectiveFrom))
        {
            await api.PostAsync($"/api/records/{SetKey}", new RecordWriteRequest(values), ct);
        }

        return minimumWage;
    }

    /// <summary>Unvana göre aylık ücret. İlk çalışan net ücretli, ikincisi asgari ücretlidir (iki ücret türü ve taban örneği olsun diye).</summary>
    private static (string Kind, decimal Amount) SalaryOf(JsonNode employee, int index, decimal minimumWage)
    {
        string title = string.Join(' ', employee["values"]!.AsObject()
            .Where(v => v.Key.Contains("title", StringComparison.OrdinalIgnoreCase) || v.Key.Contains("position", StringComparison.OrdinalIgnoreCase))
            .Select(v => v.Value is JsonValue value && value.TryGetValue(out string? text) ? text : null));
        decimal gross = title switch
        {
            _ when title.Contains("Genel Müdür", StringComparison.Ordinal) || title.Contains("Sahibi", StringComparison.Ordinal) => 185000m,
            _ when title.Contains("Müdür", StringComparison.Ordinal) || title.Contains("Direktör", StringComparison.Ordinal) => 128000m,
            _ when title.Contains("Şef", StringComparison.Ordinal) || title.Contains("Yönetici", StringComparison.Ordinal) => 92000m,
            _ when title.Contains("Uzman", StringComparison.Ordinal) || title.Contains("Mühendis", StringComparison.Ordinal) => 74000m,
            _ when title.Contains("Sorumlu", StringComparison.Ordinal) || title.Contains("Temsilci", StringComparison.Ordinal) => 61000m,
            _ when title.Contains("Şoför", StringComparison.Ordinal) || title.Contains("Sürücü", StringComparison.Ordinal) => 54000m,
            _ => 42000m + index % 4 * 2500m,
        };

        return index switch
        {
            0 => ("net", Math.Round(gross * 0.72m, 0)),
            1 => ("gross", minimumWage),
            _ => ("gross", gross),
        };
    }

    /// <summary>Taslak dönemin ilk iki satırına prim eki yazar.</summary>
    private static async Task AddBonusesAsync(DemoSeedContext context, DemoApi api, Guid periodId, CancellationToken ct)
    {
        JsonArray lines = (await api.GetAsync($"/api/records/{LineKey}?periodId={periodId}&pageSize=2", ct))!["items"]!.AsArray();
        (string Description, decimal Amount)[] bonuses = [("Yıl sonu performans primi", 12500m), ("Hafta sonu sefer primi", 4800m)];
        for (int i = 0; i < Math.Min(lines.Count, bonuses.Length); i++)
        {
            await WriteAsync(context, api, ItemKey, new JsonObject
            {
                ["lineId"] = lines[i]!["id"]!.GetValue<Guid>().ToString(),
                ["kind"] = "addition",
                ["description"] = bonuses[i].Description,
                ["amount"] = bonuses[i].Amount,
            }, ct);
        }
    }

    /// <summary>
    /// Kaydı İK uzmanının oturumuyla yazar. Kimse kendi ücret kartını ve bordro satırını değiştiremez; kayıt İK uzmanının kendisine aitse
    /// firma yöneticisinin oturumuyla yazılır.
    /// </summary>
    private static async Task WriteAsync(DemoSeedContext context, DemoApi api, string entityKey, JsonObject values, CancellationToken ct)
    {
        try
        {
            await api.PostAsync($"/api/records/{entityKey}", new RecordWriteRequest(values.DeepClone().AsObject()), ct);
        }
        catch (DemoSeedException exception) when (exception.Message.Contains("hr.server.payroll.own-record", StringComparison.Ordinal) && api != context.Api)
        {
            await context.Api.PostAsync($"/api/records/{entityKey}", new RecordWriteRequest(values), ct);
        }
    }
}
