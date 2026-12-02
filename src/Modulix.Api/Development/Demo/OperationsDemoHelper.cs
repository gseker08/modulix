using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace Modulix.Api.Development.Demo;

/// <summary>
/// Depo, Filo ve Lojistik bölümlerinin ortak yardımcıları: firma ilişki rolü, seçim listesi değeri, süreli belge ve belge dosyası.
/// Hepsi gerçek API uçlarını kullanır.
/// </summary>
internal static class OperationsDemoHelper
{
    public const string PartyKey = "core.party";
    public const string CredentialKey = "core.credential";

    /// <summary>Tarih alanlarının API biçimi (yyyy-AA-gg).</summary>
    public static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>An alanlarının API biçimi (ISO 8601, UTC).</summary>
    public static string Iso(DateTimeOffset moment) => moment.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    /// <summary>Değeri null olan alanları çıkarır (isteğe bağlı alan gönderilmemiş sayılır).</summary>
    public static JsonObject WithoutNulls(JsonObject values)
    {
        foreach (string name in values.Where(v => v.Value is null).Select(v => v.Key).ToList())
        {
            values.Remove(name);
        }

        return values;
    }

    /// <summary>Kaydı okur; yanıt <c>id</c>, <c>version</c> ve <c>values</c> taşır.</summary>
    public static async Task<JsonNode> ReadAsync(DemoApi api, string entityKey, Guid id, CancellationToken ct) =>
        await api.GetAsync($"/api/records/{entityKey}/{id}", ct) ?? throw new DemoSeedException($"Örnek veri: {entityKey}/{id} okunamadı.");

    public static async Task<long> VersionAsync(DemoApi api, string entityKey, Guid id, CancellationToken ct) =>
        (await ReadAsync(api, entityKey, id, ct))["version"]!.GetValue<long>();

    /// <summary>
    /// Firmaya ilişki rolünü (taşıyıcı, ithalatçı, gümrük müşaviri …) ekler; var olan rolleri korur. Firma kaydını yazma izni yoksa
    /// (ör. yalnızca Lojistik açık firmada) false döner ve çağıran role bağlı kayıtları atlar.
    /// </summary>
    public static async Task<bool> EnsureRoleAsync(DemoApi api, Guid partyId, string role, CancellationToken ct)
    {
        JsonNode party = await ReadAsync(api, PartyKey, partyId, ct);
        List<string> roles = party["values"]?["relationshipRoles"] switch
        {
            JsonArray array => [.. array.Select(n => n!.GetValue<string>())],
            JsonValue value when value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) =>
                [.. text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)],
            _ => [],
        };
        if (roles.Contains(role))
        {
            return true;
        }

        roles.Add(role);
        try
        {
            await api.UpdateRecordAsync(PartyKey, partyId, new JsonObject
            {
                ["relationshipRoles"] = new JsonArray([.. roles.Select(r => (JsonNode?)JsonValue.Create(r))]),
            }, ct);
            return true;
        }
        catch (DemoSeedException)
        {
            return false;
        }
    }

    /// <summary>Firmanın seçim listesine değer ekler (aynı adlı değer varsa onu kullanır); değerin anahtarını döner.</summary>
    public static async Task<string> EnsureChoiceAsync(DemoApi api, string listKey, string label, string? category, CancellationToken ct)
    {
        JsonObject list = await ListAsync(api, listKey, ct);
        JsonArray values = list["values"]!.AsArray();
        if (KeyOf(values, label) is { } existing)
        {
            return existing;
        }

        JsonArray wanted = [];
        foreach (JsonNode? value in values)
        {
            wanted.Add(new JsonObject
            {
                ["key"] = value!["key"]!.GetValue<string>(),
                ["label"] = value["label"]!.GetValue<string>(),
                ["category"] = value["category"]?.GetValue<string>(),
                ["active"] = value["active"]!.GetValue<bool>(),
            });
        }

        wanted.Add(new JsonObject { ["key"] = null, ["label"] = label, ["category"] = category, ["active"] = true });
        JsonNode? saved = await api.PutAsync($"/api/customization/lists/{listKey}", new JsonObject { ["values"] = wanted }, ct);
        return KeyOf(saved!["values"]!.AsArray(), label)
            ?? throw new DemoSeedException($"Örnek veri: '{label}' değeri {listKey} listesine eklenemedi.");
    }

    /// <summary>Süreli belge (muayene, sigorta, ehliyet, SRC …) oluşturur; kimliğini döner.</summary>
    public static Task<Guid> CredentialAsync(
        DemoApi api, string ownerEntityKey, Guid ownerId, string typeKey, string documentNo, string issuedBy, DateOnly validFrom, DateOnly? validTo,
        string? notes, CancellationToken ct, bool revoked = false)
    {
        JsonObject values = new()
        {
            ["ownerEntityKey"] = ownerEntityKey,
            ["ownerId"] = ownerId.ToString(),
            ["typeKey"] = typeKey,
            ["documentNo"] = documentNo,
            ["issuedBy"] = issuedBy,
            ["validFrom"] = Iso(validFrom),
        };
        if (validTo is { } to)
        {
            values["validTo"] = Iso(to);
        }

        if (notes is not null)
        {
            values["notes"] = notes;
        }

        if (revoked)
        {
            values["status"] = "revoked";
        }

        return api.CreateRecordAsync(CredentialKey, values, ct);
    }

    /// <summary>Kayda küçük bir PDF ekler (belgenin taranmış kopyası yerine geçen örnek dosya).</summary>
    public static Task AttachPdfAsync(DemoApi api, string entityKey, Guid recordId, string fileName, string title, CancellationToken ct) =>
        api.UploadAsync("/api/files", fileName, "application/pdf", Pdf(title), new Dictionary<string, string>
        {
            ["entityKey"] = entityKey,
            ["recordId"] = recordId.ToString(),
        }, ct: ct);

    private static async Task<JsonObject> ListAsync(DemoApi api, string listKey, CancellationToken ct)
    {
        JsonNode? lists = await api.GetAsync("/api/choice-lists", ct);
        return lists!.AsArray().Select(l => l!.AsObject()).FirstOrDefault(l => l["key"]!.GetValue<string>() == listKey)
            ?? throw new DemoSeedException($"Örnek veri: {listKey} seçim listesi bulunamadı.");
    }

    private static string? KeyOf(JsonArray values, string label) =>
        values.FirstOrDefault(v => v!["label"]!.GetValue<string>() == label)?["key"]!.GetValue<string>();

    /// <summary>Tek sayfalık, tek satır metinli geçerli bir PDF üretir (başlık ASCII'ye indirgenir).</summary>
    private static byte[] Pdf(string title)
    {
        string text = new([.. title.Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            .Select(c => c == 'ı' ? 'i' : c)
            .Where(c => c is >= ' ' and <= '~' && c is not ('(' or ')' or '\\'))]);
        string stream = $"BT /F1 14 Tf 60 780 Td ({text}) Tj ET";
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            $"<< /Length {stream.Length} >>\nstream\n{stream}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        ];

        StringBuilder pdf = new("%PDF-1.4\n");
        List<int> offsets = [];
        for (int i = 0; i < objects.Length; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        int xref = pdf.Length;
        pdf.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (int offset in offsets)
        {
            pdf.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        }

        pdf.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }
}
