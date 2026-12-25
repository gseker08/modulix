using System.Globalization;
using Modulix.Shared.Ai;
using Modulix.Shared.Crm;

namespace Modulix.Web.Services;

/// <summary>Öneri listesindeki durum sekmesi.</summary>
public enum AiProposalTab
{
    Open,
    Applied,
    Closed,
    All,
}

/// <summary>Ayrıntı sayfasında yapılabilecekler. <see cref="CloseOnly"/>: ret düğmesi "Kapat" olur (yarıda kalan öneri).</summary>
public sealed record AiProposalActions(bool CanApprove, bool CanReject, bool CanCancel, bool CloseOnly);

/// <summary>Başarısız onay ya da retten sonra ekranın yapacakları.</summary>
public sealed record AiProposalFailure(bool Reload, bool AddChangedHint, bool BlockApprove);

/// <summary>Yapay zekâ önerisi ekranlarının etiketleri ve saf yardımcıları (ADR-0047 dilim 4).</summary>
public static class AiProposalText
{
    public const string LeadKey = "crm.lead";
    public const string OpportunityKey = "crm.opportunity";
    public const string ActivityKey = "crm.activity";
    public const string AssigneeField = "assigneeId";
    public const string LinkField = "link";
    public const string DueDateField = "dueDate";
    public const string SubjectField = "subject";

    public static AiProposalTab TabOf(string status) => status switch
    {
        "Pending" or "Applying" => AiProposalTab.Open,
        "Applied" or "AppliedPartially" => AiProposalTab.Applied,
        _ => AiProposalTab.Closed,
    };

    public static bool InTab(AiProposalTab tab, string status) => tab == AiProposalTab.All || TabOf(status) == tab;

    public static string StatusLabel(string status) => status switch
    {
        "Pending" => Texts.GetOr("ai.proposals.status.pending", "Onay bekliyor"),
        "Applying" => Texts.GetOr("ai.proposals.status.applying", "Uygulanıyor"),
        "Applied" => Texts.GetOr("ai.proposals.status.applied", "Uygulandı"),
        "AppliedPartially" => Texts.GetOr("ai.proposals.status.applied-partially", "Kısmen uygulandı"),
        "Failed" => Texts.GetOr("ai.proposals.status.failed", "Uygulanamadı"),
        "Rejected" => Texts.GetOr("ai.proposals.status.rejected", "Reddedildi"),
        "Expired" => Texts.GetOr("ai.proposals.status.expired", "Süresi doldu"),
        "Unknown" => Texts.GetOr("ai.proposals.status.unknown", "Sonuç belirsiz"),
        _ => status,
    };

    public static string StatusDescription(string status) => status switch
    {
        "Pending" => Texts.GetOr("ai.proposals.statusText.pending", "Onayınızı bekliyor. Onaylamadan hiçbir kayıt değişmez."),
        "Applying" => Texts.GetOr("ai.proposals.statusText.applying", "Onay verildi ama işlem tamamlanmadı. Yeniden deneyebilir ya da öneriyi kapatabilirsiniz."),
        "Applied" => Texts.GetOr("ai.proposals.statusText.applied", "Öneri onaylandı ve uygulandı."),
        "AppliedPartially" => Texts.GetOr("ai.proposals.statusText.applied-partially", "İşlem yapıldı ama bir bölümü tamamlanamadı."),
        "Failed" => Texts.GetOr("ai.proposals.statusText.failed", "Öneri onaylandı ama uygulanamadı."),
        "Rejected" => Texts.GetOr("ai.proposals.statusText.rejected", "Öneri reddedildi, hiçbir kayıt değişmedi."),
        "Expired" => Texts.GetOr("ai.proposals.statusText.expired", "Onay süresi doldu, hiçbir kayıt değişmedi."),
        "Unknown" => Texts.GetOr("ai.proposals.statusText.unknown", "Sonuç bilinmiyor. İşlem yapılmış olabilir, kayıttan kontrol edin."),
        _ => string.Empty,
    };

    public static string StatusBadge(string status) => status switch
    {
        "Pending" => "stage-open",
        "Applying" or "AppliedPartially" => "stage-negotiation",
        "Applied" => "stage-won",
        "Failed" => "stage-lost",
        "Unknown" => "stage-onhold",
        _ => "stage-cancelled",
    };

    /// <summary>Değişiklik tablosunun başlığı: uygulanan öneride geçmiş, kapanmış öneride "önerilen", açık öneride "yapılacak".</summary>
    public static string ChangesTitle(string status) => TabOf(status) switch
    {
        AiProposalTab.Applied => Texts.GetOr("ai.proposals.detail.changesApplied", "Yapılan değişiklik"),
        AiProposalTab.Closed => Texts.GetOr("ai.proposals.detail.changesProposed", "Önerilen değişiklik"),
        _ => Texts.GetOr("ai.proposals.detail.changes", "Yapılacak değişiklik"),
    };

    /// <summary>Sunucunun notu (Türkçe) yalnızca uygulanamayan ve kısmen uygulanan öneride gösterilir.</summary>
    public static string? VisibleNote(AiProposalDto proposal) =>
        proposal.Status is "Failed" or "AppliedPartially" && !string.IsNullOrWhiteSpace(proposal.Note) ? proposal.Note : null;

    /// <summary>
    /// Sayfa açıkken süresi geçen açık öneri sunucudaki gibi sunulur: bekleyen "süresi doldu", yarıda kalan (iş yapılmış olabilir)
    /// "sonuç belirsiz".
    /// </summary>
    public static string EffectiveStatus(string status, DateTimeOffset expiresAt, DateTimeOffset now) => status switch
    {
        "Pending" when expiresAt <= now => "Expired",
        "Applying" when expiresAt <= now => "Unknown",
        _ => status,
    };

    /// <summary><paramref name="stale"/>: güncel hal yüklenemedi; eski sürümle işlem yapılamaz.</summary>
    public static AiProposalActions Actions(string status, DateTimeOffset expiresAt, DateTimeOffset now, bool stale = false) =>
        (stale ? null : EffectiveStatus(status, expiresAt, now)) switch
        {
            "Pending" => new(CanApprove: true, CanReject: true, CanCancel: true, CloseOnly: false),
            "Applying" => new(CanApprove: true, CanReject: true, CanCancel: false, CloseOnly: true),
            _ => new(CanApprove: false, CanReject: false, CanCancel: false, CloseOnly: false),
        };

    /// <summary>Onay ve ret ucunun hata koduna (409) karşılık ekranın yapacakları.</summary>
    public static AiProposalFailure FailureOf(string? code) => code switch
    {
        "Changed" => new(Reload: true, AddChangedHint: true, BlockApprove: false),
        "AlreadyDecided" or "Expired" => new(Reload: true, AddChangedHint: false, BlockApprove: false),
        "Disabled" or "KeyRevoked" => new(Reload: false, AddChangedHint: false, BlockApprove: true),
        _ => new(Reload: false, AddChangedHint: false, BlockApprove: false),
    };

    /// <summary>Onayı kapatan hatanın sayfada kalan uyarısı: iptal edilmiş anahtarda sunucunun iletisi, aksi halde firma ayarı metni.</summary>
    public static string BlockedWarning(string? code, string message) =>
        code == "KeyRevoked" ? message : Texts.GetOr("ai.proposals.disabled", "Öneriler bu firmada kapalı. Yöneticiniz açana kadar onaylanamaz.");

    /// <summary>Bilinmeyen aksiyon ham anahtarıyla gösterilir.</summary>
    public static string ActionLabel(string key) => key switch
    {
        "crm.follow-up.create" => Texts.GetOr("ai.proposals.action.crm.follow-up.create", "Takip aktivitesi oluştur"),
        _ => Texts.GetOr("ai.proposals.action." + key, key),
    };

    /// <summary>Listede öneriyi ayırt eden ad: yazılacak konu; konu yoksa aksiyon etiketi.</summary>
    public static string ProposalName(AiProposalDto proposal)
    {
        string? subject = proposal.Changes.FirstOrDefault(c => c.Field == SubjectField)?.After;
        return string.IsNullOrWhiteSpace(subject) ? ActionLabel(proposal.ActionKey) : subject;
    }

    public static string FieldLabel(string field) => field switch
    {
        SubjectField => Texts.GetOr("ai.proposals.field.subject", "Konu"),
        "description" => Texts.GetOr("ai.proposals.field.description", "Açıklama"),
        DueDateField => Texts.GetOr("ai.proposals.field.dueDate", "Son tarih"),
        AssigneeField => Texts.GetOr("ai.proposals.field.assigneeId", "Atanan"),
        LinkField => Texts.GetOr("ai.proposals.field.link", "Bağlı kayıt"),
        _ => Texts.GetOr("ai.proposals.field." + field, field),
    };

    public static string EntityLabel(string entityKey) => entityKey switch
    {
        LeadKey => Texts.GetOr("ai.proposals.entity.crm.lead", "Müşteri adayı"),
        OpportunityKey => Texts.GetOr("ai.proposals.entity.crm.opportunity", "Fırsat"),
        _ => entityKey,
    };

    /// <summary>"crm.lead:guid" biçimindeki bağlantı değerini ayırır.</summary>
    public static bool TryParseLink(string? value, out string entityKey, out Guid id)
    {
        entityKey = string.Empty;
        id = Guid.Empty;
        if (value is null)
        {
            return false;
        }

        int separator = value.IndexOf(':', StringComparison.Ordinal);
        if (separator <= 0 || !Guid.TryParse(value.AsSpan(separator + 1), out id))
        {
            return false;
        }

        entityKey = value[..separator];
        return true;
    }

    /// <summary>Kaydın arayüz adresi; sayfası olmayan türde null.</summary>
    public static string? RecordPath(string entityKey, Guid id) => entityKey switch
    {
        LeadKey => $"crm/leadler/{id}",
        OpportunityKey => $"crm/firsatlar/{id}",
        _ => null,
    };

    /// <summary>Tarih alanı firmanın biçimiyle, diğer değerler olduğu gibi; boş değer tire.</summary>
    public static string PlainValue(string field, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "—";
        }

        return field == DueDateField && DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day)
            ? CrmLabels.Date(day)
            : value;
    }
}

/// <summary>
/// Hedef kayıt ve kullanıcı adlarını yetkili uçlardan, kimlik başına bir kez çözer. Erişilemeyen kayıt null olarak saklanır; ham kimlik
/// hiçbir zaman gösterilmez.
/// </summary>
public sealed class AiProposalNames(ApiClient api)
{
    private const string UserLookup = "crm.activity.owner";

    private readonly Dictionary<(string Entity, Guid Id), string?> records = [];
    private readonly Dictionary<Guid, string> users = [];

    public async Task ResolveAsync(IReadOnlyCollection<AiProposalDto> proposals, bool includeChanges)
    {
        HashSet<(string Entity, Guid Id)> targets = [.. proposals.Select(p => (p.TargetEntityKey, p.TargetRecordId))];
        HashSet<Guid> userIds = [];
        if (includeChanges)
        {
            foreach (AiProposalChangeDto change in proposals.SelectMany(p => p.Changes))
            {
                foreach (string? value in new[] { change.Before, change.After })
                {
                    if (change.Field == AiProposalText.AssigneeField && Guid.TryParse(value, out Guid userId))
                    {
                        userIds.Add(userId);
                    }
                    else if (change.Field == AiProposalText.LinkField && AiProposalText.TryParseLink(value, out string entity, out Guid id))
                    {
                        targets.Add((entity, id));
                    }
                }
            }
        }

        foreach ((string Entity, Guid Id)[] chunk in targets.Where(t => !records.ContainsKey(t)).Chunk(6))
        {
            string?[] found = await Task.WhenAll(chunk.Select(t => RecordNameAsync(t.Entity, t.Id)));
            for (int i = 0; i < chunk.Length; i++)
            {
                records[chunk[i]] = found[i];
            }
        }

        if (userIds.Count > 0)
        {
            await LookupNames.ResolveAsync(api, UserLookup, userIds, users);
        }
    }

    /// <summary>Kaydın adı: henüz çözülmediyse "…", erişilemiyorsa "Kayda erişilemiyor".</summary>
    public string RecordName(string entityKey, Guid id) => !records.TryGetValue((entityKey, id), out string? name)
        ? "…"
        : name ?? Texts.GetOr("ai.proposals.target.unavailable", "Kayda erişilemiyor");

    /// <summary>Kaydın bağlantısı; yalnızca adı okunabilen kayıtta.</summary>
    public string? RecordLink(string entityKey, Guid id) =>
        records.TryGetValue((entityKey, id), out string? name) && name is not null ? AiProposalText.RecordPath(entityKey, id) : null;

    public string UserName(Guid id) => users.TryGetValue(id, out string? name) && name != "—"
        ? name
        : Texts.GetOr("ai.proposals.user.unknown", "Bilinmeyen kullanıcı");

    private async Task<string?> RecordNameAsync(string entityKey, Guid id) => entityKey switch
    {
        AiProposalText.LeadKey => (await api.GetAsync<LeadDto>($"/api/crm/leads/{id}")).Value?.Subject,
        AiProposalText.OpportunityKey => (await api.GetAsync<OpportunityDto>($"/api/crm/opportunities/{id}")).Value?.Title,
        _ => null,
    };
}
