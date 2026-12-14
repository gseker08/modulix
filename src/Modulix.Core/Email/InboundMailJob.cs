using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Modules;

namespace Modulix.Core.Email;

/// <summary>Bir alıcı turunun özeti.</summary>
public sealed record InboundMailRunSummary(int Mailboxes, int Processed, int Skipped, int Failed);

/// <summary>Tenant'ın etkin gelen posta kutularını yoklar ve yeni iletileri hedeflerine teslim eder (uygulama Infrastructure'dadır).</summary>
public interface IInboundMailReceiver
{
    Task<InboundMailRunSummary> RunAsync(CancellationToken cancellationToken);
}

/// <summary>
/// <c>core.inbound-mail</c> işi (ADR-0067): zamanlayıcı her erişime açık tenant için bir tur çalıştırır. Kapsamı, kilidi ve lisansı zamanlayıcı yapar;
/// kutu başına hata durumu ve hedef teslimi ayrı kapsamlarda kaydedildiğinden iş kendisi ek kayıt beklemez.
/// Yapılandırma <c>Jobs:core.inbound-mail:Enabled|IntervalSeconds</c> (varsayılan 120 sn).
/// </summary>
public sealed class InboundMailJob(IInboundMailReceiver receiver) : IModuleJob
{
    public const string JobKey = "core.inbound-mail";

    /// <summary>İşin sistem kimliği (izin taşımaz; hedefler kendi kimliğiyle çalışır).</summary>
    public const string Identity = "core.inbound-mail";

    public async Task<ModuleJobResult> RunAsync(ModuleJobContext context, CancellationToken cancellationToken)
    {
        InboundMailRunSummary run = await receiver.RunAsync(cancellationToken);
        return run.Processed + run.Skipped + run.Failed == 0
            ? ModuleJobResult.Nothing
            : new ModuleJobResult($"{run.Mailboxes} posta kutusu: {run.Processed} ileti işlendi, {run.Skipped} atlandı, {run.Failed} kutuda hata.", run)
            {
                IsWarning = run.Failed > 0,
            };
    }
}

/// <summary>Alıcı işinin sistem kimliği için abonelik çapası; olay işlemez.</summary>
public sealed class InboundMailAnchor : IEventSubscriber
{
    public Task HandleAsync(EventEnvelope envelope, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Gelen iletinin hedeften önce uygulanan genel kuralları (otomatik yanıt, kutunun kendi adresi).</summary>
public static class InboundMailRules
{
    public static bool IsOwnAddress(string? from, string mailboxAddress) =>
        !string.IsNullOrWhiteSpace(from) && string.Equals(from.Trim(), mailboxAddress.Trim(), StringComparison.OrdinalIgnoreCase);

    public static bool IsAutomatic(string? from, string? autoSubmitted, string? precedence, bool suppressAutoResponse, bool nullReturnPath)
    {
        if (nullReturnPath || suppressAutoResponse)
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(autoSubmitted) && !autoSubmitted.Trim().Equals("no", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(precedence) && precedence.Trim().ToLowerInvariant() is "bulk" or "junk" or "list" or "auto_reply")
        {
            return true;
        }

        string address = from?.Trim().ToLowerInvariant() ?? string.Empty;
        return address.StartsWith("mailer-daemon@", StringComparison.Ordinal) || address.StartsWith("postmaster@", StringComparison.Ordinal)
            || address.StartsWith("no-reply@", StringComparison.Ordinal) || address.StartsWith("noreply@", StringComparison.Ordinal);
    }
}
