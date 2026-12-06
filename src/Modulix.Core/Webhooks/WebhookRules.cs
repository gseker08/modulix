using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Events;

namespace Modulix.Core.Webhooks;

/// <summary>
/// Giden webhook kuralları (ADR-0064): hedef adres doğrulaması, iç ağ engeli (SSRF), Standard Webhooks imzası, gövde ve yeniden deneme aralıkları.
/// Saf kurallardır; ağa ve veritabanına dokunmaz (birim testleri buradan sınar).
/// </summary>
public static class WebhookRules
{
    /// <summary>Tenant başına en çok uç nokta.</summary>
    public const int MaxEndpointsPerTenant = 10;

    /// <summary>Bir teslimin en çok deneme sayısı (ilk gönderim dahil).</summary>
    public const int MaxAttempts = 8;

    /// <summary>Sır yenilendikten sonra eski sırrın da imzaya eklendiği süre.</summary>
    public static readonly TimeSpan SecretOverlap = TimeSpan.FromHours(24);

    /// <summary>Art arda bu kadar başarısız denemeden sonra uç nokta kendiliğinden kapatılır.</summary>
    public const int AutoDisableAfterFailures = 30;

    /// <summary>Başarılı ve iptal edilmiş teslimlerin saklama süresi.</summary>
    public static readonly TimeSpan SucceededRetention = TimeSpan.FromDays(7);

    /// <summary>Başarısız teslimlerin saklama süresi (elle yeniden gönderilebilsin diye daha uzun).</summary>
    public static readonly TimeSpan FailedRetention = TimeSpan.FromDays(30);

    /// <summary>Gövdenin en büyük boyutu (UTF-8 bayt).</summary>
    public const int MaxBodyBytes = 64 * 1024;

    /// <summary>Tek gönderimin zaman aşımı.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>Test gönderiminin olay türü; beyan edilmiş iş olayı değildir, yalnızca "Test gönder" ile oluşur.</summary>
    public const string TestEventType = "webhook.test";

    // n. başarısız denemeden sonraki bekleme: 1 dk, 5 dk, 30 dk, 2 sa, 5 sa, 10 sa, 10 sa (toplam ~28 saat).
    private static readonly TimeSpan[] RetryDelays =
    [
        TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2),
        TimeSpan.FromHours(5), TimeSpan.FromHours(10), TimeSpan.FromHours(10),
    ];

    /// <summary><paramref name="attempts"/> başarısız denemeden sonra beklenecek süre.</summary>
    public static TimeSpan RetryDelay(int attempts) => RetryDelays[Math.Clamp(attempts, 1, RetryDelays.Length) - 1];

    // Ad yerel ağı anlatıyorsa DNS'e gitmeden reddedilir.
    private static readonly string[] BlockedHostSuffixes = [".localhost", ".local", ".internal", ".localdomain", ".home.arpa"];

    /// <summary>
    /// Uç nokta adresini doğrular: mutlak <c>https</c> adresi, kullanıcı bilgisi yok, parça yok, ad yerel değil, IP yazılmışsa genel bir adres,
    /// port 443 ya da 1024 ve üstü. Hata yoksa null, varsa kullanıcıya gösterilecek ileti.
    /// </summary>
    public static string? ValidateUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return "Adres zorunludur.";
        }

        url = url.Trim();
        if (url.Length > WebhookEndpoint.UrlMaxLength)
        {
            return $"Adres en çok {WebhookEndpoint.UrlMaxLength} karakter olabilir.";
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            return "Adres geçerli bir URL olmalı.";
        }

        if (uri.Scheme != Uri.UriSchemeHttps)
        {
            return "Adres https:// ile başlamalı.";
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return "Adreste kullanıcı adı ya da şifre olamaz.";
        }

        if (!string.IsNullOrEmpty(uri.Fragment))
        {
            return "Adreste # ile başlayan bölüm olamaz.";
        }

        if (uri.Port != 443 && uri.Port < 1024)
        {
            return "Port 443 ya da 1024 ve üstü olmalı.";
        }

        string host = uri.IdnHost.TrimEnd('.').ToLowerInvariant();
        if (host.Length == 0 || host == "localhost" || BlockedHostSuffixes.Any(s => host.EndsWith(s, StringComparison.Ordinal)))
        {
            return "Yerel ağ adresine gönderim yapılamaz.";
        }

        if (uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6)
        {
            if (!IPAddress.TryParse(host.Trim('[', ']'), out IPAddress? address) || IsBlocked(address))
            {
                return "Yerel ya da özel ağ adresine gönderim yapılamaz.";
            }
        }
        else if (uri.HostNameType != UriHostNameType.Dns || !host.Contains('.', StringComparison.Ordinal))
        {
            return "Adres tam bir alan adı içermeli.";
        }

        return null;
    }

    /// <summary>
    /// Adres genel internette değilse engellenir: geri döngü, özel ağ, bağlantı yerel (bulut metadata 169.254.169.254 dahil), CGNAT, belge ve
    /// test blokları, çoklu yayın, ayrılmış aralıklar; IPv6'da benzerleri ve IPv4 gömen biçimler (eşlenmiş, NAT64, 6to4).
    /// </summary>
    public static bool IsBlocked(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            byte[] b = address.GetAddressBytes();
            return b[0] == 0                                   // 0.0.0.0/8
                || b[0] == 10                                  // 10/8
                || b[0] == 127                                 // geri döngü
                || (b[0] == 100 && b[1] >= 64 && b[1] <= 127)  // CGNAT 100.64/10
                || (b[0] == 169 && b[1] == 254)                // bağlantı yerel, bulut metadata
                || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)   // 172.16/12
                || (b[0] == 192 && b[1] == 0 && b[2] == 0)     // 192.0.0/24
                || (b[0] == 192 && b[1] == 0 && b[2] == 2)     // TEST-NET-1
                || (b[0] == 192 && b[1] == 168)                // 192.168/16
                || (b[0] == 192 && b[1] == 88 && b[2] == 99)   // eski 6to4 aktarıcı
                || (b[0] == 198 && (b[1] == 18 || b[1] == 19)) // kıyaslama 198.18/15
                || (b[0] == 198 && b[1] == 51 && b[2] == 100)  // TEST-NET-2
                || (b[0] == 203 && b[1] == 0 && b[2] == 113)   // TEST-NET-3
                || b[0] >= 224;                                // çoklu yayın, ayrılmış, yayın
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.Equals(IPAddress.IPv6Any) || address.Equals(IPAddress.IPv6Loopback)
                || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast)
            {
                return true;
            }

            byte[] b = address.GetAddressBytes();
            return (b[0] & 0xFE) == 0xFC                                                    // fc00::/7 benzersiz yerel
                || (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8)            // 2001:db8::/32 belge
                || (b[0] == 0x20 && b[1] == 0x02)                                            // 6to4 (IPv4 gömer)
                || (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x00 && b[3] == 0x00)            // 2001::/32 Teredo (IPv4 gömer)
                || (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B)            // 64:ff9b::/96 ve 64:ff9b:1::/48 NAT64
                || b.Take(10).All(x => x == 0);                                              // ::/80 (IPv4 uyumlu ve ayrılmış)
        }

        return true;
    }

    /// <summary>Yeni imza sırrı: <c>whsec_</c> + 32 rastgele baytın base64'ü (Standard Webhooks biçimi).</summary>
    public static string NewSecret() => "whsec_" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    /// <summary>Birden çok sırla imza (sır yenileme geçişi): imzalar boşlukla ayrılır; alıcı herhangi biri uyuşursa kabul eder.</summary>
    public static string Sign(IEnumerable<string> secrets, string messageId, long timestamp, string body) =>
        string.Join(' ', secrets.Select(s => Sign(s, messageId, timestamp, body)));

    /// <summary>
    /// Standard Webhooks imzası: <c>v1,</c> + base64(HMAC-SHA256(sır, "{id}.{zaman}.{gövde}")). Sırrın anahtarı <c>whsec_</c> önekinden sonraki
    /// base64 baytlarıdır.
    /// </summary>
    public static string Sign(string secret, string messageId, long timestamp, string body)
    {
        byte[] key = Convert.FromBase64String(secret.StartsWith("whsec_", StringComparison.Ordinal) ? secret["whsec_".Length..] : secret);
        byte[] data = Encoding.UTF8.GetBytes($"{messageId}.{timestamp}.{body}");
        return "v1," + Convert.ToBase64String(HMACSHA256.HashData(key, data));
    }

    /// <summary>Alan seçimini saklanacak biçime çevirir: olaylar ve alanlar sıralı; seçim yoksa null.</summary>
    public static string? SerializeFieldSelection(IReadOnlyDictionary<string, IReadOnlyList<string>>? selection)
    {
        if (selection is null || selection.Count == 0)
        {
            return null;
        }

        JsonObject json = [];
        foreach ((string eventType, IReadOnlyList<string> fields) in selection.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            json[eventType] = new JsonArray([.. fields.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(f => (JsonNode)JsonValue.Create(f)!)]);
        }

        return json.ToJsonString();
    }

    /// <summary>Saklanan alan seçimini okur. Okunamayan değer "seçim yok" sayılır (olayın izinle süzülmüş bütün alanları gider); olay yazımını düşürmez.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> ParseFieldSelection(string? stored)
    {
        Dictionary<string, IReadOnlyList<string>> result = new(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(stored))
        {
            return result;
        }

        JsonObject? json;
        try
        {
            json = JsonNode.Parse(stored) as JsonObject;
        }
        catch (System.Text.Json.JsonException)
        {
            return result;
        }

        if (json is null)
        {
            return result;
        }

        foreach ((string eventType, JsonNode? fields) in json)
        {
            if (fields is JsonArray array)
            {
                result[eventType] = [.. array.Select(f => f is JsonValue value && value.TryGetValue(out string? name) ? name : null).OfType<string>()];
            }
        }

        return result;
    }

    /// <summary>Uç noktanın alan seçimiyle gövde: yalnızca seçilen alanlar gider; seçilmeyen gizli alanın adı da bildirilmez.</summary>
    public static string BuildBody(EventEnvelope envelope, IReadOnlyCollection<string>? onlyFields)
    {
        if (onlyFields is null)
        {
            return BuildBody(envelope);
        }

        JsonObject payload = [];
        foreach ((string field, JsonNode? value) in envelope.Payload)
        {
            if (onlyFields.Contains(field, StringComparer.Ordinal))
            {
                payload[field] = value?.DeepClone();
            }
        }

        return BuildBody(envelope with { Payload = payload, HiddenFields = [.. envelope.HiddenFields.Where(f => onlyFields.Contains(f, StringComparer.Ordinal))] });
    }

    /// <summary>
    /// Olayın alıcıya gidecek gövdesi: <c>{ type, version, id, timestamp, data: { entityKey, recordId, recordVersion, companyId, fields, hiddenFields } }</c>.
    /// <c>fields</c> iş olayının düz payload'ıdır (beyan edilmiş alanlar); aboneliğin izniyle görülemeyen hassas alanlar zaten çıkarılmıştır.
    /// </summary>
    public static string BuildBody(EventEnvelope envelope) => new JsonObject
    {
        ["type"] = envelope.EventType,
        ["version"] = envelope.SchemaVersion,
        ["id"] = envelope.Id.ToString(),
        ["timestamp"] = envelope.OccurredAt.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        ["data"] = new JsonObject
        {
            ["entityKey"] = envelope.EntityKey,
            ["recordId"] = envelope.RecordId.ToString(),
            ["recordVersion"] = envelope.Sequence,
            ["companyId"] = envelope.CompanyId?.ToString(),
            ["fields"] = envelope.Payload.DeepClone(),
            ["hiddenFields"] = new JsonArray([.. envelope.HiddenFields.Select(f => (JsonNode)JsonValue.Create(f)!)]),
        },
    }.ToJsonString();

    /// <summary>Test gönderiminin gövdesi: gerçek veri içermez.</summary>
    public static string BuildTestBody(Guid eventId, DateTimeOffset now) => new JsonObject
    {
        ["type"] = TestEventType,
        ["version"] = 1,
        ["id"] = eventId.ToString(),
        ["timestamp"] = now.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        ["data"] = new JsonObject { ["message"] = "Modülix webhook test gönderimi" },
    }.ToJsonString();
}
