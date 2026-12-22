using System.Text.Json.Nodes;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Notifications;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Settings;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Hosting;
using Modulix.Modules.Crm.Quotes;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Endpoints;

/// <summary>
/// Teklif belgesi (PDF), paylaşım bağlantısı ve müşteri sayfası uç noktaları (ADR-0019, dilim 3).
/// <list type="bullet">
///   <item><b>İç uçlar</b> (<c>/api/crm/quotes/{id}/documents|share-links|decisions</c>): oturumlu; belge okuma <c>crm.quotes.read</c>,
///   üretme/bağlantı <c>crm.quotes.share</c>. Maliyet ve iç not hiçbir çıktıya girmez.</item>
///   <item><b>Herkese açık uçlar</b> (<c>/api/public/quotes/{tenant}/view|pdf|decision</c>): oturumsuz; kimlik doğrulama bağlantı belirtecine
///   sahip olmaktır. Belirteç <b>yolda/sorguda değil gövdede</b> taşınır ve müşteri sayfasında URL parçasındadır (#): sunucu erişim
///   günlüklerine ve Referer başlığına girmez. Tenant URL'deki kısa addan sunucuda çözülür; istek "crm.quote-customer" sistem
///   kimliğiyle kendi tenant kapsamında çalışır. Hız sınırı (IP + tenant), 8 KB gövde sınırı, tek tip "geçersiz bağlantı" yanıtı ve
///   önbelleğe alma yasağı uygulanır.</item>
/// </list>
/// </summary>
internal static class QuoteSharingEndpoints
{
    public const string ViewPolicy = "quote-public";
    public const string DecisionPolicy = "quote-public-decision";
    public const int MaxBodyBytes = 8 * 1024;

    /// <summary>IP + tenant başına dakikadaki istek sınırı (<c>QuotePublic:RateLimitPerMinute</c>, varsayılan 60; karar için 1/6'sı).</summary>
    /// <summary>Müşteri sayfasının sistem kimliği: izinler yalnızca "crm.quote-customer" aboneliğinin bildirdikleridir (teklifi okuma, karar kaydı).</summary>
    private const string CustomerIdentity = "crm.quote-customer";

    /// <summary>
    /// Müşteri sayfasının hız sınırları (IP + tenant başına dakikada <c>QuotePublic:RateLimitPerMinute</c>, en az 2, varsayılan 60; karar bunun altıda biri,
    /// en az 2). Modülün <c>ConfigureServices</c>'inde kaydolur; sınır istek anında okunur.
    /// </summary>
    public static void AddQuotePublicRateLimit(this IServiceCollection services) =>
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(ViewPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
                $"view|{context.Connection.RemoteIpAddress}|{context.Request.RouteValues["tenant"]}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = Permits(context), Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
            options.AddPolicy(DecisionPolicy, context => RateLimitPartition.GetFixedWindowLimiter(
                $"decision|{context.Connection.RemoteIpAddress}|{context.Request.RouteValues["tenant"]}",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = Math.Max(2, Permits(context) / 6), Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
        });

    private static int Permits(HttpContext context) =>
        RateLimits.PerNode(context.RequestServices.GetRequiredService<IConfiguration>(), "QuotePublic:RateLimitPerMinute", 60, minimum: 2);

    /// <summary><paramref name="routes"/> host tarafından oturumsuz <c>/api/public</c> grubu olarak gelir (ADR-0046); yollar <c>/api/public/quotes/{tenant}/…</c>.</summary>
    public static void MapPublic(IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/quotes/{tenant}").WithTags("Teklif müşteri sayfası (herkese açık)");
        group.MapPost("/view", ViewAsync).RequireRateLimiting(ViewPolicy);
        group.MapPost("/pdf", PdfAsync).RequireRateLimiting(ViewPolicy);
        group.MapPost("/decision", DecisionAsync).RequireRateLimiting(DecisionPolicy);
    }

    public static void MapInternal(RouteGroupBuilder quotes)
    {
        quotes.MapGet("/{id:guid}/documents", async (Guid id, IQuoteSharing sharing, CancellationToken ct) =>
        {
            var result = await sharing.ListDocumentsAsync(id, ct);
            return result.IsSuccess ? Results.Ok(result.Value!.Select(ToDto).ToList()) : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(CrmModule.Permissions.QuotesRead);

        quotes.MapGet("/{id:guid}/documents/{documentId:guid}/file", async (Guid id, Guid documentId, IQuoteSharing sharing, HttpContext http, CancellationToken ct) =>
        {
            var result = await sharing.GetDocumentAsync(id, documentId, ct);
            if (!result.IsSuccess)
            {
                return RecordProblems.ToProblem(result.Error!);
            }

            http.Response.Headers.CacheControl = "private, no-store";
            return Results.File(result.Value!.Content, result.Value.ContentType, result.Value.Info.FileName);
        }).RequirePermission(CrmModule.Permissions.QuotesRead);

        // Belgeyi sunulmuş tekliften üretir (yoksa); varsa mevcut belge döner. Belge değiştirilmez.
        quotes.MapPost("/{id:guid}/documents", async (Guid id, QuoteDocumentService documents, CancellationToken ct) =>
        {
            var result = await documents.EnsureAsync(id, ct);
            return result.IsSuccess ? Results.Ok(ToDto(result.Value!)) : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(CrmModule.Permissions.QuotesRead);

        // Listeleme e-posta durumunu kuyruktan okur ve teklifin gönderim durumunu buna eşitler (arka plan işleyicisi tenant bağlamına yazmaz).
        quotes.MapGet("/{id:guid}/share-links", async (Guid id, IQuoteSharing sharing, QuoteDelivery delivery, CancellationToken ct) =>
        {
            var result = await sharing.ListLinksAsync(id, ct);
            if (!result.IsSuccess)
            {
                return RecordProblems.ToProblem(result.Error!);
            }

            var states = await SyncDeliveryAsync(id, result.Value!, delivery, sharing, ct);
            return Results.Ok(result.Value!.Select(l => ToDto(l, states.GetValueOrDefault(l.Id))).ToList());
        }).RequirePermission(CrmModule.Permissions.QuotesRead);

        quotes.MapPost("/{id:guid}/share-links", async (Guid id, CreateQuoteShareLinkRequest request, QuoteDocumentService documents, IQuoteSharing sharing,
            QuoteDelivery delivery, IRecordPipeline pipeline, IEmailComposer composer, IRecipientLanguage languages, ILogger<QuoteDelivery> log,
            HttpContext http, CancellationToken ct) =>
        {
            // E-posta isteniyorsa alıcı adresi zorunludur; bağlantı oluşmadan reddedilir.
            if (request.SendEmail && string.IsNullOrWhiteSpace(request.RecipientEmail))
            {
                var message = "E-posta göndermek için alıcı e-postası girin.";
                return RecordProblems.ToProblem(new RecordError(RecordErrorCode.ValidationFailed, message, [new RecordFieldError("recipientEmail", message)]));
            }

            if (request.TemplateId is not null && !request.SendEmail)
            {
                return Invalid("templateId", CrmMessages.Quote.TemplateNeedsEmail);
            }

            if (request.TemplateId is null && (request.Subject is not null || request.BodyHtml is not null || request.AttachmentIds is not null))
            {
                return Invalid("templateId", CrmMessages.Quote.ContentNeedsTemplate);
            }

            // Şablonla gönderimde içerik önce denetlenir: reddedilirse belge ve bağlantı oluşmaz.
            ComposedEmail? composed = null;
            if (request.TemplateId is { } templateId)
            {
                var language = request.Language ?? (await sharing.CustomerTextsAsync(id, ct)).Language;
                var content = await composer.ComposeAsync(
                    new ComposedEmailInput(templateId, CrmModule.Entities.Quote, request.Subject, request.BodyHtml, language, request.AttachmentIds), ct);
                if (!content.IsSuccess)
                {
                    return RecordProblems.ToProblem(content.Error!);
                }

                composed = content.Value;
            }

            // Belge henüz yoksa (ör. sunum sırasında üretilemediyse) bağlantıdan önce üretilir.
            var document = await documents.EnsureAsync(id, ct);
            if (!document.IsSuccess)
            {
                return RecordProblems.ToProblem(document.Error!);
            }

            var result = await sharing.CreateLinkAsync(id, new QuoteShareRequest(
                request.DocumentId ?? document.Value!.Id, request.ValidDays, request.RecipientName, request.RecipientEmail, request.TemplateId,
                composed?.Language), ct);
            if (!result.IsSuccess)
            {
                return RecordProblems.ToProblem(result.Error!);
            }

            var slug = await documents.TenantSlugAsync(ct);
            var path = $"teklif/{slug}#t={result.Value!.Token}";
            QuoteLinkDelivery? state = null;
            if (request.SendEmail)
            {
                // Bağlantı oluştu; e-posta kuyruğa yazılamazsa durum dürüstçe "Failed" gösterilir (bağlantı yine de elle iletilebilir).
                try
                {
                    var quote = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.Quote, id), ct);
                    var dto = ResourceEndpoints.ToDto<QuoteDto>(quote.Value!);
                    var url = $"{PublicUrl.Resolve(http)}/{path}";
                    if (composed is null)
                    {
                        await delivery.EnqueueAsync(result.Value.Link.Id, request.RecipientEmail!.Trim(), request.RecipientName, (await documents.SellerNameAsync(ct)),
                            dto.QuoteNumber, dto.Title, dto.ValidUntil, url, await sharing.CustomerTextsAsync(id, ct), ct);
                    }
                    else
                    {
                        delivery.EnqueueComposed(result.Value.Link.Id, request.RecipientEmail!.Trim(), request.RecipientName, composed, dto.ValidUntil, url,
                            await languages.ForLanguageAsync(composed.Language, ct));
                    }

                    state = (await delivery.GetAsync([result.Value.Link.Id], ct)).GetValueOrDefault(result.Value.Link.Id)
                        ?? new QuoteLinkDelivery(QuoteDeliveryStatus.Pending, null, null);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    log.LogWarning(exception, "Teklif {QuoteId} bağlantı e-postası kuyruğa yazılamadı.", id);
                    state = new QuoteLinkDelivery(QuoteDeliveryStatus.Failed, "E-posta kuyruğa yazılamadı.", null);
                }

                var all = await sharing.ListLinksAsync(id, ct);
                if (all.IsSuccess)
                {
                    await SyncDeliveryAsync(id, all.Value!, delivery, sharing, ct, (result.Value.Link.Id, state));
                }
            }

            return Results.Created($"/api/crm/quotes/{id}/share-links", new QuoteShareLinkCreatedDto(ToDto(result.Value.Link, state), result.Value.Token, path));
        }).RequirePermission(CrmModule.Permissions.QuotesRead);

        // Gönderim penceresinin varsayılan dili: müşterinin yazışma dili. Görünmeyen teklif 404.
        quotes.MapGet("/{id:guid}/share-links/email-language", async (Guid id, IRecordPipeline pipeline, IQuoteSharing sharing, CancellationToken ct) =>
        {
            var quote = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.Quote, id), ct);
            return quote.IsSuccess
                ? Results.Ok(new QuoteEmailLanguageDto((await sharing.CustomerTextsAsync(id, ct)).Language))
                : RecordProblems.ToProblem(quote.Error!);
        }).RequirePermission(CrmModule.Permissions.QuotesRead);

        quotes.MapPost("/{id:guid}/share-links/{linkId:guid}/revoke", async (Guid id, Guid linkId, RevokeQuoteShareLinkRequest request, IQuoteSharing sharing, CancellationToken ct) =>
        {
            var result = await sharing.RevokeLinkAsync(id, linkId, request.Reason, ct);
            return result.IsSuccess ? Results.Ok(ToDto(result.Value!)) : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(CrmModule.Permissions.QuotesRead);

        quotes.MapGet("/{id:guid}/decisions", async (Guid id, IQuoteSharing sharing, CancellationToken ct) =>
        {
            var result = await sharing.DecisionsAsync(id, ct);
            return result.IsSuccess
                ? Results.Ok(result.Value!.Select(d => new QuoteDecisionDto(
                    d.Id, d.ShareLinkId, d.DocumentId, d.DocumentSha256, d.Decision, d.SignerName, d.SignerEmail, d.SignerTitle, d.Reason, d.TermsStatement,
                    d.ClientAddressMasked, d.At)).ToList())
                : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(CrmModule.Permissions.QuotesRead);
    }

    private static IResult Invalid(string field, ServerMessage message) =>
        RecordProblems.ToProblem(new RecordError(RecordErrorCode.ValidationFailed, message, [new RecordFieldError(field, message)]));

    // ---- herkese açık uçlar

    private static async Task<IResult> ViewAsync(
        string tenant, PublicQuoteTokenRequest request, HttpContext http, IPublicTenantScopes scopes, CancellationToken ct)
    {
        if (Guard(http) is { } rejected)
        {
            return rejected;
        }

        if (await scopes.OpenAsync(tenant, CustomerIdentity, write: false, http.TraceIdentifier, ct) is not { } opened)
        {
            return Unknown();
        }

        await using var scope = opened;

        var result = await scope.ServiceProvider.GetRequiredService<IQuoteCustomerPortal>().ViewAsync(request.Token, ct);
        return result.IsSuccess ? Results.Ok(ToDto(result.Value!)) : Failure(result.Error, result.Message, result.Fields);
    }

    private static async Task<IResult> PdfAsync(
        string tenant, PublicQuoteTokenRequest request, HttpContext http, IPublicTenantScopes scopes, CancellationToken ct)
    {
        if (Guard(http) is { } rejected)
        {
            return rejected;
        }

        if (await scopes.OpenAsync(tenant, CustomerIdentity, write: false, http.TraceIdentifier, ct) is not { } opened)
        {
            return Unknown();
        }

        await using var scope = opened;

        var result = await scope.ServiceProvider.GetRequiredService<IQuoteCustomerPortal>().DocumentAsync(request.Token, ct);
        return result.IsSuccess
            ? Results.File(result.Value!.Content, result.Value.ContentType, result.Value.Info.FileName)
            : Failure(result.Error, result.Message, result.Fields);
    }

    private static async Task<IResult> DecisionAsync(
        string tenant, PublicQuoteDecisionRequest request, HttpContext http, IPublicTenantScopes scopes, CancellationToken ct)
    {
        if (Guard(http) is { } rejected)
        {
            return rejected;
        }

        var accept = string.Equals(request.Decision, "accept", StringComparison.OrdinalIgnoreCase);
        if (!accept && !string.Equals(request.Decision, "reject", StringComparison.OrdinalIgnoreCase))
        {
            return LocalizedProblems.ValidationProblem("decision", CrmMessages.Endpoint.DecisionInvalid);
        }

        if (await scopes.OpenAsync(tenant, CustomerIdentity, write: true, http.TraceIdentifier, ct) is not { } opened)
        {
            return Unknown();
        }

        await using var scope = opened;

        var decision = new QuotePortalDecision(
            request.Token, accept, request.SignerName, request.SignerEmail, request.SignerTitle, request.Reason, request.ConfirmTerms, request.DocumentSha256);
        var client = new QuoteClientInfo(http.Connection.RemoteIpAddress?.ToString(), http.Request.Headers.UserAgent.ToString());
        var result = await scope.ServiceProvider.GetRequiredService<IQuoteCustomerPortal>().DecideAsync(decision, client, ct);
        return result.IsSuccess ? Results.Ok(ToDto(result.Value!)) : Failure(result.Error, result.Message, result.Fields);
    }

    /// <summary>Gövde sınırı ve önbellek/yönlendirici/dizinleme yasakları; her herkese açık yanıtta uygulanır.</summary>
    private static IResult? Guard(HttpContext http)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
        http.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } sizeLimit)
        {
            sizeLimit.MaxRequestBodySize = MaxBodyBytes;
        }

        return http.Request.ContentLength > MaxBodyBytes ? LocalizedProblems.Problem(StatusCodes.Status413PayloadTooLarge, CrmMessages.Endpoint.BodyTooLarge) : null;
    }

    private static IResult Unknown() => LocalizedProblems.Problem(StatusCodes.Status404NotFound, CrmMessages.Endpoint.LinkInvalid);

    private static IResult Failure(QuotePortalError error, string? message, IReadOnlyDictionary<string, string>? fields) => error switch
    {
        QuotePortalError.Invalid => LocalizedProblems.ValidationProblem(
            (fields ?? new Dictionary<string, string>()).ToDictionary(f => f.Key, f => new ServerMessage[] { f.Value }),
            StatusCodes.Status400BadRequest, message is null ? null : (ServerMessage)message),
        QuotePortalError.Conflict => LocalizedProblems.Problem(StatusCodes.Status409Conflict, message is { } conflict ? (ServerMessage)conflict : CrmMessages.Endpoint.QuoteStateChanged),
        _ => Unknown(),
    };

    // ---- eşlemeler

    private static QuoteDocumentDto ToDto(QuoteDocumentInfo d) => new(d.Id, d.RevisionNo, d.FileName, d.SizeBytes, d.Sha256, d.TemplateVersion, d.CreatedAt);

    private static QuoteShareLinkDto ToDto(QuoteShareLinkInfo l, QuoteLinkDelivery? delivery = null) => new(
        l.Id, l.DocumentId, l.TokenHint, l.RecipientName, l.RecipientEmail, l.ExpiresAt, l.RevokedAt, l.RevokeReason, l.FirstViewedAt, l.CreatedAt, l.State,
        delivery?.Status ?? QuoteDeliveryStatus.NotSent, delivery?.Error, delivery?.ProviderAcceptedAt);

    /// <summary>
    /// Bağlantıların e-posta durumunu kuyruktan okur ve teklifin gönderim durumunu (e-postası olan en son bağlantının durumu) başlığa işler.
    /// Başlık yazımı başarısız olsa da liste dönebilir; durum bir sonraki okumada yeniden eşitlenir.
    /// </summary>
    private static async Task<IReadOnlyDictionary<Guid, QuoteLinkDelivery>> SyncDeliveryAsync(
        Guid quoteId, IReadOnlyList<QuoteShareLinkInfo> links, QuoteDelivery delivery, IQuoteSharing sharing, CancellationToken ct,
        (Guid LinkId, QuoteLinkDelivery? State)? known = null)
    {
        var states = (await delivery.GetAsync(links.Select(l => l.Id), ct)).ToDictionary(p => p.Key, p => p.Value);
        if (known is { State: { } state })
        {
            states[known.Value.LinkId] = state;
        }

        var overall = QuoteDelivery.Overall(links.Select(l => (l.CreatedAt, states.GetValueOrDefault(l.Id))));
        await sharing.SetDeliveryStatusAsync(quoteId, overall, $"Gönderim durumu: {QuoteDelivery.Label(overall)}", ct);
        return states;
    }

    /// <summary>Belge verisi ile herkese açık sözleşmenin alan adları aynıdır; JSON üzerinden eşlenir (test ile korunur).</summary>
    private static PublicQuoteView ToDto(QuotePortalView v)
    {
        var content = v.Snapshot is null
            ? null
            : JsonSerializer.Deserialize<PublicQuoteContent>(JsonSerializer.Serialize(v.Snapshot, JsonSerializerOptions.Web), JsonSerializerOptions.Web);
        return new PublicQuoteView(
            v.State, v.CanDecide, v.Message, v.QuoteNumber, v.RevisionNo, v.DocumentSha256, v.LinkExpiresAt, content, v.AcceptanceStatement,
            v.Decision is null ? null : new PublicQuoteDecisionInfo(v.Decision.Decision, v.Decision.SignerName, v.Decision.At), v.Language);
    }
}

/// <summary>
/// Teklif belgesini üretir: belge verisi → PDF (<see cref="QuotePdf"/>) → sabitleme. Satıcı bilgisi tenant ayarlarından (<see cref="ITenantSettingReader"/>),
/// firma adı ve kısa adı <see cref="ICurrentTenantInfo"/>'dan gelir (ADR-0046).
/// </summary>
internal sealed class QuoteDocumentService(IQuoteSharing sharing, IServiceProvider services, ICurrentTenantInfo tenant)
{
    public async Task<RecordResult<QuoteDocumentInfo>> EnsureAsync(Guid quoteId, CancellationToken cancellationToken)
    {
        var existing = await sharing.ListDocumentsAsync(quoteId, cancellationToken);
        if (!existing.IsSuccess)
        {
            return RecordResult<QuoteDocumentInfo>.Fail(existing.Error!);
        }

        if (existing.Value!.FirstOrDefault() is { } document)
        {
            return RecordResult<QuoteDocumentInfo>.Ok(document);
        }

        var snapshot = await sharing.BuildSnapshotAsync(quoteId, await SellerAsync(cancellationToken), cancellationToken);
        if (!snapshot.IsSuccess)
        {
            return RecordResult<QuoteDocumentInfo>.Fail(snapshot.Error!);
        }

        var pdf = QuotePdf.Render(snapshot.Value!, await sharing.CustomerTextsAsync(quoteId, cancellationToken));
        return await sharing.StoreDocumentAsync(quoteId, snapshot.Value!, pdf, QuotePdf.TemplateVersion, cancellationToken);
    }

    public async Task<string> TenantSlugAsync(CancellationToken cancellationToken) =>
        (await tenant.GetAsync(cancellationToken))?.Slug ?? string.Empty;

    public async Task<string> SellerNameAsync(CancellationToken cancellationToken)
    {
        var name = (await SellerAsync(cancellationToken)).Name;
        return name.Length > 100 ? name[..100] : name;
    }

    private async Task<QuoteSellerInfo> SellerAsync(CancellationToken cancellationToken)
    {
        var settings = services.GetRequiredService<ITenantSettingReader>();
        var name = (await settings.GetValueAsync(ProfileSettingKeys.DisplayName, cancellationToken)).Trim();
        if (name.Length == 0)
        {
            name = (await tenant.GetAsync(cancellationToken))?.Name ?? string.Empty;
        }

        var details = (await settings.GetValueAsync(CrmModule.SettingKeys.QuoteSellerDetails, cancellationToken)).Trim();
        var footer = (await settings.GetValueAsync(CrmModule.SettingKeys.QuoteFooterNote, cancellationToken)).Trim();
        return new QuoteSellerInfo(name, details.Length == 0 ? null : details, footer.Length == 0 ? null : footer);
    }
}
