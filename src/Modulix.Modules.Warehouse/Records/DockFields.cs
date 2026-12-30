using System.Globalization;
using System.Text.Json;
using Modulix.Core.Contracts.Localization;

namespace Modulix.Modules.Warehouse.Records;

/// <summary>Rampa randevusuna özgü alan türleri.</summary>
internal static class DockFields
{
    /// <summary>An (ISO 8601; saat dilimi verilmemişse UTC sayılır), UTC olarak saklanır. Sözleşme modülündeki <c>Time</c> alanının kopyası.</summary>
    public static RecordField<T> Moment<T>(string name, Func<T, DateTimeOffset?> get, Action<T, DateTimeOffset?> set, bool required = false) =>
        new(name, required, nullable: !required, node =>
                node.GetValueKind() == JsonValueKind.String
                && DateTimeOffset.TryParse(node.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset time)
                    ? ParsedValue.Of(time.ToUniversalTime())
                    : ParsedValue.Fail(ServerMessages.Validation.Time),
            e => Format(get(e)),
            (e, v) => set(e, (DateTimeOffset?)v));

    /// <summary>Anın kayıt yanıtındaki biçimi.</summary>
    public static string? Format(DateTimeOffset? value) => value?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
}
