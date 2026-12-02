using System.Globalization;

namespace Modulix.Core.Contracts.Localization;

/// <summary>
/// Sözlük metinlerinde çoğul biçimi (ADR-0034, çoğul altyapısı). Yer tutucu <c>{0:plural:tekil|çoğul}</c> yazılır; sayı 1 ise
/// tekil, değilse çoğul sözcük çıkar ("{0} {0:plural:record|records}" → "1 record", "5 records"). Sayıyı yazan yer tutucu
/// (<c>{0}</c>) ayrıdır ve değişmez; Türkçe ve Azerice metin çoğul eki almadığı için düz <c>{0} kayıt</c> kalır. Biçim
/// <see cref="string.Format(IFormatProvider, string, object[])"/> ile çalışır, başka biçim belirtimleri (<c>{0:N0}</c> gibi)
/// değişmez kültürle işlenir. Aynı kuralın istemci karşılığı <c>Modulix.Shared.Localization.PluralFormat</c>'tır
/// (proje bağımlılık kuralları ortak bir yer bırakmaz; ikisi birim testle birlikte denetlenir).
/// </summary>
public sealed class PluralFormat : IFormatProvider, ICustomFormatter
{
    private const string Prefix = "plural:";

    public static PluralFormat Instance { get; } = new();

    /// <summary><paramref name="text"/> metnini değişmez kültürle ve çoğul biçimiyle <paramref name="args"/> değerleriyle doldurur.</summary>
    public static string Format(string text, params object?[] args) => string.Format(Instance, text, args);

    public object? GetFormat(Type? formatType) => formatType == typeof(ICustomFormatter) ? this : CultureInfo.InvariantCulture.GetFormat(formatType);

    public string Format(string? format, object? arg, IFormatProvider? formatProvider)
    {
        if (format is not null && format.StartsWith(Prefix, StringComparison.Ordinal))
        {
            var forms = format[Prefix.Length..].Split('|');
            if (forms.Length != 2)
            {
                throw new FormatException($"Çoğul biçimi 'tekil|çoğul' olmalıdır: {format}");
            }

            return IsOne(arg) ? forms[0] : forms[1];
        }

        return arg switch
        {
            IFormattable formattable => formattable.ToString(format, CultureInfo.InvariantCulture),
            null => string.Empty,
            _ => arg.ToString() ?? string.Empty,
        };
    }

    private static bool IsOne(object? value) => value switch
    {
        int i => i == 1,
        long l => l == 1,
        short s => s == 1,
        byte b => b == 1,
        decimal d => d == 1m,
        double d => d == 1d,
        float f => f == 1f,
        string text => long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n == 1,
        _ => false,
    };
}
