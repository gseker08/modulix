using System.Text.Json.Nodes;

namespace Modulix.Api.Development.Demo;

public sealed partial class OrganizationDemoPart
{
    /// <summary>Dinî bayramların ilk günü (Diyanet takvimi); arife bir önceki gün, yarım gündür.</summary>
    private static readonly IReadOnlyDictionary<int, (DateOnly Ramazan, DateOnly Kurban)> ReligiousHolidays = new Dictionary<int, (DateOnly, DateOnly)>
    {
        [2026] = (new DateOnly(2026, 3, 20), new DateOnly(2026, 5, 27)),
        [2027] = (new DateOnly(2027, 3, 9), new DateOnly(2027, 5, 16)),
        [2028] = (new DateOnly(2028, 2, 26), new DateOnly(2028, 5, 5)),
    };

    /// <summary>İçinde bulunulan ve gelecek yılın Türkiye resmi tatilleri (izin günü hesabı ve SLA takvimi bunları kullanır).</summary>
    private static async Task SeedHolidaysAsync(DemoSeedContext context, CancellationToken ct)
    {
        foreach (int year in new[] { context.Today.Year, context.Today.Year + 1 })
        {
            // Aynı güne düşen tatiller tek kayıtta birleşir (ör. 2027'de 19 Mayıs, Kurban Bayramı'nın 4. günüdür).
            SortedDictionary<DateOnly, (string Name, bool HalfDay)> days = [];
            void Add(DateOnly date, string name, bool halfDay = false) =>
                days[date] = days.TryGetValue(date, out (string Name, bool HalfDay) existing) ? ($"{existing.Name} / {name}", existing.HalfDay && halfDay) : (name, halfDay);

            Add(new DateOnly(year, 1, 1), "Yılbaşı");
            Add(new DateOnly(year, 4, 23), "Ulusal Egemenlik ve Çocuk Bayramı");
            Add(new DateOnly(year, 5, 1), "Emek ve Dayanışma Günü");
            Add(new DateOnly(year, 5, 19), "Atatürk'ü Anma, Gençlik ve Spor Bayramı");
            Add(new DateOnly(year, 7, 15), "Demokrasi ve Millî Birlik Günü");
            Add(new DateOnly(year, 8, 30), "Zafer Bayramı");
            Add(new DateOnly(year, 10, 28), "Cumhuriyet Bayramı arifesi", halfDay: true);
            Add(new DateOnly(year, 10, 29), "Cumhuriyet Bayramı");

            if (ReligiousHolidays.TryGetValue(year, out (DateOnly Ramazan, DateOnly Kurban) religious))
            {
                Add(religious.Ramazan.AddDays(-1), "Ramazan Bayramı arifesi", halfDay: true);
                for (int i = 0; i < 3; i++)
                {
                    Add(religious.Ramazan.AddDays(i), $"Ramazan Bayramı {i + 1}. gün");
                }

                Add(religious.Kurban.AddDays(-1), "Kurban Bayramı arifesi", halfDay: true);
                for (int i = 0; i < 4; i++)
                {
                    Add(religious.Kurban.AddDays(i), $"Kurban Bayramı {i + 1}. gün");
                }
            }

            foreach ((DateOnly date, (string name, bool halfDay)) in days)
            {
                await context.Api.CreateRecordAsync("core.holiday", new JsonObject
                {
                    ["date"] = date.ToString("yyyy-MM-dd"),
                    ["name"] = name,
                    ["halfDay"] = halfDay,
                }, ct);
            }
        }
    }
}
