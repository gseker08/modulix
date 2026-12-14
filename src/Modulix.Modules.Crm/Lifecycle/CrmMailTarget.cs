using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Communication;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Lifecycle;

/// <summary>
/// Gelen posta hedefi "crm.lead" (ADR-0067): posta kutusundan gelen iletiyi kayıt boru hattıyla müşteri adayına çevirir.
/// Aynı Message-ID daha önce işlendiyse <see cref="InboundMailOutcome.Duplicate"/>; gönderenin e-postasıyla açık (dönüştürülmemiş,
/// elenmemiş) bir aday varsa yeni aday açılmaz (<see cref="InboundMailOutcome.Skipped"/>; sel de böylece gönderen başına bire iner).
/// </summary>
internal sealed class CrmMailTarget(IRecordPipeline pipeline, LeadWorkflowGate gate) : IInboundMailTarget
{
    public const string TargetKey = "crm.lead";

    /// <summary>Sistem kimliği (<see cref="CrmInboundMailAnchor"/> aboneliği): yalnızca müşteri adayı okuma ve oluşturma izinleri.</summary>
    public const string SubscriptionKey = "crm.inbound-mail";

    /// <summary>Adayın dış kaynak adı; (kaynak, Message-ID) çifti teknik tekrarı engeller.</summary>
    private const string ExternalSource = "email-inbox";

    public string Key => TargetKey;

    public string ModuleKey => CrmModule.ModuleKey;

    public string Label => "Müşteri adayı oluştur";

    public string Identity => SubscriptionKey;

    public async Task<InboundMailResult> HandleAsync(InboundMailItem item, InboundMailTargetContext context, CancellationToken cancellationToken)
    {
        string externalId = ExternalId(item.MessageId);
        if (await CountAsync(new Dictionary<string, string> { ["submission"] = $"{ExternalSource}|{externalId}" }, cancellationToken) > 0)
        {
            return new InboundMailResult(InboundMailOutcome.Duplicate);
        }

        // Aynı e-postalı açık aday varsa yeni aday açılmaz.
        if (await CountAsync(new Dictionary<string, string> { ["email"] = item.FromAddress, ["open"] = "true" }, cancellationToken) > 0)
        {
            return new InboundMailResult(InboundMailOutcome.Skipped, "OpenLeadExists");
        }

        (string firstName, string? lastName) = SplitName(item.FromName, item.FromAddress);
        string subject = string.IsNullOrWhiteSpace(item.Subject) ? "(konu yok)" : item.Subject.Trim();
        string? body = string.IsNullOrWhiteSpace(item.TextBody) ? null : item.TextBody.Trim();
        var values = new JsonObject
        {
            ["subject"] = Cut(subject, Lead.SubjectMaxLength),
            ["description"] = body is null ? null : Cut(body, Lead.TextMaxLength),
            ["firstName"] = Cut(firstName, Lead.NameMaxLength),
            ["lastName"] = lastName is null ? null : Cut(lastName, Lead.NameMaxLength),
            ["email"] = Cut(item.FromAddress, Lead.EmailMaxLength),
            ["ownerId"] = context.ResponsibleUserId.ToString(),
            ["source"] = "Email",
            ["sourceDetail"] = Cut(context.MailboxAddress, Lead.ShortMaxLength),
            ["externalSource"] = ExternalSource,
            ["externalSubmissionId"] = externalId,
            ["firstReceivedAt"] = item.ReceivedAt.ToString("O", CultureInfo.InvariantCulture),
            // Sahip kutunun sorumlu üyesidir; alıcı işi her turda bu üyenin aynı firmada ve etkin olduğunu doğrular (istemci girdisi değildir).
        };

        RecordResult<RecordData> created;
        using (gate.Open(CrmModule.Permissions.LeadsCreate))
        {
            created = await pipeline.CreateAsync(new RecordCommand(CrmModule.Entities.Lead, null, values), cancellationToken);
        }

        if (created.IsSuccess)
        {
            return new InboundMailResult(InboundMailOutcome.Created, created.Value!.Values["leadNumber"]?.ToString());
        }

        // Eşzamanlı aynı ileti: benzersiz indeks ikinciyi reddeder.
        if (created.Error!.Code == RecordErrorCode.Conflict)
        {
            return new InboundMailResult(InboundMailOutcome.Duplicate);
        }

        // İzin eksikliği yapılandırma hatasıdır (tur hatayla sonlanır); doğrulama gibi kalıcı retler tekrar denemekle düzelmez.
        if (created.Error.Code == RecordErrorCode.PermissionDenied)
        {
            throw new InvalidOperationException($"Müşteri adayı hedefi için sistem kimliğinin izni yok: {created.Error.Message}");
        }

        return new InboundMailResult(InboundMailOutcome.Skipped, created.Error.Code.ToString());
    }

    private async Task<int> CountAsync(Dictionary<string, string> filters, CancellationToken cancellationToken)
    {
        RecordResult<RecordPage> result = await pipeline.QueryAsync(new RecordQuery(CrmModule.Entities.Lead, 1, 1, null, filters), cancellationToken);
        return result.IsSuccess ? result.Value!.TotalCount : 0;
    }

    // Message-ID alana sığmazsa özetiyle saklanır (aynı ileti her zaman aynı kimliği üretir).
    private static string ExternalId(string messageId) =>
        messageId.Length <= Lead.ExternalIdMaxLength
            ? messageId
            : "sha256:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(messageId)));

    private static (string FirstName, string? LastName) SplitName(string? fromName, string address)
    {
        if (string.IsNullOrWhiteSpace(fromName))
        {
            return (address.Split('@')[0], null);
        }

        string name = fromName.Trim();
        int space = name.LastIndexOf(' ');
        return space > 0 ? (name[..space].Trim(), name[(space + 1)..].Trim()) : (name, null);
    }

    private static string Cut(string value, int max) => value.Length > max ? value[..max] : value;
}

/// <summary>"crm.inbound-mail" kimliğinin izin çapası; olay işlemez.</summary>
internal sealed class CrmInboundMailAnchor : IEventSubscriber
{
    public Task HandleAsync(EventEnvelope envelope, CancellationToken cancellationToken) => Task.CompletedTask;
}
