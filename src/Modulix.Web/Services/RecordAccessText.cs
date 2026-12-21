using Modulix.Shared.Crm;

namespace Modulix.Web.Services;

/// <summary>
/// Kayıt paylaşımı penceresinin (<c>RecordAccessDialog</c>) saf mantığı: hak bayrağı çevirisi ve denetim neden anahtarının sözlük anahtarı
/// (ADR-0069). Okuma hakkı her paylaşımda örtüktür; bayrak değişince Okuma her zaman açık kalır.
/// </summary>
public static class RecordAccessText
{
    /// <summary>Paylaşım tablosundaki hak sütunları (sıra: Oku, Güncelle, Sil, Ata, Paylaş).</summary>
    public static IReadOnlyList<int> Rights { get; } =
    [
        RecordShareRightsDto.Read,
        RecordShareRightsDto.Update,
        RecordShareRightsDto.Delete,
        RecordShareRightsDto.Assign,
        RecordShareRightsDto.Share,
    ];

    private const int AllRights = RecordShareRightsDto.Read | RecordShareRightsDto.Update | RecordShareRightsDto.Delete
        | RecordShareRightsDto.Assign | RecordShareRightsDto.Share;

    /// <summary>Hak bayrağının sözlük anahtarı; bilinmeyen bayrak için <c>null</c>.</summary>
    public static string? RightKey(int right) => right switch
    {
        RecordShareRightsDto.Read => "crm.share.right.read",
        RecordShareRightsDto.Update => "crm.share.right.update",
        RecordShareRightsDto.Delete => "crm.share.right.delete",
        RecordShareRightsDto.Assign => "crm.share.right.assign",
        RecordShareRightsDto.Share => "crm.share.right.share",
        _ => null,
    };

    public static bool Has(int rights, int right) => (rights & right) == right;

    /// <summary>Bayrağı açar ya da kapatır; Okuma her zaman açık kalır ve bilinmeyen bitler atılır.</summary>
    public static int Set(int rights, int right, bool on)
    {
        int result = on ? rights | right : rights & ~right;
        return (result | RecordShareRightsDto.Read) & AllRights;
    }

    /// <summary>Denetim neden anahtarının sözlük anahtarı; bilinmeyen neden için genel metin.</summary>
    public static string ReasonKey(string? reason) => reason switch
    {
        RecordAccessReasonDto.OwnerScope => "crm.share.reason.owner-scope",
        RecordAccessReasonDto.ShareDirect => "crm.share.reason.share-direct",
        RecordAccessReasonDto.ShareTeam => "crm.share.reason.share-team",
        RecordAccessReasonDto.PermissionMissing => "crm.share.reason.permission-missing",
        RecordAccessReasonDto.OutOfScope => "crm.share.reason.out-of-scope",
        RecordAccessReasonDto.CompanyScope => "crm.share.reason.company-scope",
        RecordAccessReasonDto.LicenseReadOnly => "crm.share.reason.license-read-only",
        RecordAccessReasonDto.Hierarchy => "crm.share.reason.hierarchy",
        RecordAccessReasonDto.PositionHierarchy => "crm.share.reason.position-hierarchy",
        _ => "crm.share.reason.unknown",
    };

    /// <summary>Neden metni; ekip üzerinden paylaşımda ekip adı yer tutucuya girer.</summary>
    public static string ReasonText(RecordAccessRightDto right) => Texts.Get(ReasonKey(right.Reason), right.TeamName ?? "—");
}
