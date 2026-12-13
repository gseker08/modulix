using Modulix.Core.Contracts.Communication;
using Modulix.Core.Contracts.Records;

namespace Modulix.Modules.Support.Lifecycle;

/// <summary>
/// Gelen posta hedefi "support.ticket" (ADR-0067): posta kutusundan gelen iletiyi <see cref="ITicketInbound"/> ile talebe çevirir; mükerrer Message-ID,
/// In-Reply-To/References ve konudaki talep numarasıyla eşleştirme, otomatik yanıt ve sel sınırı orada uygulanır. Hedef seçeneklerindeki kuyruk
/// (<c>queue</c>) bugün desteklenmez, yok sayılır.
/// </summary>
internal sealed class SupportMailTarget(ITicketInbound inbound) : IInboundMailTarget
{
    public const string TargetKey = "support.ticket";

    /// <summary>Sistem kimliği (<see cref="SupportInboundMailAnchor"/> aboneliği): yalnızca talep açma ve mesaj yazma izinleri.</summary>
    public const string SubscriptionKey = "support.inbound-mail";

    public string Key => TargetKey;

    public string ModuleKey => SupportModule.ModuleKey;

    public string Label => "Destek talebi";

    public string Identity => SubscriptionKey;

    public async Task<InboundMailResult> HandleAsync(InboundMailItem item, InboundMailTargetContext context, CancellationToken cancellationToken)
    {
        var message = new InboundMessage(
            "Email", item.MessageId, item.InReplyTo, item.References, item.FromAddress, item.FromName, item.Subject, item.TextBody,
            item.AutoSubmitted, item.Precedence, item.SuppressAutoResponse, item.NullReturnPath);
        RecordResult<InboundResult> result = await inbound.IngestAsync(message, cancellationToken);
        if (!result.IsSuccess)
        {
            // Kalıcı ret (doğrulama, çakışma) tekrar denemekle düzelmez; izin eksikliği ise yapılandırma hatasıdır ve tur hatayla sonlanır.
            if (result.Error!.Code == RecordErrorCode.PermissionDenied)
            {
                throw new InvalidOperationException($"Destek hedefi için sistem kimliğinin izni yok: {result.Error.Message}");
            }

            return new InboundMailResult(InboundMailOutcome.Skipped, result.Error.Code.ToString());
        }

        InboundResult value = result.Value!;
        return value.Outcome switch
        {
            InboundOutcome.Created => new InboundMailResult(InboundMailOutcome.Created, value.TicketNumber),
            InboundOutcome.Appended => new InboundMailResult(InboundMailOutcome.Appended, value.TicketId?.ToString()),
            InboundOutcome.IgnoredAutomatic => new InboundMailResult(InboundMailOutcome.Ignored),
            InboundOutcome.Duplicate => new InboundMailResult(InboundMailOutcome.Duplicate),
            _ => new InboundMailResult(InboundMailOutcome.Skipped, value.Outcome),
        };
    }
}

/// <summary>"support.inbound-mail" kimliğinin izin çapası; olay işlemez.</summary>
internal sealed class SupportInboundMailAnchor : Modulix.Core.Contracts.Events.IEventSubscriber
{
    public Task HandleAsync(Modulix.Core.Contracts.Events.EventEnvelope envelope, CancellationToken cancellationToken) => Task.CompletedTask;
}
