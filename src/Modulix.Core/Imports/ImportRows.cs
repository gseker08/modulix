using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Localization;
using Modulix.Core.Settings;

namespace Modulix.Core.Imports;

/// <summary>Satır sorunu. İleti hücre değerini içermez (ADR-0033): günlükte kişisel veri tutulmaz.</summary>
public sealed record ImportRowProblem(string? ColumnKey, string Code, ImportIssueSeverity Severity, string Message)
{
    /// <summary>Çevrilebilir iletiyle sorun; <see cref="Message"/> Türkçe kaynak metindir, yazan taraf <see cref="Source"/> ile çevirir.</summary>
    public ImportRowProblem(string? columnKey, string code, ImportIssueSeverity severity, ServerMessage message)
        : this(columnKey, code, severity, message.Text)
    {
        Source = message;
    }

    public ServerMessage? Source { get; init; }
}

/// <summary>Dosya satırını kayıt değerlerine çevirir; hücre yorumu burada, iş kuralları kayıt boru hattındadır.</summary>
public static partial class ImportRows
{
    private static readonly string[] DateFormats = ["dd.MM.yyyy", "d.M.yyyy", "yyyy-MM-dd"];

    // Evet/hayır hücresi desteklenen her dilde yazılabilir: sözcükler sözlüklerden gelir (sütun başlıkları gibi, dosyayı hazırlayanın dili
    // koşuyu başlatanınkinden farklı olabilir). Kısaltmalar ve true/false, 1/0 dilden bağımsızdır.
    private static readonly Lazy<HashSet<string>> YesWords = new(() => Answers("common.yes", "e", "y", "true", "1"));
    private static readonly Lazy<HashSet<string>> NoWords = new(() => Answers("common.no", "h", "n", "false", "0"));

    private static HashSet<string> Answers(string key, params string[] neutral)
    {
        HashSet<string> words = new(neutral, StringComparer.Ordinal);
        foreach (string language in LanguageOptions.Languages.Select(l => l.Value))
        {
            if (TextCatalog.Load(language).TryGetValue(key, out string? word))
            {
                words.Add(ImportColumns.Name(word));
            }
        }

        return words;
    }

    public static (JsonObject Values, IReadOnlyList<ImportRowProblem> Problems) Build(IReadOnlyList<ImportColumn> columns, ImportFileRow row)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(row);
        var values = new JsonObject();
        var problems = new List<ImportRowProblem>();
        foreach (var column in columns)
        {
            var field = column.Field;
            var text = column.Index < row.Cells.Count ? row.Cells[column.Index] : null;
            if (text is null)
            {
                if (field.Required)
                {
                    problems.Add(new ImportRowProblem(field.Key, ImportIssueCodes.RequiredMissing, ImportIssueSeverity.Error, ServerMessages.Import.RequiredValue(field.Label)));
                }

                continue;
            }

            var (value, code, message) = Parse(field, text);
            if (code is not null)
            {
                problems.Add(new ImportRowProblem(
                    field.Key, IsCustom(field.Key) && code == ImportIssueCodes.FormatInvalid ? ImportIssueCodes.CustomFieldInvalid : code,
                    ImportIssueSeverity.Error, message!));
            }
            else
            {
                Assign(values, field.Key, value);
            }
        }

        return (values, problems);
    }

    /// <summary>Boru hattının reddini günlük sorunlarına çevirir; yazılmaya çalışılan değerlere bakarak boş alanı biçim hatasından ayırır.</summary>
    public static IReadOnlyList<ImportRowProblem> FromRecordError(RecordError error, JsonObject values)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(values);
        return error.Code switch
        {
            RecordErrorCode.ValidationFailed when error.FieldErrors is { Count: > 0 } fields => [.. fields.Select(f => FromField(f, values))],
            RecordErrorCode.PermissionDenied or RecordErrorCode.FeatureNotLicensed => [Error(null, ImportIssueCodes.PermissionDenied, error.Message)],
            RecordErrorCode.Conflict => [Error(null, ImportIssueCodes.DuplicateExact, error.Message)],
            _ => [Error(null, ImportIssueCodes.BusinessRule, error.Message)],
        };
    }

    private static ImportRowProblem FromField(RecordFieldError error, JsonObject values)
    {
        if (error.Code == RecordFieldErrorCodes.Duplicate)
        {
            return Error(error.Field, ImportIssueCodes.DuplicateExact, error.Message);
        }

        if (IsCustom(error.Field))
        {
            var key = error.Field[RecordFields.CustomPrefix.Length..];
            var empty = values[RecordFields.Custom] is not JsonObject custom || custom[key] is null;
            return Error(error.Field, empty ? ImportIssueCodes.RequiredMissing : ImportIssueCodes.CustomFieldInvalid, error.Message);
        }

        return Error(error.Field, values[error.Field] is null ? ImportIssueCodes.RequiredMissing : ImportIssueCodes.FormatInvalid, error.Message);
    }

    private static (JsonNode? Value, string? Code, ServerMessage? Message) Parse(ImportField field, string text)
    {
        switch (field.Type)
        {
            case ImportFieldType.Decimal:
                return TryDecimal(text, out var number)
                    ? (JsonValue.Create(number), null, null)
                    : (null, ImportIssueCodes.FormatInvalid, ServerMessages.Import.NumberExpected(field.Label));
            case ImportFieldType.Date:
                return DateOnly.TryParseExact(text, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                    ? (JsonValue.Create(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), null, null)
                    : (null, ImportIssueCodes.FormatInvalid, ServerMessages.Import.DateExpected(field.Label));
            case ImportFieldType.YesNo:
                string answer = ImportColumns.Name(text);
                return YesWords.Value.Contains(answer) ? (JsonValue.Create(true), null, null)
                    : NoWords.Value.Contains(answer) ? (JsonValue.Create(false), null, null)
                    : (null, ImportIssueCodes.FormatInvalid, ServerMessages.Import.YesNoExpected(field.Label));
            case ImportFieldType.Choice:
                return Option(field, text) is { } key
                    ? (JsonValue.Create(key), null, null)
                    : (null, ImportIssueCodes.LookupUnresolved, ServerMessages.Import.ChoiceUnknown(field.Label));
            case ImportFieldType.MultiChoice:
                var keys = text.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(t => Option(field, t)).ToList();
                return keys.Any(k => k is null)
                    ? (null, ImportIssueCodes.LookupUnresolved, ServerMessages.Import.ChoicesUnknown(field.Label))
                    : (new JsonArray([.. keys.Select(k => (JsonNode?)JsonValue.Create(k))]), null, null);
            default:
                return (JsonValue.Create(text), null, null);
        }
    }

    // Seçenek anahtarıyla ya da görünen adıyla yazılabilir; görünen ad öteki dillerdeki adı da olabilir (ADR-0034 dilim 18c-5).
    private static string? Option(ImportField field, string text)
    {
        var name = ImportColumns.Name(text);
        return field.Options.FirstOrDefault(o => ImportColumns.Name(o.Value) == name || ImportColumns.Name(o.Label) == name)?.Value
            ?? field.OptionVariants.FirstOrDefault(o => ImportColumns.Name(o.Label) == name)?.Value;
    }

    /// <summary>Türkçe biçim: nokta binlik, virgül ondalıktır. "12.5" gibi yanlış yorumlanabilecek yazım reddedilir (Ç7.1).</summary>
    private static bool TryDecimal(string text, out decimal value)
    {
        value = 0;
        return TurkishNumber().IsMatch(text)
            && decimal.TryParse(text.Replace(".", string.Empty, StringComparison.Ordinal).Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out value);
    }

    private static void Assign(JsonObject values, string key, JsonNode? value)
    {
        if (!IsCustom(key))
        {
            values[key] = value;
            return;
        }

        if (values[RecordFields.Custom] is not JsonObject custom)
        {
            values[RecordFields.Custom] = custom = [];
        }

        custom[key[RecordFields.CustomPrefix.Length..]] = value;
    }

    private static bool IsCustom(string key) => key.StartsWith(RecordFields.CustomPrefix, StringComparison.Ordinal);

    private static ImportRowProblem Error(string? column, string code, string message) => new(column, code, ImportIssueSeverity.Error, message);

    [GeneratedRegex(@"^-?(\d{1,3}(\.\d{3})+|\d+)(,\d+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex TurkishNumber();
}
