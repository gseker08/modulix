using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modulix.Shared.Reporting;

namespace Modulix.Web.Services;

/// <summary>
/// API ile konuşmanın tek yolu. Oturum çerezi tarayıcı tarafından eklenir (aynı adres). Hatalar istisna
/// değil sonuç olarak döner: ekran alan hatalarını alanın altında, diğerlerini sayfanın üstünde gösterir.
/// </summary>
public sealed class ApiClient(HttpClient http, SessionExpiry? expiry = null)
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    public Task<ApiResult<T>> GetAsync<T>(string url) => SendAsync<T>(() => http.GetAsync(url));

    public Task<ApiResult<T>> PostAsync<T>(string url, object body) => SendAsync<T>(() => http.PostAsJsonAsync(url, body, Json));

    public Task<ApiResult<T>> PutAsync<T>(string url, object body) => SendAsync<T>(() => http.PutAsJsonAsync(url, body, Json));

    /// <summary>İstek gövdesi JSON, yanıtı dosya olan çağrı (ör. oturumsuz müşteri sayfasının PDF'i; belirteç gövdede gider).</summary>
    public Task<ApiResult<byte[]>> PostForFileAsync(string url, object body) => SendAsync<byte[]>(() => http.PostAsJsonAsync(url, body, Json));

    /// <summary>Gövdesi dosyanın kendisi olan istek (ör. logo).</summary>
    public Task<ApiResult<T>> PutBytesAsync<T>(string url, byte[] body, string contentType) => SendAsync<T>(() =>
    {
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        return http.PutAsync(url, content);
    });

    /// <summary>Gövdesi dosyanın kendisi olan POST (ör. talep eki).</summary>
    public Task<ApiResult<T>> PostBytesAsync<T>(string url, byte[] body, string contentType) => SendAsync<T>(() =>
    {
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
        return http.PostAsync(url, content);
    });

    /// <summary>Çok parçalı form gövdesiyle POST (ör. kayda dosya yükleme, <c>/api/files</c>).</summary>
    public Task<ApiResult<T>> PostFormAsync<T>(string url, MultipartFormDataContent content) => SendAsync<T>(() => http.PostAsync(url, content));

    public Task<ApiResult<bool>> DeleteAsync(string url) => SendAsync<bool>(() => http.DeleteAsync(url));

    private async Task<ApiResult<T>> SendAsync<T>(Func<Task<HttpResponseMessage>> send)
    {
        HttpResponseMessage response;
        try
        {
            response = await send();
        }
        catch (HttpRequestException)
        {
            return ApiResult<T>.Fail(0, Texts.GetOr("api.error.unreachable", "Sunucuya ulaşılamadı. Bağlantınızı kontrol edip tekrar deneyin."));
        }

        using (response)
        {
            if (response.IsSuccessStatusCode)
            {
                if (response.StatusCode == HttpStatusCode.NoContent || typeof(T) == typeof(bool))
                {
                    return ApiResult<T>.Ok(typeof(T) == typeof(bool) ? (T)(object)true : default!);
                }

                if (typeof(T) == typeof(byte[]))
                {
                    return ApiResult<T>.Ok((T)(object)await response.Content.ReadAsByteArrayAsync());
                }

                return ApiResult<T>.Ok((await response.Content.ReadFromJsonAsync<T>(Json))!);
            }

            var problem = await ReadProblemAsync(response);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                // Oturum sunucuda geçersiz: ekranlar tek tek uyarı göstermek yerine girişe yönlendirilir.
                expiry?.Notify();
            }

            var message = response.StatusCode switch
            {
                HttpStatusCode.Unauthorized => Texts.GetOr("api.error.unauthorized", "Oturumunuz kapanmış. Lütfen yeniden giriş yapın."),
                HttpStatusCode.Forbidden => problem?.Detail ?? problem?.Title ?? Texts.GetOr("api.error.forbidden", "Bu işlem için yetkiniz yok."),
                HttpStatusCode.NotFound => problem?.Title ?? Texts.GetOr("api.error.not-found", "Kayıt bulunamadı."),
                HttpStatusCode.Conflict => problem?.Title ?? Texts.GetOr("api.error.conflict", "Kayıt başka biri tarafından değiştirildi."),
                // Alan hatası (errors) varsa sayfa üstü genel metindir, somut ileti alanın altında kalır. Alan hatası yoksa iş kuralı reddidir
                // ("Ret için gerekçe yazın.", "adımda talep sahibinden başka etkin onaycı yok"): somut ileti başlıktadır, kullanıcıya gösterilir.
                HttpStatusCode.UnprocessableEntity => problem?.Message
                    ?? (problem?.Issues is not null || problem?.Errors is not { Count: > 0 } ? problem?.Title : null)
                    ?? Texts.GetOr("api.error.validation", "Lütfen işaretli alanları düzeltin."),
                HttpStatusCode.TooManyRequests => Texts.GetOr("api.error.too-many-requests", "Çok fazla istek gönderdiniz. Lütfen biraz bekleyip tekrar deneyin."),
                HttpStatusCode.BadRequest when problem?.Errors is { Count: > 0 } errors => errors.Values.SelectMany(e => e).First(),
                _ => problem?.Title ?? Texts.GetOr("api.error.unexpected", "Beklenmeyen bir hata oluştu."),
            };

            return ApiResult<T>.Fail(response.StatusCode, message, problem?.Errors, problem?.Code, problem?.Issues, problem?.MessageCode);
        }
    }

    private static async Task<ApiProblem?> ReadProblemAsync(HttpResponseMessage response)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<ApiProblem>(Json);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            return null;
        }
    }

    private sealed record ApiProblem(string? Title, string? Detail, Dictionary<string, string[]>? Errors, string? Code = null, string? Message = null, List<ReportIssueDto>? Issues = null, string? MessageCode = null);
}

public sealed class ApiResult<T>
{
    private static readonly IReadOnlyDictionary<string, string[]> NoErrors = new Dictionary<string, string[]>();

    private static readonly IReadOnlyList<ReportIssueDto> NoIssues = [];

    private ApiResult(
        T? value, HttpStatusCode status, string? error, IReadOnlyDictionary<string, string[]>? fieldErrors, string? code = null, IReadOnlyList<ReportIssueDto>? issues = null, string? messageCode = null)
    {
        Code = code;
        MessageCode = messageCode;
        Issues = issues ?? NoIssues;
        Value = value;
        Status = status;
        Error = error;
        FieldErrors = fieldErrors ?? NoErrors;
    }

    public T? Value { get; }

    public HttpStatusCode Status { get; }

    /// <summary>Kullanıcıya gösterilecek mesaj; başarılıysa null.</summary>
    public string? Error { get; }

    /// <summary>Alan adı (camelCase) → mesajlar. Sunucunun doğrulama sonucudur.</summary>
    public IReadOnlyDictionary<string, string[]> FieldErrors { get; }

    public bool IsSuccess => Error is null;

    /// <summary>Sunucunun kararlı hata anahtarı (ör. price-not-found); yoksa null.</summary>
    public string? Code { get; }

    /// <summary>Sunucu iletisinin kararlı anahtarı (<c>server.*</c> ya da modül anahtarı); dilden bağımsızdır, yoksa null. İleti metnini aramak yerine buna bakılır.</summary>
    public string? MessageCode { get; }

    public static ApiResult<T> Ok(T value) => new(value, HttpStatusCode.OK, null, null);

    /// <summary>Rapor merkezi 422 yanıtının <c>issues</c> uzantısı (sütun/süzgeç sorunları); yoksa boş.</summary>
    public IReadOnlyList<ReportIssueDto> Issues { get; }

    public static ApiResult<T> Fail(
        HttpStatusCode status, string error, IReadOnlyDictionary<string, string[]>? fieldErrors = null, string? code = null, IReadOnlyList<ReportIssueDto>? issues = null, string? messageCode = null) =>
        new(default, status, error, fieldErrors, code, issues, messageCode);
}
