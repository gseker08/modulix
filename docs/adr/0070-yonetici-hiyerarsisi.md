# ADR-0070: Yönetici hiyerarşisi (okuma kapsamı)

- **Durum:** Kabul edildi, 20 Aralık 2026.
- **Bağlam:** Kayıt kapsamı sahip kümesine dayanır (ADR-0026 K2, ADR-0030). Yöneticinin ekibinin kayıtlarını rol kapsamını genişletmeden görebilmesi istenir; ADR-0069 paylaşımı tek kayıt içindir, hiyerarşi toplu görünürlüktür.

## Kararlar

- **K1 Yalnız okuma:** hiyerarşi yalnızca okuma kümesini genişletir. Yazma kümesi (güncelle, sil, ata, paylaş) temel okuma kümesiyle kesilir; yönetici astın kaydını okur ama değiştiremez.
- **K2 Tavan:** platform kapsam tavanı Own (Kendi) ise hiyerarşi eklenmez; tavan daha genişse hiyerarşi korunur.
- **K3 Kapsam:** destek üyeliği (ADR-0028) ast sayılmaz; etkin olmayan (pasif) ast hiyerarşide kalır, kayıtları yöneticide görünür kalır.
- **K4 Derinlik ve kip:** `core.hierarchy.depth` varsayılan 3, 1-100 arası (dışı reddedilir). `core.hierarchy.mode` varsayılan `off` (bugünkü sonuç); `manager` doğrudan yönetici zincirini açar. Pozisyon (kadro) kipi [ADR-0071](0071-pozisyon-hiyerarsisi.md) ile eklendi; `core.hierarchy.mode` artık `off|manager|position`.
- **K5 Veri:** `core.MembershipManagers(MembershipId, ManagerMembershipId)` tenant tablosudur (RLS, `ITenantEntity`); üyelik başına en çok bir doğrudan yönetici. Departman (BU) yöneticisi otomatik olarak hiyerarşi yöneticisi sayılmaz; atama açıkça yapılır.
- **K6 Atama:** `PUT /api/users/{id}/manager` (`core.users.manage`); ikisi de aynı tenant'ta ve etkin olmalı, destek üyeliği reddedilir, kendisi ve döngü (zincir baştan sona yürünür) 422. Denetim, etkin-durum ve zincir kontrolü tek serileştirilebilir işlemde yapılır; kilit çakışmasında (1205) bir kez yeniden denenir, yine olursa 409.
- **K7 Yetki yükseltme koruması:** yönetici (sistem rolü) olmayan işlemci, kendisini ya da yönetici zincirinde kendisi bulunan bir üyeyi başka birinin yönetici zincirine koyamaz (403); aksi halde `core.users.manage` sahibi kendini yönetici yapıp kayıtları okurdu. Yönetici rolü olan kullanıcının hesabını yalnızca yönetici değiştirebilir. **Kabul edilen risk:** üçüncü kişiye atama serbesttir; `core.users.manage` sahibi bir kişiyi başkasının yöneticisi yaparak o kişiye okuma görünürlüğü verebilir. İzin zaten kullanıcı yönetimini kapsadığından ve her değişiklik denetim kaydına yazıldığından kabul edildi.
- **K8 Tuzak:** yazma kümesi temel okuma kümesiyle kesilir (`Intersect(okuma, işlem)`; `null` tenant geneli demektir, diğer küme olduğu gibi kalır). Kesişim hiyerarşi eklenmiş okumayla yapılmaz: okuma=Ekip, yazma=Tümü (null) rolünde `Intersect(okuma+hiyerarşi, null)` hiyerarşiyi yazma kümesine taşırdı. Kesişim her zaman temel okumayla kurulur.
