namespace Modulix.ArchitectureTests;

/// <summary>
/// Kayıt paylaşımı kapsaması (ADR-0069). Sahip kümesini (<c>GetOwnersAsync</c>) çağıran her dosya üç listeden birinde olmalıdır:
/// <see cref="Shared"/> (paylaşımı uygular), <see cref="Excluded"/> (gerekçeyle dışarıda) ya da <see cref="Pending"/> (henüz
/// uygulanmadı; yalnızca küçülür, dilim 2'de Shared'a taşınır). Listede olmayan yeni çağıran testi kırar: yeni kapı paylaşımı
/// düşünmeden sahip kümesine dayanamaz.
/// </summary>
public class RecordShareCoverageTests
{
    private const string CallMarker = "GetOwnersAsync(";

    /// <summary>Paylaşımı uygulayan çağıranlar (boru hattı; CRM depoları sorguyu <c>RecordQuery.SharedIds</c> ile, bağ doğrulayıcılar <c>GetSharedIdsAsync</c> ile genişletir; alt kayıt ana kaydı izler).</summary>
    private static readonly HashSet<string> Shared =
    [
        "src/Modulix.Core/Records/RecordPipeline.cs",
        "src/Modulix.Infrastructure/Authorization/RecordAccessExplainer.cs",
        "src/Modulix.Infrastructure/Authorization/RecordShareService.cs",
        "src/Modulix.Modules.Crm/Records/ActivityChildStores.cs",
        "src/Modulix.Modules.Crm/Records/ActivityLinkTargets.cs",
        "src/Modulix.Modules.Crm/Records/CompanyContactRecordStore.cs",
        "src/Modulix.Modules.Crm/Records/CrmRecordStores.cs",
        "src/Modulix.Modules.Crm/Records/CrmSharedRecordVisibility.cs",
        "src/Modulix.Modules.Crm/Records/LeadAccess.cs",
        "src/Modulix.Modules.Crm/Records/LeadRecordStore.cs",
        "src/Modulix.Modules.Crm/Records/OpportunityChildStores.cs",
        "src/Modulix.Modules.Crm/Records/QuoteRecordStores.cs",
        "src/Modulix.Modules.Crm/Records/SalesSequenceRecordStores.cs",
    ];

    /// <summary>Paylaşımın bilinçli olarak uygulanmadığı dosyalar ve gerekçe.</summary>
    private static readonly IReadOnlyDictionary<string, string> Excluded = new Dictionary<string, string>
    {
        ["src/Modulix.Core.Contracts/Records/RecordAccess.cs"] = "Sözleşme tanımı; çağıran değil.",
        ["src/Modulix.Core/Records/RecordPipelinePorts.cs"] = "Sözleşme tanımı (IDataScopeService); çağıran değil.",
        ["src/Modulix.Infrastructure/Authorization/MembershipDataScope.cs"] = "Sahip kümesinin kendisini hesaplar.",
        ["src/Modulix.Infrastructure/Approvals/ApprovalService.cs"] = "Onay talebi kapsamı talep sahibine göredir (ADR-0084); talep paylaşılamaz.",
        ["src/Modulix.Infrastructure/Records/RecordAccess.cs"] = "Sahip kümesini modüllere iletir; karar vermez.",
        ["src/Modulix.Core/Reporting/ReportAccessStamp.cs"] = "Rapor damgası sahip kapsamına bağlıdır; paylaşım rapora sızmaz.",
        ["src/Modulix.Modules.Crm/Records/QuickCampaignRecordStores.cs"] = "Yalnızca okuyanın aktivite kapsamının sınırlı olup olmadığına bakar; kampanya sahipsizdir, paylaşılmaz.",
        ["src/Modulix.Modules.Crm/Reporting/SalesAnalytics.cs"] = "Toplu satış analizi sahip kapsamıyla sınırlı kalır.",
        ["src/Modulix.Modules.Crm/Records/SalesTargetScope.cs"] = "Satış hedefinin sahip kapsamı; hedef paylaşılamaz (ADR-0081).",
        ["src/Modulix.Modules.Crm/Reporting/SalesOverview.cs"] = "Toplu özet sahip kapsamıyla sınırlı kalır.",
        ["src/Modulix.Modules.Crm/Reporting/SalesTargetTreeService.cs"] = "Yalnızca \"kapsamınız kısıtlı\" uyarısı için sahip kümesinin var olup olmadığına bakar; gerçekleşen kayıt boru hattından (paylaşım dahil) gelir.",
        ["src/Modulix.Modules.Crm/Reporting/ForecastWorkflow.cs"] = "Tahmin akışı sahip kapsamıyla sınırlı kalır.",
        ["src/Modulix.Infrastructure/Lookups/LookupService.cs"] = "Atanabilir üye listesi (Assign kapsamı) kayıt aramaz; paylaşım kaydı görünür kılar, üye listesini değil.",
        ["src/Modulix.Api/Tenancy/Tenancy.cs"] = "Atanabilir üye listesi sahip kapsamıyla belirlenir.",
        ["src/Modulix.Modules.Contracts/Records/ContractCommitmentStore.cs"] = "İlk sürüm yalnızca CRM sahipli türleri (ADR-0069).",
        ["src/Modulix.Modules.Contracts/Records/ContractLinkTarget.cs"] = "İlk sürüm yalnızca CRM sahipli türleri (ADR-0069).",
        ["src/Modulix.Modules.Contracts/Records/ContractRecordStore.cs"] = "İlk sürüm yalnızca CRM sahipli türleri (ADR-0069).",
        ["src/Modulix.Modules.Fleet/Records/FleetOwnerScope.cs"] = "Araç, bakım ve araç belgesinin sahip kapsamı; filoda paylaşım ucu yok.",
        ["src/Modulix.Modules.Hr/Records/EmployeeRecordStore.cs"] = "Çalışan kartının sahip kapsamı (ADR-0082); kart paylaşılamaz.",
        ["src/Modulix.Modules.Logistics/Records/LogisticsOwnerScope.cs"] = "Lojistik talep, sevkiyat, sefer ve alt kayıtların sahip kapsamı (sürücü bağı dahil); lojistikte paylaşım ucu yok.",
        ["src/Modulix.Modules.Marketing/Records/CampaignLinkRecordStores.cs"] = "Bağ eklemeden önceki kampanya kapsamı denetimi; kampanyada paylaşım ucu yok.",
        ["src/Modulix.Modules.Marketing/Records/SegmentEngine.cs"] = "Segment hesabı sahip kapsamıyla sınırlı kalır.",
        ["src/Modulix.Modules.Warehouse/Records/WarehouseOwnerScope.cs"] = "Gümrük beyannamesi ve satırının sahip kapsamı (ADR-0083); beyanname paylaşılamaz.",
        ["src/Modulix.Modules.Orders/Records/OrderLinkTarget.cs"] = "İlk sürüm yalnızca CRM sahipli türleri (ADR-0069).",
        ["src/Modulix.Modules.Support/Records/SupportReader.cs"] = "İlk sürüm yalnızca CRM sahipli türleri (ADR-0069).",
    };

    /// <summary>Paylaşımı henüz uygulamayan CRM ve çekirdek çağıranlar. Yalnızca küçülür; şu an boş.</summary>
    private static readonly HashSet<string> Pending = [];

    [Fact]
    public void Every_owner_scope_caller_is_classified()
    {
        var unclassified = Callers()
            .Where(f => !Shared.Contains(f) && !Excluded.ContainsKey(f) && !Pending.Contains(f))
            .ToList();

        Assert.True(unclassified.Count == 0,
            "GetOwnersAsync çağıran dosya Shared/Excluded/Pending listelerinden birine eklenmeli (ADR-0069): " + string.Join(", ", unclassified));
    }

    [Fact]
    public void Classified_files_still_call_owner_scope()
    {
        // Listeler yalnızca küçülür: artık çağırmayan dosyanın satırı silinir.
        var callers = Callers().ToHashSet();
        var stale = Shared.Concat(Excluded.Keys).Concat(Pending).Where(f => !callers.Contains(f)).ToList();

        Assert.True(stale.Count == 0, "Artık GetOwnersAsync çağırmayan dosya listeden çıkarılmalı: " + string.Join(", ", stale));
    }

    [Fact]
    public void Lists_do_not_overlap()
    {
        var overlap = Shared.Intersect(Excluded.Keys).Concat(Shared.Intersect(Pending)).Concat(Excluded.Keys.Intersect(Pending)).ToList();

        Assert.Empty(overlap);
    }

    private static List<string> Callers()
    {
        var root = RepositoryLayout.Root.FullName;
        return [.. new DirectoryInfo(Path.Combine(root, "src")).EnumerateFiles("*.cs", SearchOption.AllDirectories)
            .Where(f => !f.FullName.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                && !f.FullName.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(f => File.ReadAllText(f.FullName).Contains(CallMarker, StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(root, f.FullName).Replace(Path.DirectorySeparatorChar, '/'))
            .Order(StringComparer.Ordinal)];
    }
}
