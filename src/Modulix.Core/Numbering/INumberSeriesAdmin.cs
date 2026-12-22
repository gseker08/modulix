using Modulix.Core.Contracts.Numbering;

namespace Modulix.Core.Numbering;

/// <summary>Seri kuralı ihlalinin türü: uç nokta iletiyi bu koda göre isteğin diline çevirir (ADR-0034 dilim 29).</summary>
public enum NumberSeriesError
{
    InvalidConfiguration,
    CompanyRequired,
    NoNumberYet,
    OnlyForward,
    CompanyNotFound,
    CompanyNotAllowed,
}

/// <summary>İş kuralı ihlali (422). <see cref="Exception.Message"/> Türkçe kaynak metindir; <see cref="Args"/> iletinin yer tutucu değerleridir.</summary>
public sealed class NumberSeriesException(NumberSeriesError error, string message, params object?[] args) : Exception(message)
{
    public NumberSeriesError Error { get; } = error;

    public IReadOnlyList<object?> Args { get; } = args;
}

/// <summary>Eşzamanlı değişiklik (409).</summary>
public sealed class NumberSeriesConflictException(string message) : Exception(message);

/// <summary>
/// Firmanın gördüğü haliyle bir seri: beyan edilen varsayılan, uygulanan yapılandırma, içinde bulunulan dönemin son sırası ve sıradaki numara.
/// <see cref="Version"/> 0 ise firma seriye henüz dokunmamıştır. <see cref="Companies"/> yalnızca şirket başına seride doludur.
/// </summary>
public sealed record NumberSeriesView(
    string ModuleKey, NumberSeriesDefinition Declared, NumberSeriesDefinition Effective, bool IsCustomized, int Year, long LastValue, string NextNumber, long Version,
    IReadOnlyList<NumberSeriesCompanyView>? Companies = null);

/// <summary>Şirket başına seride bir şirketin bu dönemdeki sayacı (numara verilmediyse <see cref="LastValue"/> 0).</summary>
public sealed record NumberSeriesCompanyView(Guid CompanyId, string CompanyName, long LastValue, string NextNumber);

/// <summary>
/// Belge serilerinin firma yönetimi (ADR-0049 dilim 2a): listeleme, önek/basamak/sıfırlama yapılandırması ve sayacı ileri alma. Yetki uç noktadadır
/// (<c>core.numbering.manage</c>); her değişiklik denetim kaydına yazılır.
/// </summary>
public interface INumberSeriesAdmin
{
    Task<IReadOnlyList<NumberSeriesView>> ListAsync(CancellationToken cancellationToken);

    /// <returns>Seri beyan edilmemişse null.</returns>
    Task<NumberSeriesView?> ConfigureAsync(
        string seriesKey, string? prefix, int digits, NumberSeriesReset reset, long expectedVersion, CancellationToken cancellationToken);

    /// <summary>
    /// Bu dönemde verilecek sıradaki sıra numarasını ileri alır (yalnızca ileri; geri almak verilmiş numarayı yineler). Sayaç bu dönemde henüz
    /// açılmamışsa reddedilir: modülün eski numaralarından devam eden tohum ilk numarada sorulur, ondan önce ileri almak çakışma doğurabilir.
    /// </summary>
    /// <param name="companyId">Şirket başına seride zorunlu (tenant'ın şirketi), ortak seride boş olmalıdır.</param>
    /// <returns>Seri beyan edilmemişse null.</returns>
    Task<NumberSeriesView?> AdvanceAsync(string seriesKey, long nextValue, long expectedVersion, Guid? companyId, CancellationToken cancellationToken);
}
