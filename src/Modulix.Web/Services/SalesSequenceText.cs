using Modulix.Shared.Crm;

namespace Modulix.Web.Services;

/// <summary>Satış sırası ekranlarının izin anahtarları (sunucudaki <c>CrmModule.Permissions</c> ile aynı) ve etiketleri.</summary>
public static class SequenceAccess
{
    public const string Read = CrmAccess.SequencesRead;
    public const string Manage = CrmAccess.SequencesManage;
}

public static class SalesSequenceText
{
    public static string Status(string status) => status switch
    {
        "Active" => Texts.Get("crm.sequences.status.active"),
        "Inactive" => Texts.Get("crm.sequences.status.inactive"),
        _ => Texts.Get("crm.sequences.status.draft"),
    };

    public static string StatusClass(string status) => status switch
    {
        "Active" => "status-customer",
        "Inactive" => "status-inactive",
        _ => "status-prospect",
    };

    public static string Target(string target) =>
        Texts.Get(target == "opportunity" ? "crm.sequences.target.opportunity" : "crm.sequences.target.lead");

    public static string DayMode(string dayMode) =>
        Texts.Get(dayMode == "Weekdays" ? "crm.sequences.dayMode.weekdays" : "crm.sequences.dayMode.calendar");

    public static string Kind(string kind) => kind switch
    {
        "call" => Texts.Get("crm.sequences.kind.call"),
        "email" => Texts.Get("crm.sequences.kind.email"),
        _ => Texts.Get("crm.sequences.kind.task"),
    };

    public static string KindIcon(string kind) => kind switch
    {
        "call" => "phone",
        "email" => "mail",
        _ => "check-circle",
    };

    public static string EnrollmentStatus(string status) => status switch
    {
        "Completed" => Texts.Get("crm.sequences.enrollment.completed"),
        "Ended" => Texts.Get("crm.sequences.enrollment.ended"),
        "Removed" => Texts.Get("crm.sequences.enrollment.removed"),
        _ => Texts.Get("crm.sequences.enrollment.active"),
    };
}
