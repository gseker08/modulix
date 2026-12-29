namespace Modulix.Modules.Marketing.Contracts;

// Kampanya yanıtında yanıt veren firma/kişi (ADR-0025). Ortak (core) kayıt herkese aynıdır; firma ve kişiyi sahiplik kapsamıyla daraltan modül (CRM)
// çağıranın göremediklerini bu sözleşmeyle bildirir.

/// <summary>
/// Verilen ortak kayıt kimliklerinden, sağlayan modülde karşılığı olup çağıranın göremedikleri. Modülde karşılığı olmayan kimlik ve modülü (kapalı ya da
/// okuma izni yok) okuyamayan çağıran için sonuç boştur: görünürlüğü yalnızca ortak kayıt denetimi belirler. Toplu çağrılır (kimlik başına sorgu yok).
/// </summary>
public interface ICampaignResponderVisibility
{
    Task<IReadOnlySet<Guid>> HiddenCompaniesAsync(IReadOnlyCollection<Guid> partyIds, CancellationToken cancellationToken);

    Task<IReadOnlySet<Guid>> HiddenPeopleAsync(IReadOnlyCollection<Guid> personIds, CancellationToken cancellationToken);
}
