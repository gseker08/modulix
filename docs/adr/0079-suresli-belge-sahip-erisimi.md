# ADR-0079: Süreli belgede sahibin satır düzeyi erişimi

- Durum: Kabul edildi (26.12.2026)
- İlgili: ADR-0038 K3 (süreli belge), ADR-0042 (İnsan Kaynakları), ADR-0027 (kural altyapısı)

## Bağlam

Süreli belgeye erişim sahip kaydın erişimiydi. Çalışan kartını rehber ve organizasyon şeması için `hr.employees.read` olan herkes okuduğundan,
herkes bütün çalışanların özlük belgelerini (dosya, not ve geçmişiyle) görebiliyordu.

## Karar

- `Core.Contracts.Credentials.ICredentialOwnerAccess`: sahip türün kayıt deposu isteğe bağlı uygular ve işleme göre belgelerine erişilebilen
  sahip kimliklerini sorgu olarak verir (`null` = hepsi). Core modüle özel koşul bilmez.
- Belge deposu listede, tekil okumada, yazmada ve oluşturmada bu kümeyi uygular: okuma kümesi dışı 404 (oluşturmada "Kayıt bulunamadı"),
  okunan ama yazma kümesi dışı 403. Dosya, not ve geçmiş aynı yoldan geçer.
- Arayüzü uygulayan sahip veri kapsamlı olabilir; uygulamayan veri kapsamlı sahip eskisi gibi hata verir.
- İK: okuma `hr.employees.read` + (`hr.employees.personal` ya da kendi kartı); yazma `hr.employees.write` + `hr.employees.personal`. Destek
  erişimi "kendi kartı" sayılmaz. Araç ve sürücü belgelerinde davranış değişmez.
- Kural ve arka plan (sistem) kimliğinde kullanıcı yoktur; İK deposu bu kimlik için okumada kümeyi sınırlamaz (izinleri yine kural tanımından
  gelir, `hr.employees.read` aranır). Böylece belge süresi kuralları özlük belgelerini atlamaz. Yazmada sistem kimliğine ayrıcalık yoktur.
- `CredentialOwner.ReadPermission` `hr.employees.read` olarak kalır: özlük iznine çevrilseydi araç ve sürücü belgesi kuralı yazmak da özlük izni
  isterdi ve kural kimliğinin izinleri değişirdi.

## Sonuçlar

- `hr.employees.write` olup `hr.employees.personal` olmayan özel rol özlük belgesi yazamaz ve başkasınınkini göremez.
- Migration ve yeni izin anahtarı yoktur.

## Kalan risk

- `hr.employees.read` olan (özlük izni olmayan) kural yazarı özlük belgesi türünü kural koşulunda kullanabilir ve kural özlük belgeleri üzerinde
  çalışır. "Bildirim gönder" yalnızca kaydı görebilen alıcıya gider. Belge alanlarını başka kayda ya da iletiye taşıyan diğer kural eylemleri bu
  güvence için ayrıca denetlenmedi.
