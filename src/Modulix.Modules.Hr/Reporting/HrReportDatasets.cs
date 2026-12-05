using Modulix.Core.Contracts.Reporting;
using Modulix.Modules.Hr.Domain;

namespace Modulix.Modules.Hr.Reporting;

/// <summary>
/// İK modülünün ortak rapor merkezine katkısı (ADR-0054, dilim 4b): izin talepleri ve masraf beyanları veri kümeleri. Veri kümeleri kayıt
/// boru hattından okunur (izin, veri kapsamı ve hassas alan kuralları kayıt türlerinindir). Departman kırılımı kullanıcıdan değil çalışan
/// kartındaki departmandan gelir (<c>employeeUnitId</c>; hesabı olmayan çalışan da sayılır); ekip kırılımı çalışanın kullanıcısından türetilir
/// (hesabı olmayan çalışanın kaydı boş ekip kovasındadır).
/// </summary>
internal static class HrReportDatasets
{
    public const string LeaveRequests = "hr.leave-requests";
    public const string ExpenseClaims = "hr.expense-claims";

    // Etiketler Web'deki İK etiketleriyle aynıdır.
    private static readonly IReadOnlyList<DatasetOption> LeaveStatuses =
    [
        new(LeaveRequest.Statuses.Pending, "Onay bekliyor"), new(LeaveRequest.Statuses.Approved, "Onaylandı"),
        new(LeaveRequest.Statuses.Rejected, "Reddedildi"), new(LeaveRequest.Statuses.Cancelled, "İptal edildi"),
    ];

    private static readonly IReadOnlyList<DatasetOption> LeaveCategoryOptions =
    [
        new(HrModule.LeaveCategories.Annual, "Yıllık izin"), new(HrModule.LeaveCategories.Excuse, "Ücretli izin"),
        new(HrModule.LeaveCategories.Sick, "Hastalık / rapor"), new(HrModule.LeaveCategories.Unpaid, "Ücretsiz izin"),
    ];

    private static readonly IReadOnlyList<DatasetOption> ExpenseStatuses =
    [
        new(ExpenseClaim.Statuses.Draft, "Taslak"), new(ExpenseClaim.Statuses.Submitted, "Onay bekliyor"), new(ExpenseClaim.Statuses.Approved, "Onaylandı"),
        new(ExpenseClaim.Statuses.Paid, "Ödendi"), new(ExpenseClaim.Statuses.Rejected, "Reddedildi"), new(ExpenseClaim.Statuses.Cancelled, "İptal edildi"),
    ];

    private const ColumnUse All = ColumnUse.Group | ColumnUse.Filter | ColumnUse.Show;
    private const ColumnUse FilterShow = ColumnUse.Filter | ColumnUse.Show;

    public static ModuleReporting Reporting { get; } = new([LeaveDataset(), ExpenseDataset()], []);

    private static DatasetDefinition LeaveDataset() => new(
        LeaveRequests, "İzin talepleri", HrModule.Entities.LeaveRequest, 1,
        [
            new("employeeId", "Çalışan", DatasetColumnKind.Lookup, All) { LookupKey = HrLookupDefinitions.LeaveRequestEmployee, StoreFilter = "employeeId" },
            new("employeeName", "Çalışan adı", DatasetColumnKind.Text, FilterShow),
            new("leaveTypeKey", "İzin türü", DatasetColumnKind.Choice, All) { ChoiceList = HrModule.Lists.LeaveType, StoreFilter = "leaveTypeKey" },
            new("leaveCategory", "İzin kategorisi", DatasetColumnKind.Choice, All) { Options = LeaveCategoryOptions },
            new("status", "Durum", DatasetColumnKind.Choice, All) { Options = LeaveStatuses, StoreFilter = "status" },
            new("startDate", "Başlangıç", DatasetColumnKind.Date, All) { StoreFilterFrom = "from" },
            new("endDate", "Bitiş", DatasetColumnKind.Date, All) { StoreFilterTo = "to" },
            new("days", "Gün", DatasetColumnKind.Number, ColumnUse.Measure | FilterShow),
            new("halfDay", "Yarım gün", DatasetColumnKind.Flag, All),
            new("employeeUserId", "Çalışanın kullanıcısı", DatasetColumnKind.User, All) { StoreFilter = "employeeUserId" },
            new("employeeUnitId", "Çalışanın departmanı", DatasetColumnKind.BusinessUnit, All) { StoreFilter = "employeeUnitId" },
            new("employeeTopUnit", "Çalışanın ana departmanı (alt birimler dahil)", DatasetColumnKind.BusinessUnit, All) { DerivedFrom = "employeeUnitId", RollUpToDepth = 1 },
            new("employeeTeam", "Çalışanın ekibi", DatasetColumnKind.Team, All) { DerivedFrom = "employeeUserId" },
            new("approverUserId", "Onaylayan", DatasetColumnKind.User, All) { StoreFilter = "approverUserId" },
        ])
    {
        DefaultColumns = ["employeeId", "leaveTypeKey", "startDate", "endDate", "days", "status"],
        ReadyReports =
        [
            new("hr.leave-requests.approved-days-by-unit", "Departmana göre onaylı izin günleri", "Onaylanan izinlerin çalışan kartındaki departman bazında gün toplamı (her talep tek departmanda sayılır).",
                new(LeaveRequests, [], [new("status", FilterOperator.Equals, LeaveRequest.Statuses.Approved)], [new("employeeUnitId")],
                    [new(null, Aggregation.Count), new("days", Aggregation.Sum)], new("sum:days", SortDirection.Descending), ChartKind.Bar)),
            new("hr.leave-requests.days-by-type", "İzin türüne göre izin günleri", "Bekleyen ve onaylı izinlerin tür bazında gün toplamı.",
                new(LeaveRequests, [], [new("status", FilterOperator.In, null, LeaveRequest.Statuses.Active)], [new("leaveTypeKey")],
                    [new("days", Aggregation.Sum)], new("sum:days", SortDirection.Descending), ChartKind.Pie)),
        ],
    };

    private static DatasetDefinition ExpenseDataset() => new(
        ExpenseClaims, "Masraf beyanları", HrModule.Entities.ExpenseClaim, 1,
        [
            new("employeeId", "Çalışan", DatasetColumnKind.Lookup, All) { LookupKey = HrLookupDefinitions.ExpenseClaimEmployee, StoreFilter = "employeeId" },
            new("employeeName", "Çalışan adı", DatasetColumnKind.Text, FilterShow),
            new("title", "Başlık", DatasetColumnKind.Text, FilterShow),
            new("status", "Durum", DatasetColumnKind.Choice, All) { Options = ExpenseStatuses, StoreFilter = "status" },
            new("currency", "Para birimi", DatasetColumnKind.Text, All) { StoreFilter = "currency" },
            new("totalAmount", "Toplam tutar", DatasetColumnKind.Money, ColumnUse.Measure | FilterShow) { CurrencyField = "currency" },
            new("lineCount", "Satır sayısı", DatasetColumnKind.Number, ColumnUse.Measure | FilterShow),
            new("submittedAt", "Gönderim zamanı", DatasetColumnKind.DateTime, All),
            new("decidedAt", "Karar zamanı", DatasetColumnKind.DateTime, All),
            new("paidAt", "Ödeme zamanı", DatasetColumnKind.DateTime, All),
            new("employeeUserId", "Çalışanın kullanıcısı", DatasetColumnKind.User, All) { StoreFilter = "employeeUserId" },
            new("employeeUnitId", "Çalışanın departmanı", DatasetColumnKind.BusinessUnit, All) { StoreFilter = "employeeUnitId" },
            new("employeeTopUnit", "Çalışanın ana departmanı (alt birimler dahil)", DatasetColumnKind.BusinessUnit, All) { DerivedFrom = "employeeUnitId", RollUpToDepth = 1 },
            new("employeeTeam", "Çalışanın ekibi", DatasetColumnKind.Team, All) { DerivedFrom = "employeeUserId" },
            new("approverUserId", "Onaylayan", DatasetColumnKind.User, All) { StoreFilter = "approverUserId" },
        ])
    {
        DefaultColumns = ["employeeId", "title", "totalAmount", "currency", "status", "submittedAt"],
        ReadyReports =
        [
            new("hr.expense-claims.amount-by-unit", "Departmana göre masraf tutarı", "Onaylanan ve ödenen masrafların çalışan kartındaki departman bazında adedi ve tutarı (para birimine göre ayrı).",
                new(ExpenseClaims, [], [new("status", FilterOperator.In, null, [ExpenseClaim.Statuses.Approved, ExpenseClaim.Statuses.Paid])], [new("employeeUnitId")],
                    [new(null, Aggregation.Count), new("totalAmount", Aggregation.Sum)], new("count", SortDirection.Descending), ChartKind.Bar)),
        ],
    };
}
