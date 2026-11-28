# Çeviri anadil kontrolü: CRM kalan ekranları (ADR-0034, aşama 4)

Bu belge, CRM'in kalan üç ekranının (Ek ücret kuralları, Müşteri adayı puanı, Teklif ayrıntısındaki ek ücret hesabı) sözlüğe taşınmasıyla eklenen **İngilizce (en)** ve **Azerice (az)** metinleri anadili konuşan bir gözden geçiren için toplar. Türkçe (tr) metinler kaynaktır; en/az metinleri taslaktır ve anadil kontrolünden geçmemiştir. Nasıl gözden geçirileceği ve değişmeyecek öğeler için [ceviri-anadil-kontrol-e8.md](ceviri-anadil-kontrol-e8.md) belgesine bakın (yer tutucular `{0}`, `{1}`, `{2}` aynı sayıda kalır; anahtar adları değişmez).

Toplam 142 anahtar.

| Anahtar | Nerede | Türkçe (kaynak) | English | Azərbaycanca | Öneri |
|---|---|---|---|---|---|
| `crm.quoteDetail.reportingCurrencyHint` | Teklif ayrıntısı: ek ücret hesabı bölümü | Boşsa gösterge yoktur. Kur, kur defterinden teklif tarihine göre otomatik alınır; toplamı değiştirmez. | If empty, there is no reference amount. The rate is taken automatically from the rate book by the quote date; it does not change the total. | Boşdursa, göstərici yoxdur. Məzənnə məzənnə dəftərindən təklif tarixinə görə avtomatik götürülür; cəmi dəyişmir. | |
| `crm.quoteDetail.surcharge.title` | Teklif ayrıntısı: ek ücret hesabı bölümü | Ek ücret hesabı | Surcharge calculation | Əlavə haqq hesablaması | |
| `crm.quoteDetail.surcharge.note` | Teklif ayrıntısı: ek ücret hesabı bölümü | Taslak teklife uygulanan ek ücret kuralları ({0}) | Surcharge rules applied to the draft quote ({0}) | Layihə təklifə tətbiq olunan əlavə haqq qaydaları ({0}) | |
| `crm.quoteDetail.surcharge.captionApplied` | Teklif ayrıntısı: ek ücret hesabı bölümü | Uygulanan ek ücretler | Applied surcharges | Tətbiq olunan əlavə haqqlar | |
| `crm.quoteDetail.surcharge.colAmount` | Teklif ayrıntısı: ek ücret hesabı bölümü | Tutar | Amount | Məbləğ | |
| `crm.quoteDetail.surcharge.total` | Teklif ayrıntısı: ek ücret hesabı bölümü | Toplam ek ücret | Total surcharges | Cəmi əlavə haqq | |
| `crm.quoteDetail.surcharge.skippedTitle` | Teklif ayrıntısı: ek ücret hesabı bölümü | Uygulanmayan kurallar | Rules not applied | Tətbiq olunmayan qaydalar | |
| `crm.surcharge.title` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Ek ücret kuralları | Surcharge rules | Əlavə haqq qaydaları | |
| `crm.surcharge.subtitle` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Koşulu sağlayan etkin kurallar tekliflere ek ücret olarak eklenir: sabit tutar, yüzde, asgari bedel ve süreye bağlı ücret. Eksik girdi uydurulmaz; kural çalışmazsa teklifteki hesap dökümü nedenini gösterir. | Active rules whose conditions are met are added to quotes as surcharges: a fixed amount, a percentage, a minimum charge or a duration-based charge. Missing input is never invented; if a rule does not run, the calculation breakdown on the quote shows why. | Şərtləri ödəyən aktiv qaydalar təkliflərə əlavə haqq kimi əlavə olunur: sabit məbləğ, faiz, minimum məbləğ və müddətə bağlı haqq. Çatışmayan məlumat uydurulmur; qayda işləməsə, təklifdəki hesablama cədvəli səbəbi göstərir. | |
| `crm.surcharge.formNew` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Yeni ek ücret kuralı | New surcharge rule | Yeni əlavə haqq qaydası | |
| `crm.surcharge.formEdit` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Ek ücret kuralını düzenle | Edit surcharge rule | Əlavə haqq qaydasını redaktə et | |
| `crm.surcharge.formSections` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Ek ücret kuralı bölümleri | Surcharge rule sections | Əlavə haqq qaydasının bölmələri | |
| `crm.surcharge.field.name` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Ad * | Name * | Ad * | |
| `crm.surcharge.field.priority` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Öncelik | Priority | Prioritet | |
| `crm.surcharge.help.priority` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Küçük sayı önce uygulanır. | The smaller number is applied first. | Kiçik rəqəm əvvəl tətbiq olunur. | |
| `crm.surcharge.field.presentation` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Teklifte görünüm * | Appearance on the quote * | Təklifdə görünüş * | |
| `crm.surcharge.help.presentation` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Ayrı satır teklife satır olarak eklenir; grubun içinde tutar grup toplamına karışır; yalnızca dökümde ise müşteriye satır gösterilmez. | A separate line is added to the quote as its own line; within the group the amount is merged into the group total; breakdown only shows no line to the customer. | Ayrıca sətir təklifə sətir kimi əlavə olunur; qrupun daxilində məbləğ qrup cəminə qarışır; yalnız cədvəldə olduqda müştəriyə sətir göstərilmir. | |
| `crm.surcharge.field.active` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Etkin | Active | Aktiv | |
| `crm.surcharge.field.stackable` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Diğer kurallarla birlikte uygulanabilir | Can be applied together with other rules | Digər qaydalarla birlikdə tətbiq oluna bilər | |
| `crm.surcharge.field.description` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Açıklama | Description | Təsvir | |
| `crm.surcharge.field.kind` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Kural türü * | Rule type * | Qayda növü * | |
| `crm.surcharge.field.currency` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Para birimi * | Currency * | Valyuta * | |
| `crm.surcharge.help.currency` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Kural yalnızca bu para birimindeki tekliflere uygulanır. | The rule applies only to quotes in this currency. | Qayda yalnız bu valyutadakı təkliflərə tətbiq olunur. | |
| `crm.surcharge.field.amount` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Tutar | Amount | Məbləğ | |
| `crm.surcharge.field.percent` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Yüzde | Percent | Faiz | |
| `crm.surcharge.help.percent` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Tutar ile yüzdeden yalnızca biri girilir. | Enter either an amount or a percentage, not both. | Məbləğ və faizdən yalnız biri daxil edilir. | |
| `crm.surcharge.field.base` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Yüzde tabanı | Percentage base | Faiz bazası | |
| `crm.surcharge.help.base` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | quote.subtotal, group.<grup> ya da line.<kalem> gibi bir bağlam anahtarı. | A context key such as quote.subtotal, group.<group> or line.<line>. | quote.subtotal, group.<qrup> və ya line.<sətir> kimi kontekst açarı. | |
| `crm.surcharge.field.group` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Grup * | Group * | Qrup * | |
| `crm.surcharge.help.group` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Grup toplamı asgari bedelin altındaysa fark eklenir. | If the group total is below the minimum charge, the difference is added. | Qrup cəmi minimum məbləğdən azdırsa, fərq əlavə olunur. | |
| `crm.surcharge.field.durationKey` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Süre anahtarı * | Duration key * | Müddət açarı * | |
| `crm.surcharge.field.freeUnits` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Ücretsiz birim | Free units | Pulsuz vahid | |
| `crm.surcharge.field.quantityKeys` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Çarpan anahtarları | Multiplier keys | Vuruq açarları | |
| `crm.surcharge.help.quantityKeys` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Virgülle ayırın; tutar bu anahtarların değerleriyle çarpılır. Boşsa tek sefer uygulanır. | Separate with commas; the amount is multiplied by the values of these keys. If empty, it is applied once. | Vergüllə ayırın; məbləğ bu açarların dəyərlərinə vurulur. Boşdursa, bir dəfə tətbiq olunur. | |
| `crm.surcharge.field.taxRate` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | KDV oranı (%) * | VAT rate (%) * | ƏDV dərəcəsi (%) * | |
| `crm.surcharge.help.taxRate` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Ayrı satır olarak üretilen ek ücretin vergi oranı. | The tax rate of the surcharge generated as a separate line. | Ayrıca sətir kimi yaradılan əlavə haqqın vergi dərəcəsi. | |
| `crm.surcharge.conditions.help` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Kural yalnızca aşağıdaki koşulların tümü sağlanınca uygulanır. Koşul yoksa her teklife uygulanır. Anahtar teklif özel alanı ya da bağlam anahtarı olabilir. | The rule applies only when all of the conditions below are met. With no conditions it applies to every quote. The key can be a quote custom field or a context key. | Qayda yalnız aşağıdakı bütün şərtlər ödəndikdə tətbiq olunur. Şərt yoxdursa, hər təklifə tətbiq olunur. Açar təklifin xüsusi sahəsi və ya kontekst açarı ola bilər. | |
| `crm.surcharge.conditions.key` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Anahtar | Key | Açar | |
| `crm.surcharge.conditions.keyLabel` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Koşul anahtarı | Condition key | Şərt açarı | |
| `crm.surcharge.conditions.operator` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Karşılaştırma | Comparison | Müqayisə | |
| `crm.surcharge.conditions.operatorLabel` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Koşul karşılaştırması | Condition comparison | Şərt müqayisəsi | |
| `crm.surcharge.conditions.value` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Değer | Value | Dəyər | |
| `crm.surcharge.conditions.valueLabel` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Koşul değeri | Condition value | Şərt dəyəri | |
| `crm.surcharge.conditions.remove` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Koşulu kaldır | Remove condition | Şərti sil | |
| `crm.surcharge.conditions.add` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Koşul ekle | Add condition | Şərt əlavə et | |
| `crm.surcharge.views` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Ek ücret kuralı görünümleri | Surcharge rule views | Əlavə haqq qaydası görünüşləri | |
| `crm.surcharge.search` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Kural ara | Search rules | Qayda axtar | |
| `crm.surcharge.newButton` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Yeni ek ücret kuralı | New surcharge rule | Yeni əlavə haqq qaydası | |
| `crm.surcharge.empty.title` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Ek ücret kuralı yok. | No surcharge rules. | Əlavə haqq qaydası yoxdur. | |
| `crm.surcharge.empty.text` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Kural eklenene kadar tekliflere otomatik ek ücret eklenmez. | No surcharge is added to quotes automatically until a rule is added. | Qayda əlavə olunana qədər təkliflərə avtomatik əlavə haqq əlavə edilmir. | |
| `crm.surcharge.view.all` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Tüm kurallar | All rules | Bütün qaydalar | |
| `crm.surcharge.view.active` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Etkin | Active | Aktiv | |
| `crm.surcharge.view.passive` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Pasif | Inactive | Passiv | |
| `crm.surcharge.tab.general` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Genel | General | Ümumi | |
| `crm.surcharge.tab.calc` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Hesap | Calculation | Hesablama | |
| `crm.surcharge.tab.conditions` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Koşullar | Conditions | Şərtlər | |
| `crm.surcharge.col.rule` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Kural | Rule | Qayda | |
| `crm.surcharge.col.kind` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Tür | Type | Növ | |
| `crm.surcharge.col.calc` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Hesap | Calculation | Hesablama | |
| `crm.surcharge.col.presentation` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Görünüm | Appearance | Görünüş | |
| `crm.surcharge.col.priority` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Öncelik | Priority | Prioritet | |
| `crm.surcharge.col.status` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Durum | Status | Status | |
| `crm.surcharge.rowActions` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | {0} eylemleri | {0} actions | {0} əməliyyatları | |
| `crm.surcharge.deleteQuestion` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Ek ücret kuralı silinsin mi? Mevcut tekliflerde üretilmiş satırlar kalır, kural yeniden hesaplamada uygulanmaz. | Delete the surcharge rule? Lines already generated on existing quotes remain; the rule is not applied on recalculation. | Əlavə haqq qaydası silinsin? Mövcud təkliflərdə yaradılmış sətirlər qalır, qayda yenidən hesablamada tətbiq olunmur. | |
| `crm.surcharge.saved` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Ek ücret kuralı kaydedildi. | Surcharge rule saved. | Əlavə haqq qaydası yadda saxlanıldı. | |
| `crm.surcharge.deleted` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | Ek ücret kuralı silindi. | Surcharge rule deleted. | Əlavə haqq qaydası silindi. | |
| `crm.surcharge-kind.fixed` | Ek ücret kuralı türü / görünüm / karşılaştırma adı | Sabit tutar | Fixed amount | Sabit məbləğ | |
| `crm.surcharge-kind.percent` | Ek ücret kuralı türü / görünüm / karşılaştırma adı | Yüzde | Percentage | Faiz | |
| `crm.surcharge-kind.minimum` | Ek ücret kuralı türü / görünüm / karşılaştırma adı | Asgari bedel | Minimum charge | Minimum məbləğ | |
| `crm.surcharge-kind.duration` | Ek ücret kuralı türü / görünüm / karşılaştırma adı | Süreye bağlı | Duration-based | Müddətə bağlı | |
| `crm.surcharge-presentation.separateline` | Ek ücret kuralı türü / görünüm / karşılaştırma adı | Ayrı satır | Separate line | Ayrıca sətir | |
| `crm.surcharge-presentation.includedingroup` | Ek ücret kuralı türü / görünüm / karşılaştırma adı | Grubun içinde | Within the group | Qrupun daxilində | |
| `crm.surcharge-presentation.breakdownonly` | Ek ücret kuralı türü / görünüm / karşılaştırma adı | Yalnızca dökümde | Breakdown only | Yalnız cədvəldə | |
| `crm.surcharge-operator.equals` | Ek ücret kuralı türü / görünüm / karşılaştırma adı | eşittir | equals | bərabərdir | |
| `crm.surcharge-operator.notequals` | Ek ücret kuralı türü / görünüm / karşılaştırma adı | eşit değildir | does not equal | bərabər deyil | |
| `crm.surcharge-operator.greaterthan` | Ek ücret kuralı türü / görünüm / karşılaştırma adı | büyüktür | is greater than | böyükdür | |
| `crm.surcharge-operator.greaterorequal` | Ek ücret kuralı türü / görünüm / karşılaştırma adı | büyük veya eşittir | is greater than or equal to | böyükdür və ya bərabərdir | |
| `crm.surcharge-operator.lessthan` | Ek ücret kuralı türü / görünüm / karşılaştırma adı | küçüktür | is less than | kiçikdir | |
| `crm.surcharge-operator.lessorequal` | Ek ücret kuralı türü / görünüm / karşılaştırma adı | küçük veya eşittir | is less than or equal to | kiçikdir və ya bərabərdir | |
| `crm.surcharge.summary.fixed` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | {0} sabit | {0} fixed | {0} sabit | |
| `crm.surcharge.summary.percent` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | %{0} × {1} | {0}% × {1} | %{0} × {1} | |
| `crm.surcharge.summary.minimum` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | {0} grubu en az {1} | Group {0} at least {1} | {0} qrupu ən azı {1} | |
| `crm.surcharge.summary.duration` | Ek ücret kuralları ekranı (CRM › Ürün ve fiyatlandırma) | {0} süresi, ilk {1} birim ücretsiz, sonrası {2} | {0} duration, first {1} units free, then {2} | {0} müddəti, ilk {1} vahid pulsuz, sonrası {2} | |
| `crm.leadScoring.title` | Müşteri adayı puanı ekranı (CRM ayarları) | Müşteri adayı puanı | Lead score | Potensial müştəri balı | |
| `crm.leadScoring.subtitle` | Müşteri adayı puanı ekranı (CRM ayarları) | Koşulu sağlayan her etkin kuralın puanı toplanır; toplam 0 ile 100 arasında tutulur. Puan, müşteri adayı kaydedildiğinde ve adaya bağlı aktivite değiştiğinde hesaplanır; hareketsizlik puanı her gün kendiliğinden güncellenir. | The points of every active rule whose condition is met are added up; the total is kept between 0 and 100. The score is calculated when the lead is saved and when an activity linked to the lead changes; the inactivity score updates by itself every day. | Şərti ödəyən hər aktiv qaydanın balı toplanır; cəm 0 ilə 100 arasında saxlanılır. Bal potensial müştəri yadda saxlanılanda və ona bağlı fəaliyyət dəyişəndə hesablanır; hərəkətsizlik balı hər gün avtomatik yenilənir. | |
| `crm.leadScoring.note` | Müşteri adayı puanı ekranı (CRM ayarları) | Kural değişikliği açık müşteri adaylarına birkaç dakika içinde arka planda yansır; elenmiş ve dönüştürülmüş adayların puanı değişmez. Tahmini bütçe gizli alan olduğu için puanlanamaz. | A rule change reaches open leads in the background within a few minutes; the score of disqualified and converted leads does not change. The estimated budget is a hidden field and cannot be scored. | Qayda dəyişikliyi açıq potensial müştərilərə bir neçə dəqiqə ərzində arxa planda tətbiq olunur; ələnmiş və çevrilmiş namizədlərin balı dəyişmir. Təxmini büdcə gizli sahə olduğu üçün ballandırıla bilməz. | |
| `crm.leadScoring.formNew` | Müşteri adayı puanı ekranı (CRM ayarları) | Yeni puan kuralı | New score rule | Yeni bal qaydası | |
| `crm.leadScoring.formEdit` | Müşteri adayı puanı ekranı (CRM ayarları) | Puan kuralını düzenle | Edit score rule | Bal qaydasını redaktə et | |
| `crm.leadScoring.formTitle` | Müşteri adayı puanı ekranı (CRM ayarları) | Kural | Rule | Qayda | |
| `crm.leadScoring.formSections` | Müşteri adayı puanı ekranı (CRM ayarları) | Puan kuralı bölümleri | Score rule sections | Bal qaydasının bölmələri | |
| `crm.leadScoring.field.name` | Müşteri adayı puanı ekranı (CRM ayarları) | Ad * | Name * | Ad * | |
| `crm.leadScoring.field.field` | Müşteri adayı puanı ekranı (CRM ayarları) | Alan * | Field * | Sahə * | |
| `crm.leadScoring.choose` | Müşteri adayı puanı ekranı (CRM ayarları) | Seçin | Select | Seçin | |
| `crm.leadScoring.field.operator` | Müşteri adayı puanı ekranı (CRM ayarları) | Karşılaştırma * | Comparison * | Müqayisə * | |
| `crm.leadScoring.field.value` | Müşteri adayı puanı ekranı (CRM ayarları) | Değer * | Value * | Dəyər * | |
| `crm.leadScoring.help.count` | Müşteri adayı puanı ekranı (CRM ayarları) | Sayı bu değere ulaşınca ya da geçince puan verilir. Temas ve toplantı yalnızca adaya bağlı, tamamlanmış ve gizli olmayan aktivitelerden sayılır; tekrar başvuru aynı e-posta ya da telefonla gelen diğer müşteri adaylarıdır. Hareketsiz gün sayısı son gerçekleşen temastan (yoksa adayın oluşturulmasından) bu yana geçen gündür; zamanla azalma için bu alana eksi puan verin. | Points are given when the count reaches or exceeds this value. Contacts and meetings are counted only from completed, non-private activities linked to the lead; repeat inquiries are other leads that came in with the same email or phone. Inactive days is the number of days since the last completed contact (or since the lead was created if there is none); to decay over time, give negative points to this field. | Say bu dəyərə çatdıqda və ya keçdikdə bal verilir. Əlaqə və görüş yalnız namizədə bağlı, tamamlanmış və gizli olmayan fəaliyyətlərdən sayılır; təkrar müraciət eyni e-poçt və ya telefonla gələn digər potensial müştərilərdir. Hərəkətsiz gün sayı son baş tutmuş əlaqədən (yoxdursa, namizədin yaradılmasından) keçən gündür; zamanla azalma üçün bu sahəyə mənfi bal verin. | |
| `crm.leadScoring.help.code` | Müşteri adayı puanı ekranı (CRM ayarları) | Kaynak, sektör, ülke ve öncelikte kayıttaki kodu yazın (ör. ülke için TR). Karşılaştırma büyük/küçük harfe duyarlı değildir. | For source, industry, country and priority, enter the code stored on the record (e.g. TR for country). The comparison is not case-sensitive. | Mənbə, sektor, ölkə və prioritetdə qeydə alınmış kodu yazın (məs., ölkə üçün TR). Müqayisə böyük/kiçik hərfə həssas deyil. | |
| `crm.leadScoring.field.points` | Müşteri adayı puanı ekranı (CRM ayarları) | Puan * | Points * | Bal * | |
| `crm.leadScoring.help.points` | Müşteri adayı puanı ekranı (CRM ayarları) | -100 ile 100 arası; eksi puan uygun olmayan adayı geriye iter. | Between -100 and 100; negative points push an unsuitable lead down. | -100 ilə 100 arası; mənfi bal uyğun olmayan namizədi geri itələyir. | |
| `crm.leadScoring.field.active` | Müşteri adayı puanı ekranı (CRM ayarları) | Etkin | Active | Aktiv | |
| `crm.leadScoring.field.description` | Müşteri adayı puanı ekranı (CRM ayarları) | Açıklama | Description | Təsvir | |
| `crm.leadScoring.newButton` | Müşteri adayı puanı ekranı (CRM ayarları) | Yeni puan kuralı | New score rule | Yeni bal qaydası | |
| `crm.leadScoring.empty.title` | Müşteri adayı puanı ekranı (CRM ayarları) | Henüz puan kuralı yok. | No score rules yet. | Hələ bal qaydası yoxdur. | |
| `crm.leadScoring.empty.text` | Müşteri adayı puanı ekranı (CRM ayarları) | Kural eklenene kadar bütün müşteri adaylarının puanı 0'dır. | Until a rule is added, the score of every lead is 0. | Qayda əlavə olunana qədər bütün potensial müştərilərin balı 0-dır. | |
| `crm.leadScoring.caption` | Müşteri adayı puanı ekranı (CRM ayarları) | Müşteri adayı puan kuralları | Lead score rules | Potensial müştəri bal qaydaları | |
| `crm.leadScoring.col.rule` | Müşteri adayı puanı ekranı (CRM ayarları) | Kural | Rule | Qayda | |
| `crm.leadScoring.col.condition` | Müşteri adayı puanı ekranı (CRM ayarları) | Koşul | Condition | Şərt | |
| `crm.leadScoring.col.points` | Müşteri adayı puanı ekranı (CRM ayarları) | Puan | Points | Bal | |
| `crm.leadScoring.col.status` | Müşteri adayı puanı ekranı (CRM ayarları) | Durum | Status | Status | |
| `crm.leadScoring.status.active` | Müşteri adayı puanı ekranı (CRM ayarları) | Etkin | Active | Aktiv | |
| `crm.leadScoring.status.passive` | Müşteri adayı puanı ekranı (CRM ayarları) | Pasif | Inactive | Passiv | |
| `crm.leadScoring.rowActions` | Müşteri adayı puanı ekranı (CRM ayarları) | {0} eylemleri | {0} actions | {0} əməliyyatları | |
| `crm.leadScoring.deleteQuestion` | Müşteri adayı puanı ekranı (CRM ayarları) | Puan kuralı silinsin mi? Açık adayların puanı birkaç dakika içinde güncellenir. | Delete the score rule? The score of open leads is updated within a few minutes. | Bal qaydası silinsin? Açıq namizədlərin balı bir neçə dəqiqə ərzində yenilənir. | |
| `crm.leadScoring.saved` | Müşteri adayı puanı ekranı (CRM ayarları) | Puan kuralı kaydedildi. | Score rule saved. | Bal qaydası yadda saxlanıldı. | |
| `crm.leadScoring.deleted` | Müşteri adayı puanı ekranı (CRM ayarları) | Puan kuralı silindi. | Score rule deleted. | Bal qaydası silindi. | |
| `crm.lead-score-field.source` | Puan kuralı alan ve karşılaştırma adları | Kaynak | Source | Mənbə | |
| `crm.lead-score-field.industry` | Puan kuralı alan ve karşılaştırma adları | Sektör | Industry | Sektor | |
| `crm.lead-score-field.country` | Puan kuralı alan ve karşılaştırma adları | Ülke | Country | Ölkə | |
| `crm.lead-score-field.city` | Puan kuralı alan ve karşılaştırma adları | Şehir | City | Şəhər | |
| `crm.lead-score-field.priority` | Puan kuralı alan ve karşılaştırma adları | Öncelik | Priority | Prioritet | |
| `crm.lead-score-field.jobtitle` | Puan kuralı alan ve karşılaştırma adları | Unvan | Job title | Vəzifə | |
| `crm.lead-score-field.companyname` | Puan kuralı alan ve karşılaştırma adları | Firma adı | Company name | Şirkət adı | |
| `crm.lead-score-field.productinterest` | Puan kuralı alan ve karşılaştırma adları | İlgilenilen ürün/hizmet | Product/service of interest | Maraqlandığı məhsul/xidmət | |
| `crm.lead-score-field.servicescope` | Puan kuralı alan ve karşılaştırma adları | Hizmet kapsamı | Service scope | Xidmət əhatəsi | |
| `crm.lead-score-field.utmsource` | Puan kuralı alan ve karşılaştırma adları | UTM kaynak | UTM source | UTM mənbə | |
| `crm.lead-score-field.utmmedium` | Puan kuralı alan ve karşılaştırma adları | UTM ortam | UTM medium | UTM mühit | |
| `crm.lead-score-field.utmcampaign` | Puan kuralı alan ve karşılaştırma adları | UTM kampanya | UTM campaign | UTM kampaniya | |
| `crm.lead-score-field.email` | Puan kuralı alan ve karşılaştırma adları | E-posta | Email | E-poçt | |
| `crm.lead-score-field.phone` | Puan kuralı alan ve karşılaştırma adları | Telefon | Phone | Telefon | |
| `crm.lead-score-field.website` | Puan kuralı alan ve karşılaştırma adları | Web sitesi | Website | Veb sayt | |
| `crm.lead-score-field.companyid` | Puan kuralı alan ve karşılaştırma adları | Mevcut firma | Existing company | Mövcud şirkət | |
| `crm.lead-score-field.campaignid` | Puan kuralı alan ve karşılaştırma adları | Kampanya | Campaign | Kampaniya | |
| `crm.lead-score-field.contacts` | Puan kuralı alan ve karşılaştırma adları | Gerçekleşen temas sayısı | Number of completed contacts | Baş tutmuş əlaqə sayı | |
| `crm.lead-score-field.meetings` | Puan kuralı alan ve karşılaştırma adları | Yapılan toplantı sayısı | Number of meetings held | Keçirilmiş görüş sayı | |
| `crm.lead-score-field.repeatinquiries` | Puan kuralı alan ve karşılaştırma adları | Tekrar başvuru sayısı | Number of repeat inquiries | Təkrar müraciət sayı | |
| `crm.lead-score-field.inactivedays` | Puan kuralı alan ve karşılaştırma adları | Hareketsiz gün sayısı | Number of inactive days | Hərəkətsiz gün sayı | |
| `crm.lead-score-operator.equals` | Puan kuralı alan ve karşılaştırma adları | eşittir | equals | bərabərdir | |
| `crm.lead-score-operator.notequals` | Puan kuralı alan ve karşılaştırma adları | eşit değildir | does not equal | bərabər deyil | |
| `crm.lead-score-operator.contains` | Puan kuralı alan ve karşılaştırma adları | içerir | contains | ehtiva edir | |
| `crm.lead-score-operator.isset` | Puan kuralı alan ve karşılaştırma adları | dolu | is filled | doludur | |
| `crm.lead-score-operator.isempty` | Puan kuralı alan ve karşılaştırma adları | boş | is empty | boşdur | |
| `crm.lead-score-operator.atleast` | Puan kuralı alan ve karşılaştırma adları | en az | at least | ən azı | |
