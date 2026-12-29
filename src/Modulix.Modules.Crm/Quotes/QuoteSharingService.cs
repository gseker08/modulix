using System.Buffers.Text;
using System.Globalization;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Files;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Quotes;

/// <summary>Paylaşım belirteci üretimi ve özeti. Ham belirteç yalnızca oluşturulurken görünür; saklanan SHA-256 özetidir.</summary>
internal static class QuoteTokens
{
    public const int Bytes = 32;

    public static string New() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(Bytes));

    public static string Hash(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public static string HashBytes(byte[] content) => Convert.ToHexString(SHA256.HashData(content));

    /// <summary>Üretilebilecek bir belirteç biçimi mi? Biçimi bozuk istek veritabanına hiç gitmez.</summary>
    public static bool LooksValid(string? token) =>
        token is { Length: >= 40 and <= 64 } && token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}

internal static class QuoteSharingJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}

/// <summary>
/// Teklif belgesi ve paylaşım işlemleri. Belge, bağlantı ve karar teklif toplamının parçasıdır: yazma teklif güncellemesiyle aynı işlemde
/// (<see cref="QuoteWorkflowGate.Effect"/>) yapılır; böylece sürüm denetimi, audit ve tarihçe ortaktır. Görünürlük (izin ve veri kapsamı)
/// önce kayıt boru hattında doğrulanır; bulunamayan/kapsam dışı teklif 404 alır.
/// </summary>
internal sealed class QuoteSharing(
    IRecordPipeline pipeline, QuoteWorkflowGate gate, ICurrentAccess access, QuoteReader reader, TimeProvider time, IRecipientLanguage languages,
    IGeneratedModuleFiles files) : IQuoteSharing
{
    private const string Key = CrmModule.Entities.Quote;
    private const int MaxPdfBytes = 8 * 1024 * 1024;

    public async Task<LocalizedTexts> CustomerTextsAsync(Guid quoteId, CancellationToken cancellationToken)
    {
        if (await reader.QuoteAsync(quoteId, cancellationToken) is not { } quote)
        {
            return await languages.ForExternalAsync(cancellationToken);
        }

        var (personId, partyId) = await reader.RecipientAsync(quote, cancellationToken);
        return await languages.ForContactAsync(personId, partyId, cancellationToken);
    }
    private const int MaxLinkDays = 180;

    /// <summary>Belge üretimi paylaşım izniyle ya da sunum izniyle yapılır (sunum sırasında belge sunan kişi adına üretilir).</summary>
    private static readonly string[] DocumentPermissions = [CrmModule.Permissions.QuotesShare, CrmModule.Permissions.QuotesPresent];

    private static readonly string[] SharePermissions = [CrmModule.Permissions.QuotesShare];

    public async Task<RecordResult<QuoteDocumentSnapshot>> BuildSnapshotAsync(Guid quoteId, QuoteSellerInfo seller, CancellationToken cancellationToken)
    {
        var loaded = await LoadAsync<QuoteDocumentSnapshot>(quoteId, DocumentPermissions, cancellationToken);
        if (loaded.Error is { } error)
        {
            return error;
        }

        var quote = loaded.Quote!;
        if (quote.Status == QuoteStatus.Draft)
        {
            return Conflict<QuoteDocumentSnapshot>(CrmMessages.Sharing.DraftNoDocument);
        }

        var company = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.Company, quote.CompanyId), cancellationToken);
        var customerName = quote.CustomerNameSnapshot ?? (company.IsSuccess ? Text(company.Value!, "name") : null) ?? "—";
        string? contactName = null;
        string? contactEmail = null;
        if (quote.ContactId is { } contactId)
        {
            var contact = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.Contact, contactId), cancellationToken);
            if (contact.IsSuccess)
            {
                contactName = string.Join(' ', new[] { Text(contact.Value!, "firstName"), Text(contact.Value!, "lastName") }.Where(p => p is not null));
                contactEmail = Text(contact.Value!, "email");
            }
        }

        // Belgede görünen satırlar ek ücretin sunum seçimine göre kurulur (gizlenen/gruba dahil edilen ek ücret satır olarak görünmez); vergi grupları ise
        // teklifin TÜM dahil satırlarından hesaplanır, bu yüzden görünmeyen ek ücretin vergisi de toplamda yer alır.
        var allLines = await reader.LinesAsync(quoteId, cancellationToken);
        var propertyValues = (await reader.PropertyValuesAsync(quoteId, cancellationToken)).ToLookup(v => v.QuoteLineId);
        var composed = QuoteDocumentComposer.Compose(allLines, propertyValues);
        var lines = composed.Lines.ToList();
        var taxGroups = allLines.Where(l => l.Included).GroupBy(l => l.TaxRatePercent).OrderBy(g => g.Key)
            .Select(g => new QuoteSnapshotTax(g.Key, g.Sum(l => l.Net), g.Sum(l => l.Tax))).ToList();

        return RecordResult<QuoteDocumentSnapshot>.Ok(new QuoteDocumentSnapshot(
            1, quote.QuoteNumber, quote.RevisionNo, quote.Title, quote.Description, quote.IssueDate, quote.ValidUntil, quote.PresentedAt ?? time.GetUtcNow(),
            quote.Currency, quote.PriceIncludesTax, customerName, company.IsSuccess ? Text(company.Value!, "taxNumber") : null,
            company.IsSuccess ? Text(company.Value!, "city") : null, contactName is { Length: > 0 } ? contactName : null, contactEmail, seller, lines, taxGroups,
            quote.ListTotal, quote.DiscountTotal, quote.NetTotal, quote.TaxTotal, quote.GrossTotal, quote.OptionalNet,
            quote.PaymentTerms, quote.DeliveryTerms, quote.CommercialTerms, composed.GroupSubtotals.Count > 0 ? composed.GroupSubtotals : null,
            composed.IncludesUnlistedCharges,
            // Gösterge (bilgi) tutarı: teklif toplamı değişmez; kur ve tutar belgeyle birlikte sabitlenir, PDF ve müşteri sayfası aynı tutarı gösterir.
            quote.ReportingCurrency, quote.ExchangeRate, quote.ExchangeRateDate,
            quote.ReportingCurrency is not null && quote.ExchangeRate is { } reportingRate ? decimal.Round(quote.GrossTotal * reportingRate, 2, MidpointRounding.AwayFromZero) : null,
            QuoteDocumentComposer.Periods(allLines),
            // Müşteri çıktısında yalnız tutar vardır; politika adı ve oranı belge verisine girmez.
            quote.PolicyDiscountTotal));
    }

    public async Task<RecordResult<QuoteDocumentInfo>> StoreDocumentAsync(
        Guid quoteId, QuoteDocumentSnapshot snapshot, byte[] pdf, int templateVersion, CancellationToken cancellationToken)
    {
        var loaded = await LoadAsync<QuoteDocumentInfo>(quoteId, DocumentPermissions, cancellationToken);
        if (loaded.Error is { } error)
        {
            return error;
        }

        var quote = loaded.Quote!;
        if (quote.Status == QuoteStatus.Draft)
        {
            return Conflict<QuoteDocumentInfo>(CrmMessages.Sharing.DraftNoDocument);
        }

        // Revizyon başına tek belge: varsa mevcut belge döner, hiçbir şey değiştirilmez.
        if ((await reader.DocumentsAsync(quoteId, cancellationToken)).FirstOrDefault() is { } existing)
        {
            return RecordResult<QuoteDocumentInfo>.Ok(existing.ToInfo());
        }

        if (pdf.Length == 0 || pdf.Length > MaxPdfBytes || !pdf.AsSpan().StartsWith("%PDF-"u8))
        {
            return RecordResult<QuoteDocumentInfo>.Fail(RecordErrorCode.ValidationFailed, CrmMessages.Quote.InvalidPdf);
        }

        var document = new QuoteDocument
        {
            QuoteId = quoteId,
            RevisionNo = quote.RevisionNo,
            FileName = $"{quote.QuoteNumber}-V{quote.RevisionNo}.pdf",
            ContentType = "application/pdf",
            SizeBytes = pdf.Length,
            Sha256 = QuoteTokens.HashBytes(pdf),
            TemplateVersion = templateVersion,
            Snapshot = JsonSerializer.Serialize(snapshot, QuoteSharingJson.Options),
        };

        RecordResult<RecordData> result;
        try
        {
            result = await Mutate(loaded.Record!, DocumentPermissions, "DocumentGenerated", $"Belge özeti {document.Sha256[..12]}",
                async (context, _, ct) =>
                {
                    // PDF ortak depoya yazılır; dosyanın üst verisi belge satırıyla aynı işlemde kesinleşir (işlem geri alınırsa içerik yetim kalır ve temizlenir).
                    var stored = await files.AddGeneratedAsync(new RecordRef(Key, quoteId), document.FileName, document.ContentType, pdf, ct);
                    document.FileId = stored.Id;
                    document.CreatedBy = context.CurrentUserId;
                    context.Data.Set<QuoteDocument>().Add(document);
                }, cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Aynı revizyon için eşzamanlı ikinci üretim benzersiz indekste elenir.
            return Conflict<QuoteDocumentInfo>(CrmMessages.Sharing.DocumentRace);
        }

        return result.IsSuccess
            ? RecordResult<QuoteDocumentInfo>.Ok(new QuoteDocumentInfo(document.Id, document.RevisionNo, document.FileName, document.SizeBytes, document.Sha256, document.TemplateVersion, document.CreatedAt))
            : Failed<QuoteDocumentInfo>(result);
    }

    public async Task<RecordResult<IReadOnlyList<QuoteDocumentInfo>>> ListDocumentsAsync(Guid quoteId, CancellationToken cancellationToken)
    {
        var loaded = await LoadAsync<IReadOnlyList<QuoteDocumentInfo>>(quoteId, null, cancellationToken);
        return loaded.Error ?? RecordResult<IReadOnlyList<QuoteDocumentInfo>>.Ok([.. (await reader.DocumentsAsync(quoteId, cancellationToken)).Select(d => d.ToInfo())]);
    }

    public async Task<RecordResult<QuoteDocumentFile>> GetDocumentAsync(Guid quoteId, Guid documentId, CancellationToken cancellationToken)
    {
        var loaded = await LoadAsync<QuoteDocumentFile>(quoteId, null, cancellationToken);
        if (loaded.Error is { } error)
        {
            return error;
        }

        if (await reader.DocumentMetaAsync(documentId, cancellationToken) is not { } meta || meta.QuoteId != quoteId
            || await reader.DocumentContentAsync(documentId, cancellationToken) is not { } content)
        {
            return RecordResult<QuoteDocumentFile>.Fail(RecordErrorCode.NotFound, CrmMessages.Quote.DocumentNotFound);
        }

        return RecordResult<QuoteDocumentFile>.Ok(new QuoteDocumentFile(meta.ToInfo(), meta.ContentType, content));
    }

    public async Task<RecordResult<QuoteShareLinkCreated>> CreateLinkAsync(Guid quoteId, QuoteShareRequest request, CancellationToken cancellationToken)
    {
        var loaded = await LoadAsync<QuoteShareLinkCreated>(quoteId, SharePermissions, cancellationToken);
        if (loaded.Error is { } error)
        {
            return error;
        }

        var quote = loaded.Quote!;
        var now = time.GetUtcNow();
        var rule = QuoteRules.Can(QuoteAction.Share, quote.Status, quote.ApprovalStatus, quote.ValidUntil, now, true);
        if (!rule.Allowed)
        {
            return Conflict<QuoteShareLinkCreated>(rule.Message ?? CrmMessages.Quote.ShareNotAllowed);
        }

        var errors = new List<RecordFieldError>();
        var name = Clean(request.RecipientName);
        var email = Clean(request.RecipientEmail);
        if (name is { Length: > QuoteShareLink.NameMaxLength })
        {
            errors.Add(new RecordFieldError("recipientName", CrmMessages.Quote.RecipientNameTooLong));
        }

        if (email is not null && !IsEmail(email))
        {
            errors.Add(new RecordFieldError("recipientEmail", ServerMessages.Validation.Email));
        }

        if (request.ValidDays is { } requested and (< 1 or > MaxLinkDays))
        {
            errors.Add(new RecordFieldError("validDays", CrmMessages.Quote.LinkDays(MaxLinkDays)));
        }

        var documents = await reader.DocumentsAsync(quoteId, cancellationToken);
        var document = request.DocumentId is { } wanted ? documents.FirstOrDefault(d => d.Id == wanted) : documents.FirstOrDefault();
        if (document is null)
        {
            errors.Add(new RecordFieldError("documentId", CrmMessages.Quote.LinkNeedsDocument));
        }

        if (errors.Count > 0)
        {
            return RecordResult<QuoteShareLinkCreated>.Fail(
                RecordErrorCode.ValidationFailed, new ServerMessage(errors[0].Message, errors[0].MessageKey, [.. errors[0].MessageArgs ?? []]), errors);
        }

        // Varsayılan süre: teklif geçerlilik bitişinden bir hafta sonrası (kapanış sayfasını görebilsin), yoksa 30 gün.
        var days = request.ValidDays
            ?? (quote.ValidUntil is { } until ? Math.Clamp((int)Math.Ceiling((until - now).TotalDays) + 7, 1, MaxLinkDays) : 30);
        var token = QuoteTokens.New();
        var link = new QuoteShareLink
        {
            QuoteId = quoteId,
            DocumentId = document!.Id,
            TokenHash = QuoteTokens.Hash(token),
            TokenHint = token[^4..],
            RecipientName = name,
            RecipientEmail = email,
            ExpiresAt = now.AddDays(days),
        };

        string?[] note =
        [
            name is null ? null : $"Alıcı: {name}",
            request.TemplateId is { } templateId ? $"Şablon: {templateId}, dil: {request.TemplateLanguage}" : null,
        ];
        var reason = string.Join(" · ", note.OfType<string>());
        var result = await Mutate(loaded.Record!, SharePermissions, "ShareLinkCreated", reason.Length == 0 ? null : reason,
            (context, _, _) =>
            {
                link.CreatedBy = context.CurrentUserId;
                context.Data.Set<QuoteShareLink>().Add(link);
                return Task.CompletedTask;
            }, cancellationToken);
        return result.IsSuccess
            ? RecordResult<QuoteShareLinkCreated>.Ok(new QuoteShareLinkCreated(ToInfo(link, now), token))
            : Failed<QuoteShareLinkCreated>(result);
    }

    public async Task<RecordResult<IReadOnlyList<QuoteShareLinkInfo>>> ListLinksAsync(Guid quoteId, CancellationToken cancellationToken)
    {
        var loaded = await LoadAsync<IReadOnlyList<QuoteShareLinkInfo>>(quoteId, SharePermissions, cancellationToken);
        if (loaded.Error is { } error)
        {
            return error;
        }

        var now = time.GetUtcNow();
        return RecordResult<IReadOnlyList<QuoteShareLinkInfo>>.Ok([.. (await reader.LinksAsync(quoteId, cancellationToken)).Select(l => ToInfo(l, now))]);
    }

    public async Task<RecordResult<QuoteShareLinkInfo>> RevokeLinkAsync(Guid quoteId, Guid linkId, string reason, CancellationToken cancellationToken)
    {
        var loaded = await LoadAsync<QuoteShareLinkInfo>(quoteId, SharePermissions, cancellationToken);
        if (loaded.Error is { } error)
        {
            return error;
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            return RecordResult<QuoteShareLinkInfo>.Fail(RecordErrorCode.ValidationFailed, CrmMessages.Quote.RevokeReasonRequired, [new RecordFieldError("reason", CrmMessages.Quote.RevokeReasonRequired)]);
        }

        var link = (await reader.LinksAsync(quoteId, cancellationToken)).FirstOrDefault(l => l.Id == linkId);
        if (link is null)
        {
            return RecordResult<QuoteShareLinkInfo>.Fail(RecordErrorCode.NotFound, CrmMessages.Quote.LinkNotFound);
        }

        if (link.RevokedAt is not null)
        {
            return Conflict<QuoteShareLinkInfo>(CrmMessages.Sharing.LinkRevoked);
        }

        var now = time.GetUtcNow();
        var text = reason.Trim().Length > Quote.ReasonMaxLength ? reason.Trim()[..Quote.ReasonMaxLength] : reason.Trim();
        QuoteShareLink? changed = null;
        var result = await Mutate(loaded.Record!, SharePermissions, "ShareLinkRevoked", text,
            async (context, _, ct) =>
            {
                changed = await context.Data.Set<QuoteShareLink>().SingleAsync(l => l.Id == linkId, ct);
                changed.RevokedAt = now;
                changed.RevokedBy = context.CurrentUserId;
                changed.RevokeReason = text;
                changed.Touch();
            }, cancellationToken);
        return result.IsSuccess && changed is not null ? RecordResult<QuoteShareLinkInfo>.Ok(ToInfo(changed, now)) : Failed<QuoteShareLinkInfo>(result);
    }

    public async Task<RecordResult<IReadOnlyList<QuoteDecisionInfo>>> DecisionsAsync(Guid quoteId, CancellationToken cancellationToken)
    {
        var loaded = await LoadAsync<IReadOnlyList<QuoteDecisionInfo>>(quoteId, null, cancellationToken);
        if (loaded.Error is { } error)
        {
            return error;
        }

        return RecordResult<IReadOnlyList<QuoteDecisionInfo>>.Ok([.. (await reader.DecisionsAsync(quoteId, cancellationToken)).Select(d => new QuoteDecisionInfo(
            d.Id, d.ShareLinkId, d.DocumentId, d.DocumentSha256, d.Decision, d.SignerName, d.SignerEmail, d.SignerTitle, d.Reason, d.TermsStatement,
            d.ClientAddressMasked, d.CreatedAt))]);
    }

    public async Task<RecordResult<string>> SetDeliveryStatusAsync(Guid quoteId, string status, string? note, CancellationToken cancellationToken)
    {
        var loaded = await LoadAsync<string>(quoteId, SharePermissions, cancellationToken);
        if (loaded.Error is { } error)
        {
            return error;
        }

        if (!QuoteDeliveryStatus.All.Contains(status))
        {
            return RecordResult<string>.Fail(RecordErrorCode.ValidationFailed, CrmMessages.Quote.InvalidDeliveryStatus, [new RecordFieldError("deliveryStatus", CrmMessages.Quote.InvalidDeliveryStatus)]);
        }

        if (loaded.Quote!.DeliveryStatus == status)
        {
            return RecordResult<string>.Ok(status);
        }

        var result = await Mutate(loaded.Record!, SharePermissions, "DeliveryUpdated", note is null ? null : (note.Length > Quote.ReasonMaxLength ? note[..Quote.ReasonMaxLength] : note),
            (_, _, _) => Task.CompletedTask, cancellationToken, new JsonObject { ["deliveryStatus"] = status });
        return result.IsSuccess ? RecordResult<string>.Ok(status) : Failed<string>(result);
    }

    // ---- yardımcılar

    private readonly record struct Loaded<T>(RecordData? Record, Quote? Quote, RecordResult<T>? Error);

    /// <summary>Teklifi boru hattından okur (izin + veri kapsamı), sonra eylem iznini denetler: kapsam dışı 404, izinsiz 403.</summary>
    private async Task<Loaded<T>> LoadAsync<T>(Guid quoteId, IReadOnlyList<string>? anyOf, CancellationToken cancellationToken)
    {
        var record = await pipeline.GetAsync(new RecordRef(Key, quoteId), cancellationToken);
        if (!record.IsSuccess)
        {
            return new Loaded<T>(null, null, RecordResult<T>.Fail(record.Error!));
        }

        if (anyOf is not null && !(await access.GetPermissionsAsync(cancellationToken)).Overlaps(anyOf))
        {
            return new Loaded<T>(null, null, RecordResult<T>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.Access.PermissionRequired(anyOf[0])));
        }

        var quote = await reader.QuoteAsync(quoteId, cancellationToken);
        return quote is null
            ? new Loaded<T>(null, null, RecordResult<T>.Fail(RecordErrorCode.NotFound, CrmMessages.Quote.NotFound))
            : new Loaded<T>(record.Value, quote, null);
    }

    /// <summary>Teklif değerlerine dokunmayan güncelleme: ek yazma, tarihçe satırı ve audit teklifin işleminde birlikte kaydedilir.</summary>
    private async Task<RecordResult<RecordData>> Mutate(
        RecordData record, IReadOnlyList<string> permissions, string eventKind, string? reason, Func<CrmStoreContext, Quote, CancellationToken, Task> effect,
        CancellationToken cancellationToken, JsonObject? values = null)
    {
        using (gate.Open(permissions, eventKind, reason, effect))
        {
            return await pipeline.UpdateAsync(
                new RecordCommand(Key, record.Id, values ?? new JsonObject(), record.Version) { Reason = $"quote.{eventKind}" }, cancellationToken);
        }
    }

    private static QuoteShareLinkInfo ToInfo(QuoteShareLink link, DateTimeOffset now) => new(
        link.Id, link.DocumentId, link.TokenHint, link.RecipientName, link.RecipientEmail, link.ExpiresAt, link.RevokedAt, link.RevokeReason,
        link.FirstViewedAt, link.CreatedAt, link.RevokedAt is not null ? "Revoked" : link.ExpiresAt <= now ? "Expired" : "Active");

    private static RecordResult<T> Conflict<T>(ServerMessage message) =>
        RecordResult<T>.Fail(RecordErrorCode.Conflict, message, [new RecordFieldError("status", message)]);

    private static RecordResult<T> Failed<T>(RecordResult<RecordData> result) =>
        RecordResult<T>.Fail(result.Error!);

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static bool IsEmail(string text) =>
        text.Length <= QuoteShareLink.EmailMaxLength && MailAddress.TryCreate(text, out var address) && address.Address == text && text.Contains('.');

    private static string? Text(RecordData record, string name) =>
        record.Values[name] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text : null;
}

/// <summary>
/// Müşteri portalı (oturumsuz). Kimlik doğrulama bağlantı belirtecine sahip olmaktır; istek sistem kimliğiyle ("crm.quote-customer")
/// çalışır ve yalnızca belirtecin bağlı olduğu belgeyi/teklifi görür. Müşteriye giden her şey belgenin sabitlenmiş verisinden gelir
/// (maliyet, iç not ve canlı katalog verisi sızmaz). Kararlar teklif geçişiyle aynı işlemde ve sürüm denetimiyle yazılır: eşzamanlı
/// kabul/ret/iptal yarışında yalnızca biri kazanır.
/// </summary>
internal sealed class QuoteCustomerPortal(
    IRecordPipeline pipeline, QuoteWorkflowGate gate, QuoteReader reader, TimeProvider time, Modulix.Core.Contracts.Events.IBusinessEventPublisher events,
    IRecipientLanguage languages) : IQuoteCustomerPortal
{
    private const string Key = CrmModule.Entities.Quote;

    // Bağlantı çözülemeyince alıcı bilinmez: tenant varsayılan dili (ADR-0034 §6).
    private async Task<string> UnknownAsync(CancellationToken cancellationToken) =>
        (await languages.ForExternalAsync(cancellationToken)).Get("crm.portal.unknown");

    public async Task<QuotePortalResult<QuotePortalView>> ViewAsync(string token, CancellationToken cancellationToken)
    {
        if (await ResolveAsync(token, cancellationToken) is not { } context)
        {
            return QuotePortalResult<QuotePortalView>.Fail(QuotePortalError.NotFound, await UnknownAsync(cancellationToken));
        }

        var view = await BuildViewAsync(context, cancellationToken);
        if (view.Snapshot is not null && context.Link.FirstViewedAt is null && context.Link.RevokedAt is null && context.Link.ExpiresAt > time.GetUtcNow())
        {
            await MarkViewedAsync(context, cancellationToken);
        }

        return QuotePortalResult<QuotePortalView>.Ok(view);
    }

    public async Task<QuotePortalResult<QuoteDocumentFile>> DocumentAsync(string token, CancellationToken cancellationToken)
    {
        if (await ResolveAsync(token, cancellationToken) is not { } context)
        {
            return QuotePortalResult<QuoteDocumentFile>.Fail(QuotePortalError.NotFound, await UnknownAsync(cancellationToken));
        }

        var view = await BuildViewAsync(context, cancellationToken);
        if (view.Snapshot is null || await reader.DocumentContentAsync(context.Document.Id, cancellationToken) is not { } content)
        {
            return QuotePortalResult<QuoteDocumentFile>.Fail(QuotePortalError.Conflict, view.Message ?? context.Texts.Get("crm.portal.document-unavailable"));
        }

        return QuotePortalResult<QuoteDocumentFile>.Ok(new QuoteDocumentFile(context.Document.ToInfo(), context.Document.ContentType, content));
    }

    public async Task<QuotePortalResult<QuotePortalView>> DecideAsync(QuotePortalDecision request, QuoteClientInfo client, CancellationToken cancellationToken)
    {
        if (await ResolveAsync(request.Token, cancellationToken) is not { } context)
        {
            return QuotePortalResult<QuotePortalView>.Fail(QuotePortalError.NotFound, await UnknownAsync(cancellationToken));
        }

        var texts = context.Texts;
        var view = await BuildViewAsync(context, cancellationToken);
        if (!view.CanDecide)
        {
            return QuotePortalResult<QuotePortalView>.Fail(QuotePortalError.Conflict, view.Message ?? texts.Get("crm.portal.cannot-decide"));
        }

        var fields = new Dictionary<string, string>();
        var name = request.SignerName?.Trim();
        var email = string.IsNullOrWhiteSpace(request.SignerEmail) ? null : request.SignerEmail.Trim();
        var title = string.IsNullOrWhiteSpace(request.SignerTitle) ? null : request.SignerTitle.Trim();
        var reason = string.IsNullOrWhiteSpace(request.Reason) ? null : request.Reason.Trim();
        if (string.IsNullOrEmpty(name) || name.Length < 2)
        {
            fields["signerName"] = texts.Get("crm.portal.signer-name-required");
        }
        else if (name.Length > QuoteDecision.NameMaxLength)
        {
            fields["signerName"] = texts.Get("crm.portal.signer-name-too-long");
        }

        if (email is not null && (email.Length > QuoteShareLink.EmailMaxLength || !MailAddress.TryCreate(email, out var parsed) || parsed.Address != email || !email.Contains('.')))
        {
            fields["signerEmail"] = texts.Get("crm.portal.email-invalid");
        }

        if (title is { Length: > QuoteDecision.NameMaxLength })
        {
            fields["signerTitle"] = texts.Get("crm.portal.title-too-long");
        }

        if (reason is { Length: > Quote.ReasonMaxLength })
        {
            fields["reason"] = texts.Get("crm.portal.reason-too-long", Quote.ReasonMaxLength);
        }

        if (request.Accept && !request.ConfirmTerms)
        {
            fields["confirmTerms"] = texts.Get("crm.portal.confirm-terms");
        }

        if (!request.Accept && reason is null)
        {
            fields["reason"] = texts.Get("crm.portal.reason-required");
        }

        // Müşteri gördüğü belgeye karar verir: sayfa eskidiyse (yeni belge/revizyon) karar reddedilir.
        if (!string.Equals(request.DocumentSha256, context.Document.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            fields["documentSha256"] = texts.Get("crm.portal.document-changed");
        }

        if (fields.Count > 0)
        {
            return QuotePortalResult<QuotePortalView>.Fail(QuotePortalError.Invalid, texts.Get("crm.portal.fix-fields"), fields);
        }

        var now = time.GetUtcNow();
        var action = request.Accept ? QuoteAction.Accept : QuoteAction.Reject;
        var rule = QuoteRules.Can(action, context.Quote.Status, context.Quote.ApprovalStatus, context.Quote.ValidUntil, now, true);
        if (!rule.Allowed)
        {
            return QuotePortalResult<QuotePortalView>.Fail(QuotePortalError.Conflict, rule.Message is { } denied
                ? denied.Key is { } key ? texts.Get(key, [.. denied.Args]) : denied.Text
                : texts.Get("crm.portal.cannot-decide"));
        }

        var decision = new QuoteDecision
        {
            QuoteId = context.Quote.Id,
            ShareLinkId = context.Link.Id,
            DocumentId = context.Document.Id,
            DocumentSha256 = context.Document.Sha256,
            Decision = request.Accept ? "Accepted" : "Rejected",
            SignerName = name!,
            SignerEmail = email,
            SignerTitle = title,
            Reason = reason,
            TermsStatement = request.Accept ? view.AcceptanceStatement : null,
            ClientAddressMasked = MaskAddress(client.Address),
            UserAgent = client.UserAgent is { Length: > 0 } agent ? (agent.Length > QuoteDecision.AgentMaxLength ? agent[..QuoteDecision.AgentMaxLength] : agent) : null,
        };

        var values = new JsonObject
        {
            ["status"] = request.Accept ? QuoteStatus.Accepted : QuoteStatus.Rejected,
            ["decidedAt"] = now.ToString("O", CultureInfo.InvariantCulture),
            ["statusReason"] = Truncate(request.Accept ? $"Müşteri kabul etti: {name}" : $"Müşteri reddetti: {reason}", Quote.ReasonMaxLength),
        };
        var kind = request.Accept ? "CustomerAccepted" : "CustomerRejected";
        RecordResult<RecordData> result;
        using (gate.Open([CrmModule.Permissions.QuotesRecordDecision], kind, Truncate($"{name}{(reason is null ? string.Empty : $": {reason}")}", Quote.ReasonMaxLength),
            (context2, _, _) =>
            {
                context2.Data.Set<QuoteDecision>().Add(decision);
                return Task.CompletedTask;
            }))
        {
            var command = new RecordCommand(Key, context.Quote.Id, values, context.Quote.Version) { Reason = $"quote.{kind}" };
            result = request.Accept
                // Müşterinin kabulü de iş olayını (ADR-0039) durum ve karar kaydıyla aynı işlemde yazar.
                ? await pipeline.RunAtomicAsync(async ct =>
                {
                    var updated = await pipeline.UpdateAsync(command, ct);
                    if (updated.IsSuccess)
                    {
                        await QuoteAcceptedEvent.PublishAsync(events, updated.Value!, QuoteAcceptedEvent.Portal, ct);
                    }

                    return updated;
                }, cancellationToken)
                : await pipeline.UpdateAsync(command, cancellationToken);
        }

        if (!result.IsSuccess)
        {
            // Sürüm çakışması: başka bir karar/iptal/revizyon yarışı kazanmıştır; müşteriye güncel durum söylenir.
            var latest = await ResolveAsync(request.Token, cancellationToken);
            var message = latest is null ? texts.Get("crm.portal.state-changed") : (await BuildViewAsync(latest, cancellationToken)).Message ?? texts.Get("crm.portal.state-changed-refresh");
            return QuotePortalResult<QuotePortalView>.Fail(QuotePortalError.Conflict, result.Error!.Code == RecordErrorCode.Conflict ? message : result.Error.Message);
        }

        var refreshed = await ResolveAsync(request.Token, cancellationToken);
        return QuotePortalResult<QuotePortalView>.Ok(await BuildViewAsync(refreshed!, cancellationToken));
    }

    // ---- yardımcılar

    /// <summary>Çözülmüş bağlantı; <see cref="Texts"/> müşterinin dilidir (teklifin kişisi → firması → tenant varsayılanı).</summary>
    private sealed record Context(QuoteShareLink Link, QuoteDocumentMeta Document, Quote Quote, LocalizedTexts Texts);

    private async Task<Context?> ResolveAsync(string token, CancellationToken cancellationToken)
    {
        if (!QuoteTokens.LooksValid(token))
        {
            return null;
        }

        if (await reader.LinkByHashAsync(QuoteTokens.Hash(token), cancellationToken) is not { } link
            || await reader.DocumentMetaAsync(link.DocumentId, cancellationToken) is not { } document
            || await reader.QuoteAsync(link.QuoteId, cancellationToken) is not { } quote)
        {
            return null;
        }

        var (personId, partyId) = await reader.RecipientAsync(quote, cancellationToken);
        return new Context(link, document, quote, await languages.ForContactAsync(personId, partyId, cancellationToken));
    }

    private async Task<QuotePortalView> BuildViewAsync(Context context, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var quote = context.Quote;
        var document = context.Document;
        var texts = context.Texts;
        QuoteDocumentSnapshot? Snapshot() => JsonSerializer.Deserialize<QuoteDocumentSnapshot>(document.Snapshot, QuoteSharingJson.Options);

        QuotePortalView Closed(string state, string message, QuoteDocumentSnapshot? snapshot = null, QuotePortalDecisionInfo? decision = null) =>
            new(state, false, message, quote.QuoteNumber, document.RevisionNo, document.Sha256, context.Link.ExpiresAt, snapshot, null, decision, texts.Language);

        if (context.Link.RevokedAt is not null)
        {
            return Closed("link-revoked", texts.Get("crm.portal.link-revoked"));
        }

        if (context.Link.ExpiresAt <= now)
        {
            return Closed("link-expired", texts.Get("crm.portal.link-expired"));
        }

        // Bağlantı başka bir revizyonun belgesine aitse (ya da teklif artık o sürümde değilse) içerik gösterilmez.
        switch (quote.Status)
        {
            case QuoteStatus.Superseded:
                return Closed("superseded", texts.Get("crm.portal.superseded"));
            case QuoteStatus.Cancelled:
                return Closed("cancelled", texts.Get("crm.portal.cancelled"));
            case QuoteStatus.Draft:
                return Closed("cancelled", texts.Get("crm.portal.not-open"));
        }

        var snapshot = Snapshot();
        if (quote.Status is QuoteStatus.Accepted or QuoteStatus.Rejected)
        {
            var last = await reader.LastDecisionAsync(quote.Id, cancellationToken);
            var info = last is null ? null : new QuotePortalDecisionInfo(last.Decision, last.SignerName, last.CreatedAt);
            return Closed(quote.Status == QuoteStatus.Accepted ? "accepted" : "rejected",
                texts.Get(quote.Status == QuoteStatus.Accepted ? "crm.portal.accepted" : "crm.portal.rejected"), snapshot, info);
        }

        if (quote.Status == QuoteStatus.Expired || (quote.ValidUntil is { } until && until <= now))
        {
            return Closed("expired", texts.Get("crm.portal.expired"), snapshot);
        }

        // Kabul beyanı müşterinin dilindedir ve karar kaydına bu dilde yazılır (ADR-0034 §6).
        var statement = texts.Get("crm.portal.statement", snapshot?.CustomerName ?? texts.Get("crm.portal.company"), quote.QuoteNumber, quote.RevisionNo, document.Sha256[..12]);
        return new QuotePortalView("open", true, null, quote.QuoteNumber, document.RevisionNo, document.Sha256, context.Link.ExpiresAt, snapshot, statement, null, texts.Language);
    }

    /// <summary>İlk görüntülemeyi bağlantıya işler. Görüntüleme hatası müşteri sayfasını asla bozmaz.</summary>
    private async Task MarkViewedAsync(Context context, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        try
        {
            using (gate.Open([CrmModule.Permissions.QuotesRead], "CustomerViewed", null, async (store, _, ct) =>
            {
                var link = await store.Data.Set<QuoteShareLink>().SingleAsync(l => l.Id == context.Link.Id, ct);
                if (link.FirstViewedAt is null)
                {
                    link.FirstViewedAt = now;
                    link.Touch();
                }
            }))
            {
                await pipeline.UpdateAsync(
                    new RecordCommand(Key, context.Quote.Id, new JsonObject(), context.Quote.Version) { Reason = "quote.CustomerViewed" }, cancellationToken);
            }
        }
        catch (DbUpdateException)
        {
            // Eşzamanlı ilk görüntüleme ya da yarış; kayıp yalnızca bir istatistiktir.
        }
    }

    private static string? MaskAddress(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return null;
        }

        var text = address.Trim();
        if (text.Contains(':'))
        {
            var groups = text.Split(':', StringSplitOptions.RemoveEmptyEntries);
            return string.Join(':', groups.Take(3)) + "::x";
        }

        var parts = text.Split('.');
        return parts.Length == 4 ? $"{parts[0]}.{parts[1]}.{parts[2]}.x" : null;
    }

    private static string Truncate(string text, int max) => text.Length > max ? text[..max] : text;
}

/// <summary>"crm.quote-customer" kimliğinin izin çapası (herkese açık müşteri sayfası sistem adına çalışır); olay işlemez.</summary>
internal sealed class QuoteCustomerAnchor : Modulix.Core.Contracts.Events.IEventSubscriber
{
    public Task HandleAsync(Modulix.Core.Contracts.Events.EventEnvelope envelope, CancellationToken cancellationToken) => Task.CompletedTask;
}
