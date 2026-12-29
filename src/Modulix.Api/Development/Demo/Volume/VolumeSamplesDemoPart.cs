using System.Data.Common;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Modulix.Api.Tenancy;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Infrastructure.Persistence;

namespace Modulix.Api.Development.Demo.Volume;

/// <summary>
/// Hacim verisinin örnek satırları (yalnızca Şeker Lojistik): uygulamada yalnızca bir dış bağlantının ya da arka plan işinin
/// doldurduğu tabloları (takvim bağlantısı, gelen BCC e-postası, yapay zekâ kullanımı, toplu silme günlüğü, olay teslimi)
/// ve ürün ailesi özelliklerini doğrudan veritabanına yazar. Satırlar zararsız olacak biçimde seçilir:
/// bağlantı, adres, anahtar ve özellik kararı satırları iptal edilmiş, teslim ve çalışma satırları tamamlanmış yazılır;
/// belirteç özetleri rastgeledir (karşılığı olan bir belirteç yoktur), hiçbiri dışarı bağlantı başlatmaz ya da yetki vermez.
/// Yalnızca boş tablo doldurulur. Bilerek boş bırakılanlar: <c>platform.TenantScopeLimits</c> (kapsam tavanı rol denemelerini
/// kısıtlar), <c>platform.EmailAttachments</c> (dosyası depoda olmayan ek, bekleyen e-postanın gönderimini bozar) ve
/// <c>core.AuditArchives</c> (uygulamanın veritabanı kullanıcısı bu tabloya yazamaz; arşiv dosyası da depoda olmalıdır).
/// </summary>
public sealed class VolumeSamplesDemoPart : IDemoSeedPart
{
    private const int Count = VolumeDemoPart.Target;

    public string Name => "Hacim: örnek günlük ve bağlantı satırları";

    public string? ModuleKey => null;

    public int Order => 97;

    public bool AppliesTo(DemoSeedContext context) =>
        context.Tenant.Slug == VolumeDemoPart.TenantSlug && context.Services.GetRequiredService<IConfiguration>().GetValue("Seed:Volume", true);

    public Task<bool> IsSeededAsync(DemoSeedContext context, CancellationToken cancellationToken) => Task.FromResult(false);

    public async Task SeedAsync(DemoSeedContext context, CancellationToken cancellationToken)
    {
        using IServiceScope scope = context.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<HttpTenantContextAccessor>().Current = new TenantContext(context.Tenant.Id, Guid.Empty, Guid.Empty);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        await db.Database.OpenConnectionAsync(cancellationToken);

        Run run = new(db.Database.GetDbConnection(), context.Tenant.Id, cancellationToken);
        await run.StepAsync("core.AiUsage", AiUsageAsync);
        await run.StepAsync("platform.AccessKeys", AccessKeysAsync);
        await run.StepAsync("core.AiProposals", AiProposalsAsync);
        await run.StepAsync("crm.BulkDeleteRuns", BulkDeleteRunsAsync);
        await run.StepAsync("crm.CalendarConnections", CalendarAsync);
        await run.StepAsync("crm.DuplicateScanGroups", DuplicateGroupsAsync);
        await run.StepAsync("crm.DuplicateDismissals", DuplicateDismissalsAsync);
        await run.StepAsync("crm.EmailBccAddresses", BccAddressesAsync);
        await run.StepAsync("crm.EmailBccMessages", BccMessagesAsync);
        await run.StepAsync("crm.ExchangeRates", ExchangeRatesAsync);
        await run.StepAsync("crm.ProductFamilyProperties", FamilyPropertiesAsync);
        await run.StepAsync("crm.QuoteLinePropertyValues", QuoteLinePropertiesAsync);
        await run.StepAsync("platform.EventDeliveries", EventDeliveriesAsync);
        await run.StepAsync("platform.SupportAccessReads", SupportReadsAsync);
        await run.StepAsync("platform.TenantEmailSettings", EmailSettingsAsync);
        await run.StepAsync("platform.TenantFeatureOverrides", FeatureOverridesAsync);
    }

    private static async Task AiUsageAsync(Run run)
    {
        List<Guid> members = await run.IdsAsync("SELECT Id FROM platform.Memberships WHERE TenantId = @tenant ORDER BY CreatedAt, Id");
        string[] purposes = ["crm.lead-summary", "crm.activity-summary", "crm.quote-note", "support.ticket-summary"];
        for (int i = 0; i < Count; i++)
        {
            DateTimeOffset at = run.Now.AddHours(-7 * (i + 1));
            await run.InsertAsync("core.AiUsage",
                ("Id", Guid.NewGuid()), ("TenantId", run.TenantId), ("MembershipId", members[i % members.Count]),
                ("Purpose", purposes[i % purposes.Length]), ("Model", "ornek-model"), ("Status", 2),
                ("ReservedTokens", 2000), ("InputTokens", 600 + i * 13), ("OutputTokens", 180 + i * 7), ("DurationMs", 900 + i * 21),
                ("CreatedAt", at), ("CompletedAt", at.AddSeconds(2)));
        }
    }

    /// <summary>Süresi dolmuş ve iptal edilmiş anahtar satırları: özetin karşılığı olan bir belirteç yoktur.</summary>
    private static async Task AccessKeysAsync(Run run)
    {
        List<Guid> users = await run.IdsAsync("SELECT UserId FROM platform.Memberships WHERE TenantId = @tenant ORDER BY CreatedAt, Id");
        for (int i = 0; i < Count; i++)
        {
            await run.InsertAsync("platform.AccessKeys",
                ("Id", Guid.NewGuid()), ("UserId", users[i % users.Count]), ("TenantId", run.TenantId), ("Name", $"Örnek asistan anahtarı {i + 1}"),
                ("TokenHash", Hash()), ("Hint", $"{1000 + i}"), ("Scope", i % 3 == 0 ? "mcp.propose" : "mcp.read"),
                ("CreatedAt", run.Now.AddDays(-120 - i)), ("ExpiresAt", run.Now.AddDays(-30 - i)), ("RevokedAt", run.Now.AddDays(-45 - i)),
                ("LastUsedAt", run.Now.AddDays(-50 - i)));
        }
    }

    /// <summary>Reddedilmiş öneriler: uygulanacak bir plan taşımaz.</summary>
    private static async Task AiProposalsAsync(Run run)
    {
        List<(Guid Key, Guid User)> keys = [];
        await run.ReadAsync("SELECT Id, UserId FROM platform.AccessKeys WHERE TenantId = @tenant ORDER BY CreatedAt, Id", r => keys.Add((r.GetGuid(0), r.GetGuid(1))));
        Dictionary<Guid, Guid> memberships = [];
        await run.ReadAsync("SELECT UserId, Id FROM platform.Memberships WHERE TenantId = @tenant", r => memberships[r.GetGuid(0)] = r.GetGuid(1));
        List<Guid> companies = await run.IdsAsync("SELECT TOP 50 Id FROM crm.Companies WHERE TenantId = @tenant ORDER BY CreatedAt, Id");
        if (keys.Count == 0 || companies.Count == 0)
        {
            return;
        }

        for (int i = 0; i < Count; i++)
        {
            (Guid key, Guid user) = keys[i % keys.Count];
            DateTimeOffset at = run.Now.AddDays(-40 - i);
            await run.InsertAsync("core.AiProposals",
                ("Id", Guid.NewGuid()), ("TenantId", run.TenantId), ("MembershipId", memberships[user]), ("AccessKeyId", key),
                ("ActionKey", "crm.activity.create"), ("ParametersJson", "{}"), ("TargetEntityKey", "crm.company"),
                ("TargetRecordId", companies[i % companies.Count]), ("TargetVersion", 1L), ("PlanJson", "[]"), ("Status", 6),
                ("CreatedAt", at), ("ExpiresAt", at.AddDays(1)), ("DecidedAt", at.AddHours(3)), ("ResultNote", "Örnek öneri: reddedildi."));
        }
    }

    private static async Task BulkDeleteRunsAsync(Run run)
    {
        List<Guid> jobs = await run.IdsAsync("SELECT Id FROM crm.BulkDeleteJobs WHERE TenantId = @tenant ORDER BY CreatedAt, Id");
        if (jobs.Count == 0)
        {
            return;
        }

        for (int i = 0; i < Count; i++)
        {
            Guid id = Guid.NewGuid();
            DateTimeOffset at = run.Now.AddDays(-(i + 1));
            await run.InsertAsync("crm.BulkDeleteRuns",
                ("Id", id), ("JobId", jobs[i % jobs.Count]), ("Slot", at), ("Status", "Completed"), ("StartedAt", at), ("FinishedAt", at.AddMinutes(1)),
                ("LastHeartbeatAt", at.AddMinutes(1)), ("Matched", 1), ("Deleted", i % 4 == 0 ? 0 : 1), ("Skipped", i % 4 == 0 ? 1 : 0), ("Failed", 0),
                ("Remaining", 0), ("Mode", "Job"), ("TenantId", run.TenantId), ("CreatedAt", at), ("UpdatedAt", at.AddMinutes(1)), ("Version", 1L));
            await run.InsertAsync("crm.BulkDeleteRunItems",
                ("Id", Guid.NewGuid()), ("RunId", id), ("RecordId", Guid.NewGuid()), ("Outcome", i % 4 == 0 ? "Skipped" : "Deleted"),
                ("TenantId", run.TenantId), ("CreatedAt", at), ("UpdatedAt", at), ("Version", 1L));
        }
    }

    /// <summary>Bağlantısı kesilmiş takvim hesapları: belirteç yoktur, eşitleme işi iptal edilmiş bağlantıya bakmaz.</summary>
    private static async Task CalendarAsync(Run run)
    {
        List<(Guid Membership, Guid User)> members = [];
        await run.ReadAsync("SELECT Id, UserId FROM platform.Memberships WHERE TenantId = @tenant ORDER BY CreatedAt, Id", r => members.Add((r.GetGuid(0), r.GetGuid(1))));
        List<Guid> activities = await run.IdsAsync("SELECT TOP 50 Id FROM crm.Activities WHERE TenantId = @tenant ORDER BY CreatedAt, Id");
        for (int i = 0; i < Count; i++)
        {
            Guid id = Guid.NewGuid();
            (Guid membership, Guid user) = members[i % members.Count];
            DateTimeOffset at = run.Now.AddDays(-90 - i);
            await run.InsertAsync("crm.CalendarConnections",
                ("Id", id), ("UserId", user), ("MembershipId", membership), ("Provider", i % 2 == 0 ? "google" : "microsoft"),
                ("AccountEmail", $"takvim{i + 1:00}@seker.demo"), ("Scopes", "calendar"), ("Status", "NeedsReconnect"), ("ConnectedAt", at),
                ("RevokedAt", at.AddDays(20)), ("ConnectNonce", Guid.NewGuid()), ("TenantId", run.TenantId), ("CreatedAt", at),
                ("UpdatedAt", at.AddDays(20)), ("Version", 1L), ("LastSyncedAt", at.AddDays(19)));
            await run.InsertAsync("crm.CalendarChannels",
                ("Id", Guid.NewGuid()), ("ConnectionId", id), ("CalendarId", "primary"), ("ChannelId", Guid.NewGuid().ToString("N")),
                ("ExpiresAt", at.AddDays(7)), ("TenantId", run.TenantId), ("CreatedAt", at), ("UpdatedAt", at), ("Version", 1L));
            if (activities.Count > 0)
            {
                await run.InsertAsync("crm.CalendarEventLinks",
                    ("Id", Guid.NewGuid()), ("ConnectionId", id), ("ActivityId", activities[i % activities.Count]), ("ExternalEventId", $"ornek-{Guid.NewGuid():N}"),
                    ("ContentHash", Hash()), ("PushedAt", at.AddDays(1)), ("TenantId", run.TenantId), ("CreatedAt", at.AddDays(1)),
                    ("UpdatedAt", at.AddDays(20)), ("Version", 1L), ("DetachedAt", at.AddDays(20)));
            }
        }
    }

    private static async Task DuplicateGroupsAsync(Run run)
    {
        List<Guid> scans = await run.IdsAsync("SELECT Id FROM crm.DuplicateScans WHERE TenantId = @tenant AND EntityType = 'company' ORDER BY CreatedAt, Id");
        List<Guid> companies = await run.IdsAsync("SELECT TOP 100 Id FROM crm.Companies WHERE TenantId = @tenant ORDER BY CreatedAt, Id");
        if (scans.Count == 0 || companies.Count < 2)
        {
            return;
        }

        for (int i = 0; i < Count; i++)
        {
            string members = $"[\"{companies[i % companies.Count]}\",\"{companies[(i + 1) % companies.Count]}\"]";
            await run.InsertAsync("crm.DuplicateScanGroups",
                ("Id", Guid.NewGuid()), ("ScanId", scans[i % scans.Count]), ("Position", i / scans.Count + 1), ("Strength", i % 3 == 0 ? "Exact" : "Possible"),
                ("RuleNames", "[\"Aynı vergi numarası\"]"), ("MemberIds", members), ("TenantId", run.TenantId), ("CreatedAt", run.Now), ("UpdatedAt", run.Now),
                ("Version", 1L));
        }
    }

    private static async Task DuplicateDismissalsAsync(Run run)
    {
        List<Guid> companies = await run.IdsAsync("SELECT TOP 100 Id FROM crm.Companies WHERE TenantId = @tenant ORDER BY CreatedAt, Id");
        List<Guid> members = await run.IdsAsync("SELECT Id FROM platform.Memberships WHERE TenantId = @tenant ORDER BY CreatedAt, Id");
        for (int i = 0; i < Count && i + 1 < companies.Count; i++)
        {
            Guid first = companies[i];
            Guid second = companies[i + 1];
            bool ordered = first.CompareTo(second) < 0;
            await run.InsertAsync("crm.DuplicateDismissals",
                ("Id", Guid.NewGuid()), ("EntityType", "company"), ("LowId", ordered ? first : second), ("HighId", ordered ? second : first),
                ("DismissedByMembershipId", members[i % members.Count]), ("TenantId", run.TenantId), ("CreatedAt", run.Now.AddDays(-i)),
                ("UpdatedAt", run.Now.AddDays(-i)), ("Version", 1L));
        }
    }

    /// <summary>İptal edilmiş BCC adresleri: özetin karşılığı olan bir adres yoktur, gelen e-posta kabul etmez.</summary>
    private static async Task BccAddressesAsync(Run run)
    {
        List<(Guid Membership, Guid User)> members = [];
        await run.ReadAsync("SELECT Id, UserId FROM platform.Memberships WHERE TenantId = @tenant ORDER BY CreatedAt, Id", r => members.Add((r.GetGuid(0), r.GetGuid(1))));
        for (int i = 0; i < Count; i++)
        {
            (Guid membership, Guid user) = members[i % members.Count];
            DateTimeOffset at = run.Now.AddDays(-60 - i);
            await run.InsertAsync("crm.EmailBccAddresses",
                ("Id", Guid.NewGuid()), ("UserId", user), ("MembershipId", membership), ("TokenHash", Hash()), ("TokenHint", Hash()[..8]),
                ("RevokedAt", at.AddDays(10)), ("TenantId", run.TenantId), ("CreatedAt", at), ("UpdatedAt", at.AddDays(10)), ("Version", 1L));
        }
    }

    private static async Task BccMessagesAsync(Run run)
    {
        List<Guid> users = await run.IdsAsync("SELECT UserId FROM platform.Memberships WHERE TenantId = @tenant ORDER BY CreatedAt, Id");
        List<Guid> companies = await run.IdsAsync("SELECT TOP 50 Id FROM crm.Companies WHERE TenantId = @tenant ORDER BY CreatedAt, Id");
        string[] subjects = ["Teklif hakkında", "Sevkiyat planı", "Depo teslim saati", "Fiyat güncellemesi", "Toplantı notları"];
        for (int i = 0; i < Count; i++)
        {
            Guid id = Guid.NewGuid();
            DateTimeOffset at = run.Now.AddDays(-i).AddHours(-3);
            await run.InsertAsync("crm.EmailBccMessages",
                ("Id", id), ("UserId", users[i % users.Count]), ("MessageId", $"<ornek-{i + 1:000}@seker.demo>"), ("Subject", $"{subjects[i % subjects.Length]} ({i + 1})"),
                ("FromAddress", "nazan@seker.demo"), ("BodyText", "Merhaba,\n\nGörüşmemizin özeti ektedir.\n\nİyi çalışmalar."), ("ReceivedAt", at),
                ("RecipientsJson", "[]"), ("Status", companies.Count > 0 ? "Matched" : "Unmatched"), ("AuthState", "Passed"), ("TenantId", run.TenantId),
                ("CreatedAt", at), ("UpdatedAt", at), ("Version", 1L));
            if (companies.Count > 0)
            {
                await run.InsertAsync("crm.EmailBccLinks",
                    ("Id", Guid.NewGuid()), ("MessageId", id), ("CompanyId", companies[i % companies.Count]), ("TenantId", run.TenantId),
                    ("CreatedAt", at), ("UpdatedAt", at), ("Version", 1L));
            }
        }
    }

    private static async Task ExchangeRatesAsync(Run run)
    {
        (string From, decimal Rate)[] pairs = [("USD", 42.10m), ("EUR", 45.80m)];
        DateOnly today = DateOnly.FromDateTime(run.Now.UtcDateTime);
        for (int i = 0; i < Count; i++)
        {
            foreach ((string from, decimal rate) in pairs)
            {
                await run.InsertAsync("crm.ExchangeRates",
                    ("Id", Guid.NewGuid()), ("FromCurrency", from), ("ToCurrency", "TRY"), ("Rate", rate - i * 0.03m), ("ValidOn", today.AddDays(-i).ToDateTime(TimeOnly.MinValue)),
                    ("Source", "Manual"), ("Note", "Örnek kur"), ("TenantId", run.TenantId), ("CreatedAt", run.Now), ("UpdatedAt", run.Now), ("Version", 1L));
            }
        }
    }

    private static async Task FamilyPropertiesAsync(Run run)
    {
        List<Guid> families = await run.IdsAsync("SELECT Id FROM crm.ProductCategories WHERE TenantId = @tenant ORDER BY CreatedAt, Id");
        if (families.Count == 0)
        {
            return;
        }

        (string Key, string Name, string Type, string? Default)[] properties =
        [
            ("ambalaj", "Ambalaj türü", "Choice", "palet"),
            ("sigorta", "Sigorta dahil", "YesNo", "false"),
            ("teslim-suresi", "Teslim süresi (gün)", "Integer", "3"),
            ("azami-agirlik", "Azami ağırlık (kg)", "Decimal", "1000"),
            ("aciklama", "Özel açıklama", "Text", null),
        ];
        (string Key, string Label)[] options = [("palet", "Palet"), ("koli", "Koli"), ("dokme", "Dökme")];
        int written = 0;
        for (int f = 0; written < Count; f++)
        {
            Guid family = families[f % families.Count];
            if (f >= families.Count * properties.Length)
            {
                break;
            }

            (string key, string name, string type, string? fallback) = properties[f / families.Count];
            Guid id = Guid.NewGuid();
            await run.InsertAsync("crm.ProductFamilyProperties",
                ("Id", id), ("FamilyId", family), ("Key", key), ("Name", name), ("DataType", type), ("DefaultValue", fallback), ("IsRequired", false),
                ("IsHidden", false), ("SortOrder", f / families.Count + 1), ("IsActive", true), ("TenantId", run.TenantId), ("CreatedAt", run.Now),
                ("UpdatedAt", run.Now), ("Version", 1L));
            written++;
            if (type == "Choice")
            {
                for (int o = 0; o < options.Length; o++)
                {
                    await run.InsertAsync("crm.ProductFamilyPropertyOptions",
                        ("Id", Guid.NewGuid()), ("PropertyId", id), ("Key", options[o].Key), ("Label", options[o].Label), ("SortOrder", o + 1), ("IsActive", true),
                        ("TenantId", run.TenantId), ("CreatedAt", run.Now), ("UpdatedAt", run.Now), ("Version", 1L));
                }
            }

            // Özelliğin başka bir ailede varsayılanı değişir.
            if (families.Count > 1)
            {
                await run.InsertAsync("crm.ProductFamilyPropertyOverrides",
                    ("Id", Guid.NewGuid()), ("FamilyId", families[(f + 1) % families.Count]), ("PropertyId", id), ("DefaultValue", fallback), ("IsRequired", true),
                    ("TenantId", run.TenantId), ("CreatedAt", run.Now), ("UpdatedAt", run.Now), ("Version", 1L));
            }
        }
    }

    private static async Task QuoteLinePropertiesAsync(Run run)
    {
        List<Guid> lines = await run.IdsAsync("SELECT TOP 50 Id FROM crm.QuoteLines WHERE TenantId = @tenant ORDER BY CreatedAt, Id");
        for (int i = 0; i < Count && lines.Count > 0; i++)
        {
            bool second = i >= lines.Count;
            await run.InsertAsync("crm.QuoteLinePropertyValues",
                ("Id", Guid.NewGuid()), ("QuoteLineId", lines[i % lines.Count]), ("PropertyKey", second ? "teslim-suresi" : "ambalaj"),
                ("PropertyName", second ? "Teslim süresi (gün)" : "Ambalaj türü"), ("DataType", second ? "Integer" : "Choice"), ("Value", second ? "3" : "palet"),
                ("OptionLabel", second ? null : "Palet"), ("TenantId", run.TenantId), ("CreatedAt", run.Now), ("UpdatedAt", run.Now), ("Version", 1L));
        }
    }

    /// <summary>Tamamlanmış olay teslimleri: işleyici yalnızca bekleyen satırı alır.</summary>
    private static async Task EventDeliveriesAsync(Run run)
    {
        List<(Guid Id, string Entity, Guid Record, DateTimeOffset At)> events = [];
        await run.ReadAsync(
            "SELECT TOP 50 Id, EntityKey, RecordId, OccurredAt FROM platform.OutboxMessages WHERE TenantId = @tenant AND EntityKey IS NOT NULL AND RecordId IS NOT NULL ORDER BY OccurredAt, Id",
            r => events.Add((r.GetGuid(0), r.GetString(1), r.GetGuid(2), r.GetFieldValue<DateTimeOffset>(3))));
        foreach ((Guid id, string entity, Guid record, DateTimeOffset at) in events)
        {
            await run.InsertAsync("platform.EventDeliveries",
                ("Id", Guid.NewGuid()), ("EventId", id), ("TenantId", run.TenantId), ("Subscription", "ornek.abonelik"), ("EntityKey", entity), ("RecordId", record),
                ("Ordered", false), ("Status", 2), ("AttemptCount", 1), ("NextAttemptAt", at), ("CreatedAt", at), ("CompletedAt", at.AddSeconds(1)));
        }
    }

    private static async Task SupportReadsAsync(Run run)
    {
        List<(Guid Grant, Guid User, DateTimeOffset At)> grants = [];
        await run.ReadAsync("SELECT Id, UserId, GrantedAt FROM platform.SupportAccessGrants WHERE TenantId = @tenant ORDER BY GrantedAt, Id",
            r => grants.Add((r.GetGuid(0), r.GetGuid(1), r.GetFieldValue<DateTimeOffset>(2))));
        string[] paths = ["/api/crm/companies", "/api/crm/quotes", "/api/support/tickets", "/api/orders/orders"];
        for (int i = 0; i < Count && grants.Count > 0; i++)
        {
            (Guid grant, Guid user, DateTimeOffset at) = grants[i % grants.Count];
            await run.InsertAsync("platform.SupportAccessReads",
                ("Id", Guid.NewGuid()), ("GrantId", grant), ("TenantId", run.TenantId), ("UserId", user), ("At", at.AddMinutes(5 + i)), ("Method", "GET"),
                ("Path", paths[i % paths.Length]));
        }
    }

    /// <summary>Yalnızca gönderen adı ve yanıt adresi; firmaya özel SMTP kapalıdır (kimlik bilgisi yazılmaz).</summary>
    private static Task EmailSettingsAsync(Run run) =>
        run.InsertAsync("platform.TenantEmailSettings",
            ("TenantId", run.TenantId), ("FromName", "Şeker Lojistik"), ("ReplyTo", "info@sekerlojistik.demo"), ("UpdatedAt", run.Now),
            ("SmtpConsecutiveFailures", 0), ("SmtpEnabled", false), ("SmtpState", "None"), ("SmtpTestOk", false));

    /// <summary>Geri alınmış özellik kararları: yürürlükte bir karar bırakmaz, firmanın özellik hakları değişmez.</summary>
    private static async Task FeatureOverridesAsync(Run run)
    {
        string[] features = ["crm.sales-sequences", "crm.quick-campaigns", "crm.calendar-sync", "core.webhooks", "core.report-schedules"];
        for (int i = 0; i < Count; i++)
        {
            DateTimeOffset at = run.Now.AddDays(-200 + i);
            await run.InsertAsync("platform.TenantFeatureOverrides",
                ("Id", Guid.NewGuid()), ("TenantId", run.TenantId), ("FeatureKey", features[i % features.Length]), ("Allow", i % 2 == 0),
                ("Reason", "Örnek deneme kararı"), ("CreatedAt", at), ("RevokedAt", at.AddDays(2)), ("RevokeReason", "Deneme sona erdi"));
        }
    }

    private static string Hash() => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Guid.NewGuid().ToString()))).ToLowerInvariant();

    private sealed class Run(DbConnection connection, Guid tenantId, CancellationToken ct)
    {
        public Guid TenantId => tenantId;

        public DateTimeOffset Now { get; } = DateTimeOffset.UtcNow;

        /// <summary>Adımı, adını verdiği tabloda firmanın satırı yoksa çalıştırır.</summary>
        public async Task StepAsync(string table, Func<Run, Task> step)
        {
            int count = 0;
            await ReadAsync($"SELECT COUNT(*) FROM {Quote(table)} WHERE TenantId = @tenant", r => count = r.GetInt32(0));
            if (count > 0)
            {
                return;
            }

            try
            {
                await step(this);
            }
            catch (DbException error)
            {
                Console.WriteLine($"    {table}: örnek satır yazılamadı ({error.Message.Split('\n')[0].Trim()})");
            }
        }

        public async Task<List<Guid>> IdsAsync(string sql)
        {
            List<Guid> ids = [];
            await ReadAsync(sql, r => ids.Add(r.GetGuid(0)));
            return ids;
        }

        public async Task ReadAsync(string sql, Action<DbDataReader> read)
        {
            await using DbCommand command = connection.CreateCommand();
            command.CommandText = sql;
            Add(command, "@tenant", tenantId);
            await using DbDataReader reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                read(reader);
            }
        }

        public async Task InsertAsync(string table, params (string Column, object? Value)[] values)
        {
            await using DbCommand command = connection.CreateCommand();
            command.CommandText = $"INSERT INTO {Quote(table)} ({string.Join(", ", values.Select(v => $"[{v.Column}]"))}) "
                + $"VALUES ({string.Join(", ", values.Select((v, i) => v.Value is null ? "NULL" : $"@p{i}"))})";
            for (int i = 0; i < values.Length; i++)
            {
                if (values[i].Value is { } value)
                {
                    Add(command, $"@p{i}", value);
                }
            }

            await command.ExecuteNonQueryAsync(ct);
        }

        private static string Quote(string table) => string.Join('.', table.Split('.').Select(p => $"[{p}]"));

        private static void Add(DbCommand command, string name, object value)
        {
            DbParameter parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }
    }
}
