using Modulix.Core.Contracts.Records;

namespace Modulix.Core.Contracts.Localization;

/// <summary>Kayıttaki muhatap: yetkili kişi ve firması (ortak ana veri kimlikleri).</summary>
public sealed record RecordCorrespondent(Guid? PersonId, Guid? PartyId);

/// <summary>
/// Kaydın muhatabını bildirir (ADR-0066 dilim d4): belge, dil seçilmemişse muhatabın yazışma dilinde üretilir
/// (<see cref="IRecipientLanguage.ForContactAsync"/>). Kayıt türünün sahibi olan modül uygular. Yetki denetlemez: çağıran kaydı önce kullanıcının
/// yetkisiyle okumuş olmalıdır. Kayıt aktif tenant'ta aranır.
/// </summary>
public interface IRecordCorrespondent
{
    IReadOnlyCollection<string> EntityKeys { get; }

    Task<RecordCorrespondent?> FindAsync(RecordRef record, CancellationToken cancellationToken);
}
