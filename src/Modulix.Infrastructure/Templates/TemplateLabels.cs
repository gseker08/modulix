using Modulix.Core.Contracts.Localization;
using Modulix.Core.Settings;

namespace Modulix.Infrastructure.Templates;

/// <summary>Şablon kataloğu ve örnek belge için kayıt türü ve alan adları (ADR-0066).</summary>
internal static class TemplateLabels
{
    /// <summary>
    /// Kaynak dilde koddaki metin aynen kalır (sözlükteki denetim kaydı adı farklı olabilir); diğer dillerde sözlükteki karşılık, yoksa kaynak metin.
    /// </summary>
    public static Func<string, string, string> For(ITextCatalog catalog, string language)
    {
        if (language == LanguageOptions.Default)
        {
            return (_, source) => source;
        }

        IReadOnlyDictionary<string, string> bundle = catalog.Bundle(language);
        return (key, source) => MetadataTexts.Text(bundle, key, source);
    }
}
