namespace Modulix.Web.Services;

/// <summary>
/// Uzun listenin bir bölümü (ör. modül): <see cref="Count"/> seçili/ayarlanmış, <see cref="Total"/> toplam satır; <see cref="Warning"/>
/// doluysa bölümde ilgilenilmesi gereken satır vardır. <c>ModuleCards</c> ve <c>ModalSections</c> bununla çizilir.
/// </summary>
public sealed record SectionSummary(string Key, string Name, int Count, int Total, string? Warning = null)
{
    /// <summary>Etkin bölüm: istenen bölüm listedeyse o, değilse (arama ya da süzgeç onu düşürdüyse) ilk bölüm.</summary>
    public static string? ActiveKey(IReadOnlyList<SectionSummary> sections, string? wanted) =>
        sections.FirstOrDefault(s => s.Key == wanted)?.Key ?? sections.FirstOrDefault()?.Key;
}
