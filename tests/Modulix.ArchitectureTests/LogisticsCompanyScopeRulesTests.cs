using System.Text.RegularExpressions;

namespace Modulix.ArchitectureTests;

/// <summary>
/// Lojistikte talep, sevkiyat, sefer, durak, teslim kanıtı ve masraf şirket kapsamlıdır (ADR-0008, ADR-0038). Boru hattını atlayan okuma
/// <c>Context.Data.Set&lt;T&gt;()</c> ile yapılırsa şirket süzgeci uygulanmaz ve başka şirketin kaydı sızar. Bu test yeni bir ham
/// <c>Set&lt;T&gt;</c> kullanımını yakalar: okuma <c>LogisticsStoreContext.ScopedSet&lt;T&gt;()</c> ile yapılır ya da kullanım (kimlikle bulunan üst kayıt,
/// kayıt zaten kapsamdan geçmiş, bilerek tenant geneli birleştirme taşıyıcısı) gerekçesiyle <see cref="Allowed"/> listesine eklenir. Liste yalnızca küçülür; tek istisna birleştirme taşıyıcılarıdır
/// (<c>*.Merge.cs</c>, ADR-0013): bu dosyalar yalnız başvuru sayar ve taraf kimliğini değiştirir, başka okuma eklenmez.
/// </summary>
public class LogisticsCompanyScopeRulesTests
{
    private const string LogisticsProject = "src/Modulix.Modules.Logistics";

    /// <summary>İzin verilen dosyalar (proje köküne göre) ve gerekçe.</summary>
    private static readonly IReadOnlyDictionary<string, string> Allowed = new Dictionary<string, string>
    {
        ["Records/CargoRecordStores.cs"] = "Depo içi aramalar: talep dış referansı tekilliği bilerek tenant genelidir (aynı dış kayıt iki şirkette açılmaz; yalnızca \"zaten var\" döner), devralınan şirket ve sevkiyat varlığı yazılan kaydın üst kaydına bakar.",
        ["Records/CargoRecordStore.Merge.cs"] = "Birleştirme taşıyıcısı (ADR-0013): tarafa başvuran kayıtlar bilerek tenant genelinde okunur (birleşen tarafın başvurusu hiçbir şirkette eski kimlikte kalmasın) ve yalnız taraf kimliği değişir; dışarıya kayıt içeriği dönmez, yalnız sayı.",
        ["Records/TripRecordStore.Merge.cs"] = "Birleştirme taşıyıcısı (ADR-0013): tarafa başvuran kayıtlar bilerek tenant genelinde okunur (birleşen tarafın başvurusu hiçbir şirkette eski kimlikte kalmasın) ve yalnız taraf kimliği değişir; dışarıya kayıt içeriği dönmez, yalnız sayı.",
        ["Records/TripExpenseRecordStore.Merge.cs"] = "Birleştirme taşıyıcısı (ADR-0013): tarafa başvuran kayıtlar bilerek tenant genelinde okunur (birleşen tarafın başvurusu hiçbir şirkette eski kimlikte kalmasın) ve yalnız taraf kimliği değişir; dışarıya kayıt içeriği dönmez, yalnız sayı.",
        ["Records/LogisticsTimelineSources.cs"] = "Zaman çizelgesi kaynakları: kimliği verilmiş kayıtların görünen adı; kayıt boru hattında zaten kapsamdan geçmiştir.",
        ["Records/TripExpenseRecordStore.cs"] = "Masraf deposu: kimlikle bulunan seferin şirketi ve durumu (devralma, aktarım doğrulaması).",
        ["Records/TripRecordStores.cs"] = "Sefer ve durak depoları: kimlikle bulunan sefer, numara öneki ve durak kuralları; boru hattı kapsamı uygular.",
        ["Records/DeliveryProofRecordStore.cs"] = "Teslim kanıtı deposu: kimlikle bulunan sevkiyatın şirketi ve durumu (devralma).",
        ["Lifecycle/TrackingPortal.cs"] = "Oturumsuz müşteri takibi: şirket bağlamı yoktur, tek yetki bağlantı belirtecidir; sevkiyat ve teslim kanıtı belirteçle bulunan bağlantının kimliğiyle okunur.",
        ["Lifecycle/TripPlanner.cs"] = "Planlayıcı: sevkiyat şirket denetimi ayrıca yapılır; durak sorguları kimlikle bağlanan kayıtlardır; sürücü ve araç çakışması bilerek tenant genelinde aranır (ortak kaynak), erişilemeyen şirketin sefer numarası iletiye yazılmaz.",
    };

    private static readonly Regex RawSet = new(@"(?<![A-Za-z0-9_])Set<(TransportRequest|Shipment|Trip|TripStop|DeliveryProof|TripExpense)>", RegexOptions.Compiled);

    [Fact]
    public void Company_scoped_logistics_sets_are_read_through_ScopedSet_unless_allowed()
    {
        var problems = new List<string>();
        foreach (var (relative, text) in Sources())
        {
            if (Allowed.ContainsKey(relative))
            {
                continue;
            }

            foreach (Match match in RawSet.Matches(text))
            {
                int line = text.AsSpan(0, match.Index).Count('\n') + 1;
                problems.Add($"{LogisticsProject}/{relative}:{line} ham '{match.Value}' kullanıyor. Şirket süzgeci uygulanmaz: " +
                             "LogisticsStoreContext.ScopedSet<T>() kullanın ya da gerekçesiyle LogisticsCompanyScopeRulesTests.Allowed listesine ekleyin.");
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [Fact]
    public void Allowed_files_still_use_the_raw_set()
    {
        var sources = Sources().ToDictionary(s => s.Relative, s => s.Text, StringComparer.Ordinal);
        var stale = Allowed.Keys.Where(k => !sources.TryGetValue(k, out string? text) || !RawSet.IsMatch(text)).ToList();

        Assert.True(stale.Count == 0, "Artık ham Set<T> kullanmayan dosya izin listesinde: " + string.Join(", ", stale));
    }

    private static IEnumerable<(string Relative, string Text)> Sources()
    {
        string root = Path.Combine(RepositoryLayout.Root.FullName, LogisticsProject);
        Assert.True(Directory.Exists(root), $"{LogisticsProject} bulunamadı.");
        foreach (string file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            string relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.StartsWith("obj/", StringComparison.Ordinal) || relative.StartsWith("bin/", StringComparison.Ordinal))
            {
                continue;
            }

            yield return (relative, File.ReadAllText(file));
        }
    }
}
