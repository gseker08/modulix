using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Modulix.Shared.Auth;
using Modulix.Shared.Records;

namespace Modulix.Api.Development.Demo;

/// <summary>Örnek veri isteği başarısız oldu: hangi uç, hangi durum kodu ve sunucunun yanıtı.</summary>
public sealed class DemoSeedException(string message) : Exception(message);

/// <summary>
/// Örnek veriyi gerçek API uçlarından yazan, bir demo kullanıcısının oturumunu taşıyan istemci. Veri böylece arayüzden
/// girilmiş gibi kayıt boru hattından ve modül servislerinden geçer (izin, doğrulama, numara serisi, audit, outbox).
/// Başarısız istek <see cref="DemoSeedException"/> fırlatır; ileti ucu ve sunucunun yanıtını taşır.
/// </summary>
public sealed class DemoApi(HttpClient http, string userEmail) : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        // Metin değişimi (Text) Türkçe karakterli düz metin üzerinde çalışsın diye \uXXXX kaçışı yapılmaz.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// İstek gövdesindeki ve form alanlarındaki metne uygulanan tenant'a özel değişim (ör. Beta'da "Acme Lojistik" yerine firma adı,
    /// Acme kullanıcı adı ve e-postaları yerine yerine geçen üyeninkiler). Bölümlerin Acme metinlerini kopyalamadan Beta'da da yazılmasını sağlar.
    /// </summary>
    public Func<string, string>? Text { get; set; }

    private string Localize(string value) => Text is null ? value : Text(value);

    /// <summary>Özel durumlar (ör. çok parçalı yükleme) için ham istemci; çerezler ve taban adres hazırdır.</summary>
    public HttpClient Http => http;

    public string UserEmail => userEmail;

    public async Task LoginAsync(string password, Guid tenantId, bool selectTenant, CancellationToken ct)
    {
        await SendAsync(HttpMethod.Post, "/api/auth/login", new LoginRequest(userEmail, password), ct);
        if (selectTenant)
        {
            await SendAsync(HttpMethod.Post, "/api/auth/active-tenant", new SelectTenantRequest(tenantId), ct);
        }
    }

    public Task<JsonNode?> GetAsync(string url, CancellationToken ct = default) => SendAsync(HttpMethod.Get, url, null, ct);

    public Task<JsonNode?> PostAsync(string url, object? body = null, CancellationToken ct = default) => SendAsync(HttpMethod.Post, url, body, ct);

    public Task<JsonNode?> PutAsync(string url, object? body = null, CancellationToken ct = default) => SendAsync(HttpMethod.Put, url, body, ct);

    public Task<JsonNode?> PatchAsync(string url, object? body = null, CancellationToken ct = default) => SendAsync(HttpMethod.Patch, url, body, ct);

    public Task<JsonNode?> DeleteAsync(string url, CancellationToken ct = default) => SendAsync(HttpMethod.Delete, url, null, ct);

    /// <summary>Yanıttaki <c>id</c> alanını döndüren POST (uçların çoğu oluşturulan kaydı döner).</summary>
    public async Task<Guid> CreateAsync(string url, object? body = null, CancellationToken ct = default)
    {
        JsonNode? response = await PostAsync(url, body, ct);
        return IdOf(response, url);
    }

    /// <summary>Genel kayıt ucundan (<c>/api/records/{entityKey}</c>) kayıt oluşturur; kimliğini döner.</summary>
    public async Task<Guid> CreateRecordAsync(string entityKey, JsonObject values, CancellationToken ct = default)
    {
        string url = $"/api/records/{entityKey}";
        JsonNode? response = await PostAsync(url, new RecordWriteRequest(values), ct);
        return IdOf(response, url);
    }

    /// <summary>Genel kayıt ucundan kaydı günceller; sürümü kendisi okur.</summary>
    public async Task UpdateRecordAsync(string entityKey, Guid id, JsonObject values, CancellationToken ct = default)
    {
        string url = $"/api/records/{entityKey}/{id}";
        JsonNode? current = await GetAsync(url, ct);
        long version = current!["version"]!.GetValue<long>();
        await PutAsync(url, new RecordWriteRequest(values, version), ct);
    }

    /// <summary>Genel kayıt ucunda arar; ilk eşleşen kaydın kimliği, yoksa null. Başka bölümün oluşturduğu kaydı bulmak içindir.</summary>
    public async Task<Guid?> FindRecordAsync(string entityKey, string search, CancellationToken ct = default)
    {
        JsonNode? page = await GetAsync($"/api/records/{entityKey}?pageSize=5&search={Uri.EscapeDataString(search)}", ct);
        JsonNode? first = page?["items"]?.AsArray().FirstOrDefault();
        return first is null ? null : first["id"]!.GetValue<Guid>();
    }

    /// <summary><see cref="FindRecordAsync"/> ile aynı; kayıt yoksa hata.</summary>
    public async Task<Guid> RequireRecordAsync(string entityKey, string search, CancellationToken ct = default) =>
        await FindRecordAsync(entityKey, search, ct)
        ?? throw new DemoSeedException($"Örnek veri: '{search}' kaydı bulunamadı ({entityKey}). Önceki bölüm çalıştı mı?");

    /// <summary>Kayıt türünde en az bir kayıt var mı? Bölümün "zaten dolduruldu" denetimi için.</summary>
    public async Task<bool> AnyRecordAsync(string entityKey, CancellationToken ct = default)
    {
        JsonNode? page = await GetAsync($"/api/records/{entityKey}?pageSize=1", ct);
        return page!["totalCount"]!.GetValue<int>() > 0;
    }

    /// <summary>Çok parçalı dosya yüklemesi (alan adı varsayılan <c>file</c>); ek form alanları <paramref name="fields"/> ile.</summary>
    public async Task<JsonNode?> UploadAsync(
        string url, string fileName, string contentType, byte[] content, IReadOnlyDictionary<string, string>? fields = null,
        string fileField = "file", CancellationToken ct = default)
    {
        using MultipartFormDataContent form = new();
        ByteArrayContent file = new(content);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        form.Add(file, fileField, fileName);
        foreach ((string name, string value) in fields ?? new Dictionary<string, string>())
        {
            form.Add(new StringContent(Localize(value)), name);
        }

        using HttpResponseMessage response = await http.PostAsync(url, form, ct);
        return await ReadAsync(HttpMethod.Post, url, response, ct);
    }

    public void Dispose() => http.Dispose();

    private async Task<JsonNode?> SendAsync(HttpMethod method, string url, object? body, CancellationToken ct)
    {
        using HttpRequestMessage request = new(method, url);
        if (body is not null)
        {
            request.Content = new StringContent(Localize(JsonSerializer.Serialize(body, body.GetType(), Json)), System.Text.Encoding.UTF8, "application/json");
        }

        using HttpResponseMessage response = await http.SendAsync(request, ct);
        return await ReadAsync(method, url, response, ct);
    }

    private async Task<JsonNode?> ReadAsync(HttpMethod method, string url, HttpResponseMessage response, CancellationToken ct)
    {
        string text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new DemoSeedException(
                $"Örnek veri isteği başarısız: {method} {url} ({userEmail}) -> {(int)response.StatusCode} {response.StatusCode}\n{text}");
        }

        if (response.StatusCode == HttpStatusCode.NoContent || string.IsNullOrWhiteSpace(text)
            || response.Content.Headers.ContentType?.MediaType?.Contains("json", StringComparison.OrdinalIgnoreCase) != true)
        {
            return null;
        }

        return JsonNode.Parse(text);
    }

    private static Guid IdOf(JsonNode? response, string url) =>
        response?["id"]?.GetValue<Guid>() ?? throw new DemoSeedException($"Örnek veri: {url} yanıtında 'id' yok.");
}
