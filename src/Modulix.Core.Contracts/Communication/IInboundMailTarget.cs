namespace Modulix.Core.Contracts.Communication;

/// <summary>Hedefin bir iletiyi nasıl işlediği.</summary>
public enum InboundMailOutcome
{
    /// <summary>Yeni kayıt (ör. destek talebi) açıldı.</summary>
    Created = 0,

    /// <summary>Var olan kayda eklendi.</summary>
    Appended = 1,

    /// <summary>Aynı ileti daha önce işlenmişti; hiçbir şey yazılmadı.</summary>
    Duplicate = 2,

    /// <summary>İleti bilerek yok sayıldı (otomatik yanıt, bounce, kutunun kendi adresi).</summary>
    Ignored = 3,

    /// <summary>İleti işlenemedi ve yeniden denenmesi anlamsız (doğrulama, sel sınırı); okunmuş sayılır.</summary>
    Skipped = 4,
}

public sealed record InboundMailResult(InboundMailOutcome Outcome, string? Reference = null);

/// <summary>
/// Hedefe verilen, protokolden bağımsız ileti (ek yok; gövde düz metindir). Sondaki isteğe bağlı alanlar eski çağıranları bozmaz:
/// <paramref name="RecipientHints"/> küçük harfli Delivered-To / X-Original-To / Envelope-To başlık değerleri ile bütün To/Cc adresleridir
/// (BCC ile gelen iletide gerçek alıcı yalnızca başlıklarda görünür); <paramref name="ToAddresses"/> ve <paramref name="CcAddresses"/> küçük harfli
/// başlık adresleridir; <paramref name="AuthenticationResults"/> en üstteki Authentication-Results başlığının metnidir ve yalnızca
/// kutunun MTA'sı eklediyse güvenilirdir (okuyucu SPF/DKIM doğrulamaz).
/// </summary>
public sealed record InboundMailItem(
    string MessageId,
    string FromAddress,
    string? FromName,
    string To,
    string? Subject,
    string? TextBody,
    string? InReplyTo,
    IReadOnlyList<string> References,
    DateTimeOffset ReceivedAt,
    string? AutoSubmitted,
    string? Precedence,
    bool SuppressAutoResponse,
    bool NullReturnPath,
    IReadOnlyList<string>? RecipientHints = null,
    IReadOnlyList<string>? ToAddresses = null,
    IReadOnlyList<string>? CcAddresses = null,
    string? AuthenticationResults = null);

/// <summary>
/// Teslimin yapıldığı kutu ve tenant; <see cref="Options"/> kutunun hedef seçenekleridir (JSON metni). Sorumlu üye hem üyelik hem kullanıcı
/// kimliğiyle verilir: kayıt sahibi alanları kullanıcı kimliği ister.
/// </summary>
public sealed record InboundMailTargetContext(
    Guid TenantId, Guid MailboxId, string MailboxAddress, Guid ResponsibleMembershipId, Guid ResponsibleUserId, string? Options);

/// <summary>
/// Gelen posta hedefi (ADR-0067): bir modül, posta kutusundan gelen iletiyi kendi kaydına çevirir. Alıcı iş hedefi <see cref="Key"/> ile bulur,
/// modülün <see cref="ModuleKey"/> lisansını denetler ve hedefi <see cref="Identity"/> aboneliğinin sistem kimliğiyle, kutunun sorumlu üyesi
/// adına çağırır; izinler o aboneliğin bildirdikleridir. Hedef <c>SaveChanges</c>'i kayıt boru hattıyla yapar, alıcı kontrol noktasını aynı işleme yazar;
/// geçici hatada istisna fırlatır (ileti okunmamış kalır), yeniden denenmesi anlamsız durumda <see cref="InboundMailOutcome.Skipped"/> döner.
/// </summary>
public interface IInboundMailTarget
{
    /// <summary>Hedef anahtarı (ör. "support.ticket"); kutuda saklanır, değişmez.</summary>
    string Key { get; }

    string ModuleKey { get; }

    /// <summary>Seçicide görünen ad.</summary>
    string Label { get; }

    /// <summary>Sistem kimliği: modülün <c>IModule.EventSubscriptions</c> listesindeki bir aboneliğin anahtarı.</summary>
    string Identity { get; }

    Task<InboundMailResult> HandleAsync(InboundMailItem item, InboundMailTargetContext context, CancellationToken cancellationToken);
}
