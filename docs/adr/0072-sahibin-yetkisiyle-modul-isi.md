# ADR-0072: Sahibin yetkisiyle çalışan modül işi

- **Durum:** Kabul edildi, 22 Aralık 2026.
- **Bağlam:** Zamanlanmış modül işi (ADR-0046) oturumsuz, aboneliğin bildirdiği izinlerle ve sistem kimliğiyle çalışır. Toplu silme gibi kullanıcının kurduğu zamanlı ve yinelenen işler ise kurucunun yetkisiyle çalışmalı: kayıt boru hattı (izin, kapsam, hassas alan, denetim, outbox) kurucunun rolü ve kapsamıyla işlemeli, kurucunun yetkisi sonradan alınırsa iş durmalıdır. Raporlama zamanlayıcısı (`ReportScheduleRunner`) bunu kendi koduyla yapar; modül bu yolu yazamaz (Infrastructure'a başvuramaz, kendi `BackgroundService`'ini yazamaz).

## Kararlar

- **K1 Sistem kimliği reddedildi:** işi sistem kimliğine geniş izin vererek çalıştırmak, kaydı yapan kullanıcının kapsamını ve izin değişikliğini atlatır, denetim kaydında "kim" kaybolur ve yetki yükselmesi olur. Çalışma sahibin kimliğiyle olur.
- **K2 Uzantı noktası:** `Core.Contracts/Modules/IOwnerAuthorityScopes.RunAsAsync(moduleKey, ownerUserId, work)`; uygulaması host'ta (`Api/Jobs/OwnerAuthorityScopes`). Sonuç `OwnerRunResult<T>`: çalıştı ya da yalnızca enum kodlu bir nedenle durdu (`TenantNotOperational`, `ModuleNotWritable`, `OwnerNotActiveMember`); bağlam dışı çağrı `InvalidOperationException` atar.
- **K3 Koruma:** yalnızca `ModuleJobDefinition.AllowsOwnerAuthority` açık bir işin çalışması sırasında ve işin kendi modülü için çağrılabilir. Bayrağı yalnızca `ModuleJobRunner` işaretler (kapsam başına `ActiveModuleJob`); olay abonelikleri, uç noktalar ve arayüz işaretleyemez. Tenant parametre değildir: işin ortam tenant bağlamından alınır. `OwnerAuthorityRulesTests` uç nokta klasörlerinin ve `Modulix.Web`/`Modulix.Shared`'ın arayüze başvurmasını yasaklar.
- **K4 Her çağrıda yeniden denetim:** tenant `TenantStatusRules.Operational`, modül lisansı yazılabilir (`IModuleLicense.AllowsAsync(write: true)`), sahibin o tenant'ta `MembershipStatus.Active` üyeliği (destek üyeliği reddedilir). Önbellek ya da işin başında bir kez denetim yoktur; iş uzun sürse de her `RunAsAsync` çağrısı yeniden bakar.
- **K5 Taze kapsam:** iş, `ITenantScopeFactory` ile `TenantContext(tenant, sahip, üyelik)` kurulmuş yeni bir kapsamda çalışır ve kapsam iş bitince atılır; sistem kapsamına sahip kimliği sızmaz.

## Tehdit modeli

- **Kimlik taklidi:** modül başka bir tenant'ın ya da rastgele bir kullanıcının kimliğini veremez: tenant ortamdan gelir, sahibin o tenant'ta etkin üyeliği aranır (başka tenant'ın kullanıcısı `OwnerNotActiveMember`). Sahibin kimliğini işin kaydı belirler; bu kayıt kayıt boru hattıyla ve kurucunun yetkisiyle yazılır (sonraki PR'lar).
- **Bayat yetki:** sahip pasifleştirildi, destek üyeliğine alındı, tenant askıya alındı ya da lisans salt okunur oldu: sonraki çağrı çalışmadan durur. Rol ya da kapsam daralması kayıt boru hattında her çağrıda zaten uygulanır (yetki sunucuda ve sorgu seviyesinde).
- **HTTP ile çağrı:** arayüz yalnızca zamanlayıcının kurduğu kapsamda çalışır; istek kapsamında `ActiveModuleJob` boştur, çağrı reddedilir. Uç noktalar ve arayüz projeleri arayüze mimari testle başvuramaz.
- **Kabul edilen risk:** bayraklı iş kodu sahibin tüm yetkisini kullanabilir; bu yüzden bayrak yalnızca kod incelemesinden geçen iş tanımında verilir ve iş kaydı her zaman sahibin izin kümesiyle sınırlıdır.
