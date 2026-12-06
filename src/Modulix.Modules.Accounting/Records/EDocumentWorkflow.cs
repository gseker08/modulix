using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Accounting.Domain;
using Modulix.Modules.Accounting.Records;
using Modulix.Shared.Accounting;

namespace Modulix.Modules.Accounting.EDocuments;

/// <summary>İndirilecek UBL-TR içeriği.</summary>
public sealed record EDocumentXml(string Number, string Xml);

/// <summary>
/// e-belge iş akışı (dilim 7, ADR-0065): önizleme, gönderim (kuyruğa alma), yeniden deneme ve iptal/geri çekme. Tek yazma yolu kayıt boru
/// hattıdır: izin, şirket, bölüm, audit, olay ve sürüm denetimi (409) orada uygulanır. Gönderim belgeyi kuyruğa alır; sağlayıcıya iletimi
/// <see cref="EDocumentSendJob"/> yapar. Numara şirket kilidi altında, belgeyle aynı işlemde alınır (hata numarayı harcamaz, seri boşluksuz kalır).
/// </summary>
public interface IEDocumentWorkflow
{
    Task<RecordResult<EDocumentPreviewDto>> PreviewAsync(SendEDocumentRequest request, CancellationToken cancellationToken);

    Task<RecordResult<RecordData>> SendAsync(SendEDocumentRequest request, CancellationToken cancellationToken);

    Task<RecordResult<RecordData>> RetryAsync(Guid id, long version, CancellationToken cancellationToken);

    Task<RecordResult<RecordData>> CancelAsync(Guid id, long version, string? reason, CancellationToken cancellationToken);

    Task<RecordResult<EDocumentXml>> GetXmlAsync(Guid id, CancellationToken cancellationToken);
}

internal sealed class EDocumentWorkflow(
    IRecordPipeline pipeline, IModuleData data, ICurrentAccess access, IFeatureAccess features, ITenantContextAccessor tenant, ITransactionLock locks,
    IEDocumentProviders providers, EDocumentGate creation, InvoiceWorkflowGate gate) : IEDocumentWorkflow
{
    private sealed record Plan(Invoice Invoice, EDocumentProfile? Profile, IEDocumentProvider? Provider, TaxpayerLookup? Lookup, IReadOnlyList<RecordFieldError> Problems);

    public async Task<RecordResult<EDocumentPreviewDto>> PreviewAsync(SendEDocumentRequest request, CancellationToken cancellationToken)
    {
        RecordResult<Plan> planned = await PlanAsync(request, cancellationToken);
        if (!planned.IsSuccess)
        {
            return RecordResult<EDocumentPreviewDto>.Fail(planned.Error!);
        }

        Plan plan = planned.Value!;
        string? kind = plan.Profile is not null && plan.Lookup is not null ? EDocumentRules.KindFor(plan.Profile.EInvoiceEnabled, plan.Lookup.IsEInvoiceUser) : null;
        string? scenario = kind == EDocument.Kinds.EInvoice ? request.Scenario ?? plan.Profile!.DefaultScenario : null;
        return RecordResult<EDocumentPreviewDto>.Ok(new EDocumentPreviewDto(
            plan.Invoice.Id, kind, scenario, plan.Invoice.AccountName, plan.Invoice.TaxNumber, kind == EDocument.Kinds.EInvoice ? plan.Lookup!.Alias : null,
            plan.Provider?.Name, plan.Provider?.DisplayName, plan.Provider?.IsSimulation ?? false, [.. plan.Problems.Select(p => p.Message)]));
    }

    public async Task<RecordResult<RecordData>> SendAsync(SendEDocumentRequest request, CancellationToken cancellationToken)
    {
        RecordResult<Plan> planned = await PlanAsync(request, cancellationToken);
        if (!planned.IsSuccess)
        {
            return RecordResult<RecordData>.Fail(planned.Error!);
        }

        Plan plan = planned.Value!;
        if (plan.Problems.Count > 0)
        {
            return RecordResult<RecordData>.Fail(RecordErrorCode.ValidationFailed, ServerMessages.Record.ValidationFailed, plan.Problems);
        }

        Guid companyId = plan.Invoice.CompanyId;
        Guid invoiceId = plan.Invoice.Id;
        return await pipeline.RunAtomicAsync(async ct =>
        {
            // Şirketin belge numarası sayacı tek yazarla ilerler; kilit işlemle birlikte bırakılır.
            await locks.AcquireAsync(EDocumentLocks.Company(tenant.Current?.TenantId, companyId), ct);
            using (creation.Open(new EDocumentDraft(plan.Lookup!, request.Scenario)))
            {
                return await pipeline.CreateAsync(
                    new RecordCommand(
                        AccountingModule.Entities.EDocument, null,
                        new JsonObject { ["companyId"] = companyId.ToString(), ["invoiceId"] = invoiceId.ToString() })
                    {
                        Reason = "accounting.e-document.send",
                    },
                    ct);
            }
        }, cancellationToken);
    }

    public async Task<RecordResult<RecordData>> RetryAsync(Guid id, long version, CancellationToken cancellationToken)
    {
        RecordResult<RecordData> loaded = await pipeline.GetAsync(new RecordRef(AccountingModule.Entities.EDocument, id), cancellationToken);
        if (!loaded.IsSuccess)
        {
            return loaded;
        }

        // Yeniden deneme kör gönderim değildir: belge "gönderiliyor" durumuna alınır, iş önce sağlayıcıdaki durumu sorar.
        return await EDocumentTransitions.ApplyAsync(pipeline, gate, AccountingModule.Permissions.EDocumentsSend, id, version, "accounting.e-document.retry", (document, store) =>
        {
            if (document.Status != EDocument.Statuses.Failed)
            {
                throw new RecordConflictException(EDocumentMessages.RetryOnlyFailed);
            }

            document.Attempts = 0;
            document.LastError = null;
            document.MoveTo(EDocument.Statuses.Sending, null, store.CurrentUserId);
        }, cancellationToken);
    }

    public async Task<RecordResult<RecordData>> CancelAsync(Guid id, long version, string? reason, CancellationToken cancellationToken)
    {
        RecordResult<RecordData> loaded = await pipeline.GetAsync(new RecordRef(AccountingModule.Entities.EDocument, id), cancellationToken);
        if (!loaded.IsSuccess)
        {
            return loaded;
        }

        if (!await access.HasPermissionAsync(AccountingModule.Permissions.EDocumentsCancel, cancellationToken))
        {
            return RecordResult<RecordData>.Fail(
                RecordErrorCode.PermissionDenied, ServerMessages.Access.PermissionRequired(AccountingModule.Permissions.EDocumentsCancel));
        }

        string? text = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (text is null || text.Length < EDocument.ReasonMinLength || text.Length > EDocument.ReasonMaxLength)
        {
            ServerMessage message = EDocumentMessages.ReasonRequired(EDocument.ReasonMinLength, EDocument.ReasonMaxLength);
            return RecordResult<RecordData>.Fail(RecordErrorCode.ValidationFailed, ServerMessages.Record.ValidationFailed, [new RecordFieldError("reason", message)]);
        }

        var document = await data.Set<EDocument>().AsNoTracking().Where(d => d.Id == id)
            .Select(d => new { d.Status, d.Kind, d.Ettn, d.Provider, d.Version }).SingleAsync(cancellationToken);
        if (document.Version != version)
        {
            return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, ServerMessages.Record.ConcurrencyVersion(version, document.Version));
        }

        if (document.Status == EDocument.Statuses.Sending)
        {
            return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, EDocumentMessages.SendingInProgress);
        }

        if (!EDocumentRules.CanMove(document.Status, EDocument.Statuses.Cancelled))
        {
            return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, EDocumentMessages.InvalidTransition);
        }

        bool reached = EDocumentRules.HasReachedProvider(document.Status);
        if (reached && document.Kind == EDocument.Kinds.EInvoice)
        {
            return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, EDocumentMessages.EInvoiceNotCancellable);
        }

        if (providers.Find(document.Provider) is not { } provider)
        {
            return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, EDocumentMessages.ProviderUnknown);
        }

        // Sağlayıcı çağrısı veritabanı işleminin dışındadır. Sağlayıcıya ulaşmış e-Arşiv orada iptal edilir; ulaşmamış (kuyrukta ya da hatalı)
        // belge yalnızca sağlayıcı onu tanımıyorsa geri çekilir, böylece GİB'e gitmiş bir belge yerelde "iptal" görünmez.
        try
        {
            if (reached)
            {
                EDocumentSendResult cancelled = await provider.CancelArchiveAsync(document.Ettn, text, cancellationToken);
                if (!cancelled.Accepted)
                {
                    return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, EDocumentMessages.CancelRefused(cancelled.Error is { Length: > 200 } detail ? detail[..200] : cancelled.Error ?? string.Empty));
                }
            }
            else if ((await provider.GetStatusAsync(document.Ettn, document.Kind, cancellationToken)).State != EDocumentProviderState.NotFound)
            {
                return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, EDocumentMessages.ExistsAtProvider);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return RecordResult<RecordData>.Fail(RecordErrorCode.Conflict, EDocumentMessages.ProviderUnavailable);
        }

        void Cancel(EDocument entity, AccountingStoreContext store)
        {
            if (!EDocumentRules.CanMove(entity.Status, EDocument.Statuses.Cancelled))
            {
                throw new RecordConflictException(EDocumentMessages.InvalidTransition);
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            entity.CancelledAt = now;
            entity.CompletedAt = now;
            entity.CancelledBy = store.CurrentUserId;
            entity.CancelReason = text;
            entity.MoveTo(EDocument.Statuses.Cancelled, text, store.CurrentUserId);
        }

        RecordResult<RecordData> result = await EDocumentTransitions.ApplyAsync(
            pipeline, gate, AccountingModule.Permissions.EDocumentsCancel, id, version, "accounting.e-document.cancel", Cancel, cancellationToken);
        if (result.IsSuccess || !reached || result.Error?.Code != RecordErrorCode.Conflict)
        {
            return result;
        }

        // Sağlayıcı iptali kabul etti ama gönderim işi araya girip belgeyi ilerletti (sürüm değişti): iptal gerekçesi kaybolmasın diye
        // güncel sürümle bir kez daha yazılır. Belge bu arada işin eliyle "iptal" olduysa kayıt olduğu gibi döner.
        long current = await data.Set<EDocument>().AsNoTracking().Where(d => d.Id == id).Select(d => d.Version).SingleAsync(cancellationToken);
        RecordResult<RecordData> retried = await EDocumentTransitions.ApplyAsync(
            pipeline, gate, AccountingModule.Permissions.EDocumentsCancel, id, current, "accounting.e-document.cancel", Cancel, cancellationToken);
        return retried.IsSuccess ? retried : await pipeline.GetAsync(new RecordRef(AccountingModule.Entities.EDocument, id), cancellationToken);
    }

    public async Task<RecordResult<EDocumentXml>> GetXmlAsync(Guid id, CancellationToken cancellationToken)
    {
        // Görünürlük (izin, şirket, bölüm) boru hattında denetlenir; içerik ancak ondan sonra okunur.
        RecordResult<RecordData> loaded = await pipeline.GetAsync(new RecordRef(AccountingModule.Entities.EDocument, id), cancellationToken);
        if (!loaded.IsSuccess)
        {
            return RecordResult<EDocumentXml>.Fail(loaded.Error!);
        }

        var content = await data.Set<EDocument>().AsNoTracking().Where(d => d.Id == id).Select(d => new { d.Number, d.Xml }).SingleAsync(cancellationToken);
        return RecordResult<EDocumentXml>.Ok(new EDocumentXml(content.Number, content.Xml));
    }

    /// <summary>
    /// Ortak hazırlık (önizleme ve gönderim): bölüm, izin, faturanın görünürlüğü, fatura denetimi, şirket ayarı, sağlayıcı ve alıcının mükellef
    /// sorgusu. Yazmaz. Düzeltilebilir eksikler <see cref="Plan.Problems"/>'te döner; erişim hataları doğrudan hatadır.
    /// </summary>
    private async Task<RecordResult<Plan>> PlanAsync(SendEDocumentRequest request, CancellationToken cancellationToken)
    {
        if (!await features.IsEntityOpenAsync(AccountingModule.Entities.EDocument, cancellationToken))
        {
            return RecordResult<Plan>.Fail(RecordErrorCode.FeatureNotLicensed, ServerMessages.Record.FeatureNotLicensed);
        }

        if (request.Scenario is not null && !EDocument.Scenarios.All.Contains(request.Scenario))
        {
            ServerMessage message = ServerMessages.Validation.OneOf(string.Join(", ", EDocument.Scenarios.All));
            return RecordResult<Plan>.Fail(RecordErrorCode.ValidationFailed, ServerMessages.Record.ValidationFailed, [new RecordFieldError("scenario", message)]);
        }

        // Fatura çağıranın izni, şirketi ve kapsamıyla okunur: göremediği faturanın e-belgesini de gönderemez.
        RecordResult<RecordData> loaded = await pipeline.GetAsync(new RecordRef(AccountingModule.Entities.SalesInvoice, request.InvoiceId), cancellationToken);
        if (!loaded.IsSuccess)
        {
            return RecordResult<Plan>.Fail(loaded.Error!);
        }

        Guid invoiceId = request.InvoiceId;
        Invoice invoice = await data.Set<Invoice>().AsNoTracking().Include(i => i.Lines).SingleAsync(i => i.Id == invoiceId, cancellationToken);
        List<RecordFieldError> problems = [.. EDocumentRules.Check(CandidateOf(invoice)).Select(ToFieldError)];

        Guid companyId = invoice.CompanyId;
        EDocumentProfile? profile = await data.Set<EDocumentProfile>().AsNoTracking().SingleOrDefaultAsync(p => p.CompanyId == companyId, cancellationToken);
        if (profile is null)
        {
            problems.Add(new RecordFieldError("companyId", EDocumentMessages.ProfileMissing));
            return RecordResult<Plan>.Ok(new Plan(invoice, null, null, null, problems));
        }

        IEDocumentProvider? provider = providers.Find(profile.Provider);
        if (provider is null)
        {
            problems.Add(new RecordFieldError("provider", EDocumentMessages.ProviderUnknown));
            return RecordResult<Plan>.Ok(new Plan(invoice, profile, null, null, problems));
        }

        if (await data.Set<EDocument>().AsNoTracking().Where(d => d.InvoiceId == invoiceId)
                .AnyAsync(d => d.Status != EDocument.Statuses.Rejected && d.Status != EDocument.Statuses.Cancelled, cancellationToken))
        {
            return RecordResult<Plan>.Fail(RecordErrorCode.Conflict, EDocumentMessages.ActiveExists);
        }

        if (!EDocumentRules.IsTaxNumber(invoice.TaxNumber))
        {
            return RecordResult<Plan>.Ok(new Plan(invoice, profile, provider, null, problems));
        }

        // Mükellef sorgusu başarısızsa belge türü bilinemez: sessizce e-Arşiv'e düşülmez, istek hata döner.
        try
        {
            TaxpayerLookup lookup = await provider.LookupTaxpayerAsync(invoice.TaxNumber!, cancellationToken);
            return RecordResult<Plan>.Ok(new Plan(invoice, profile, provider, lookup, problems));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return RecordResult<Plan>.Fail(RecordErrorCode.Conflict, EDocumentMessages.ProviderUnavailable);
        }
    }

    internal static EDocumentCandidate CandidateOf(Invoice invoice) =>
        new(invoice.Kind, invoice.Status, invoice.AccountName, invoice.TaxNumber, invoice.Currency, invoice.ExchangeRate,
            [.. invoice.Lines.OrderBy(l => l.Position).Select(l => l.TaxRatePercent)]);

    internal static RecordFieldError ToFieldError(EDocumentIssue issue) => new(issue.Field, issue.Code switch
    {
        EDocumentRules.IssueCodes.NotSalesInvoice => EDocumentMessages.NotSalesInvoice,
        EDocumentRules.IssueCodes.NotIssued => EDocumentMessages.NotIssued,
        EDocumentRules.IssueCodes.ReceiverNameMissing => EDocumentMessages.ReceiverNameMissing,
        EDocumentRules.IssueCodes.ReceiverTaxNumberInvalid => EDocumentMessages.ReceiverTaxNumberInvalid,
        EDocumentRules.IssueCodes.ExchangeRateMissing => EDocumentMessages.ExchangeRateMissing,
        EDocumentRules.IssueCodes.ZeroTaxLine => EDocumentMessages.ZeroTaxLine(issue.Line ?? 0),
        _ => ServerMessages.Record.ValidationFailed,
    });
}

/// <summary>e-belge durum değişikliği: boru hattı üzerinden, iş akışı kapısı eylemin izniyle açılarak yazılır (audit, olay ve sürüm denetimi dahil).</summary>
internal static class EDocumentTransitions
{
    public static async Task<RecordResult<RecordData>> ApplyAsync(
        IRecordPipeline pipeline, InvoiceWorkflowGate gate, string permission, Guid id, long version, string reason,
        Action<EDocument, AccountingStoreContext> change, CancellationToken cancellationToken)
    {
        Task EffectAsync(AccountingStoreContext store, EDocument document, CancellationToken ct)
        {
            change(document, store);
            return Task.CompletedTask;
        }

        using (gate.Open<EDocument>([permission], EffectAsync))
        {
            return await pipeline.UpdateAsync(
                new RecordCommand(AccountingModule.Entities.EDocument, id, new JsonObject { ["status"] = "-" }, version) { Reason = reason }, cancellationToken);
        }
    }
}
