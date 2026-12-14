# ADR-0069: Kayıt paylaşımı

- **Durum:** Kabul edildi, 14 Aralık 2026 (ilk dilim: altyapı; davranış değişmez).
- **Bağlam:** Kayıt kapsamı yalnızca sorumlu (sahip) kümesine dayanır (ADR-0026 K2, ADR-0030). Tek kayıtı, rolün kapsamını genişletmeden başka üyeye ya da ekibe açmak ADR-0026 K2 ve ADR-0030'da ertelenmişti.

## Kararlar

- **K1 Veri:** `core.RecordShares(EntityKey, RecordId, TargetKind User|Team, TargetMembershipId | TargetTeamId, Rights, GrantedByMembershipId, CreatedAt)` tenant tablosudur (RLS, `ICompanyShared`); hedef tam olarak biri dolu (CHECK); `UNIQUE(TenantId, EntityKey, RecordId, hedef)` süzgeçli; üyelik ve ekip silinince satır silinir.
- **K2 Haklar:** bayrak: Read=1, Update=2, Delete=4, Assign=8, Share=16. Okuma örtük zorunludur: Read'siz satır hiçbir hak vermez. Paylaşım izin anahtarı vermez, yalnızca kayıt kapsamını genişletir; şirket kapsamı ve hassas alan paylaşımla aşılmaz.
- **K3 Hedef:** etkin üye ya da elle kurulan ekip. Departman varsayılan ekibi (ADR-0068) ve destek üyeliği (ADR-0028) hak almaz.
- **K4 Uygulama:** sahip kümesine ekleme yapılmaz. Merkezi `IRecordShareResolver` (istek başına hesap, süreç önbelleği yok, en çok 5000 en yeni kimlik) ve `RecordQuery.SharedIds` ("sahip kümesinde VEYA kimlik kümesinde"). Paylaşım ana kaydın anahtarıyla aranır, alt kayda ayrı satır yoktur.
- **K5 Kapsama testi:** `RecordShareCoverageTests` `GetOwnersAsync` çağıran her dosyayı Shared, Excluded ya da Pending (yalnız küçülür) olarak sınıflar; yeni çağıran sınıflandırılmadan testi kırar.
- **K6 Dilimler:** bu dilim yalnızca altyapıdır (tablo, çözücü, `SharedIds`, test); boru hattı kapıları, CRM mağazaları, uçlar, izinler ve ekranlar sonraki dilimlerdedir.
- **Uygulama durumu (PR-2):** `RecordPipeline` paylaşımı uygular: tek kayıtta ve yazma kapısında sahip kapsamı başarısızsa `HasRightAsync` (ana kayıtta; alt kayıtta ana kimlik depodan bilinmediği için uygulanmaz), listede `SharedIds`; kayıt silinince ve birleştirmede kaynak kayıt gidince `IRecordShareCleanup` satırları aynı `SaveChanges` içinde siler. CRM'de `CrmRecordStore.QueryAsync` ana sahipli türlerde süzgeci "kapsam VEYA paylaşılmış" yapar. `RecordShareCoverageTests`'te `RecordPipeline` Shared'a taşındı, `LookupService` Excluded'a (atanabilir üye listesi); CRM'in doğrudan `GetOwnersAsync` çağıran bağlantı/alt kayıt dosyaları Pending'de kalır (alt kayıtlar ve çapraz kayıt görünürlüğü sonraki dilim). Sorumlu değiştirme: yeni sorumlu her zaman kişinin kendi atama kapsamında olmalıdır (paylaşım bunu genişletmez); kayda yalnız paylaşımla erişen kişi ayrıca Atama hakkını taşımalıdır. Uçlar, izinler ve ekranlar henüz yoktur.
