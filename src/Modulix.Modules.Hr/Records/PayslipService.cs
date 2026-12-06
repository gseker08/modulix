using System.Globalization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Modules.Hr.Domain;
using Modulix.Modules.Hr.Endpoints;
using Modulix.Shared.Hr;

namespace Modulix.Modules.Hr.Records;

/// <summary>
/// Bordro pusulası (ADR-0063 dilim 2). İki yol vardır: bordro yetkilisi (<c>hr.payroll.view</c>; satır ya da dönemin tümü, işveren maliyeti dahil) ve
/// çalışanın kendisi (<c>hr.payroll.own-payslips</c>; yalnızca kendi çalışan kartına bağlı, kilitli ve iptal edilmemiş dönemin satırları, işveren
/// maliyeti yok). Yetkili yolu kayıt boru hattından geçer (izin + şirket kapsamı); kendi pusulam yolu boru hattının bordro okuma iznini aramaz, tenant
/// filtresi ve RLS geçerlidir, satır oturum kullanıcısının çalışanına ait değilse varlık sızdırılmadan 404 döner. Her indirme denetime yazılır (tutar yok).
/// </summary>
internal interface IPayslipService
{
    Task<RecordResult<PayslipFile>> LinePdfAsync(Guid lineId, CancellationToken cancellationToken);

    Task<RecordResult<PayslipFile>> PeriodPdfAsync(Guid periodId, CancellationToken cancellationToken);

    Task<IReadOnlyList<MyPayslipDto>> MineAsync(CancellationToken cancellationToken);

    Task<RecordResult<PayslipFile>> MyPdfAsync(Guid lineId, CancellationToken cancellationToken);
}

internal sealed record PayslipFile(string FileName, byte[] Content);

internal static class PayslipMessages
{
    /// <summary>Tek PDF'e alınabilecek en çok pusula.</summary>
    public const int BulkLimit = 500;

    public static ServerMessage LineNotFound => ServerMessage.Of("hr.server.payslip.line-not-found", "Bordro satırı bulunamadı.");

    public static ServerMessage OnlyLocked => ServerMessage.Of("hr.server.payslip.only-locked", "Pusula yalnızca kilitlenmiş bordro döneminden alınır.");

    public static ServerMessage TooMany => ServerMessage.Of("hr.server.payslip.too-many", "Bir PDF'e en çok {0} pusula alınabilir; bu dönemde daha fazla satır var, tek tek indirin.", BulkLimit);

    public static ServerMessage NoLines => ServerMessage.Of("hr.server.payslip.no-lines", "Dönemde pusula çıkarılacak satır yok.");
}

internal sealed class PayslipService(HrStoreContext context, Modulix.Core.Contracts.Records.IRecordPipeline pipeline, IRecordExportAudit exportAudit) : IPayslipService
{
    private IQueryable<T> Set<T>() where T : class, Modulix.Core.Contracts.Tenancy.ITenantEntity => context.Data.Set<T>().AsNoTracking();

    public async Task<RecordResult<PayslipFile>> LinePdfAsync(Guid lineId, CancellationToken cancellationToken)
    {
        // Boru hattı hem izni (hr.payroll.view) hem şirket kapsamını denetler; görünmeyen satır 404, izinsiz 403.
        RecordResult<RecordData> record = await pipeline.GetAsync(new RecordRef(HrModule.Entities.PayrollLine, lineId), cancellationToken);
        if (!record.IsSuccess)
        {
            return RecordResult<PayslipFile>.Fail(record.Error!);
        }

        PayrollLine? line = await Set<PayrollLine>().SingleOrDefaultAsync(l => l.Id == lineId, cancellationToken);
        PayrollPeriod? period = line is null ? null : await Set<PayrollPeriod>().SingleOrDefaultAsync(p => p.Id == line.PeriodId, cancellationToken);
        if (line is null || period is null)
        {
            return RecordResult<PayslipFile>.Fail(RecordErrorCode.NotFound, PayslipMessages.LineNotFound);
        }

        if (!HasFrozenResults(period))
        {
            return RecordResult<PayslipFile>.Fail(RecordErrorCode.Conflict, PayslipMessages.OnlyLocked);
        }

        IReadOnlyList<PayslipPdfModel> models = await BuildAsync(period, [line], cancellationToken);
        byte[] pdf = PayslipPdf.Render(models, showEmployerCost: true);
        await AuditAsync(1, "line", new Dictionary<string, string> { ["lineId"] = lineId.ToString(), ["periodId"] = period.Id.ToString() }, cancellationToken);
        return RecordResult<PayslipFile>.Ok(new PayslipFile(FileName(period, models[0]), pdf));
    }

    public async Task<RecordResult<PayslipFile>> PeriodPdfAsync(Guid periodId, CancellationToken cancellationToken)
    {
        // Uç nokta dışa aktarma iznini ister; ücret içerdiği için bordro okuma izni de gerekir.
        if (!await context.Access.HasPermissionAsync(HrModule.Permissions.PayrollView, cancellationToken))
        {
            return RecordResult<PayslipFile>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.Record.PermissionDenied);
        }

        RecordResult<RecordData> record = await pipeline.GetAsync(new RecordRef(HrModule.Entities.PayrollPeriod, periodId), cancellationToken);
        if (!record.IsSuccess)
        {
            return RecordResult<PayslipFile>.Fail(record.Error!);
        }

        PayrollPeriod? period = await Set<PayrollPeriod>().SingleOrDefaultAsync(p => p.Id == periodId, cancellationToken);
        if (period is null)
        {
            return RecordResult<PayslipFile>.Fail(RecordErrorCode.NotFound, PayrollMessages.PeriodNotFound);
        }

        if (!HasFrozenResults(period))
        {
            return RecordResult<PayslipFile>.Fail(RecordErrorCode.Conflict, PayslipMessages.OnlyLocked);
        }

        int count = await Set<PayrollLine>().CountAsync(l => l.PeriodId == periodId, cancellationToken);
        if (count == 0)
        {
            return RecordResult<PayslipFile>.Fail(RecordErrorCode.Conflict, PayslipMessages.NoLines);
        }

        if (count > PayslipMessages.BulkLimit)
        {
            return RecordResult<PayslipFile>.Fail(RecordErrorCode.Conflict, PayslipMessages.TooMany);
        }

        List<PayrollLine> lines = await Set<PayrollLine>().Where(l => l.PeriodId == periodId).ToListAsync(cancellationToken);
        IReadOnlyList<PayslipPdfModel> models = await BuildAsync(period, lines, cancellationToken);
        byte[] pdf = PayslipPdf.Render(models, showEmployerCost: true);
        await AuditAsync(models.Count, "period", new Dictionary<string, string> { ["periodId"] = periodId.ToString() }, cancellationToken);
        return RecordResult<PayslipFile>.Ok(new PayslipFile(
            string.Create(CultureInfo.InvariantCulture, $"pusulalar-{period.Year}-{period.Month:00}.pdf"), pdf));
    }

    public async Task<IReadOnlyList<MyPayslipDto>> MineAsync(CancellationToken cancellationToken)
    {
        Guid? employeeId = await MyEmployeeIdAsync(cancellationToken);
        if (employeeId is null)
        {
            return [];
        }

        var rows = await Set<PayrollLine>()
            .Where(l => l.EmployeeId == employeeId)
            .Join(Set<PayrollPeriod>().Where(p => p.Status == PayrollPeriod.Statuses.Locked), l => l.PeriodId, p => p.Id,
                (l, p) => new { l.Id, p.Year, p.Month, l.TotalGross, l.NetPay })
            .OrderByDescending(r => r.Year).ThenByDescending(r => r.Month)
            .ToListAsync(cancellationToken);
        return [.. rows.Select(r => new MyPayslipDto(r.Id, r.Year, r.Month, null, r.TotalGross, r.NetPay))];
    }

    public async Task<RecordResult<PayslipFile>> MyPdfAsync(Guid lineId, CancellationToken cancellationToken)
    {
        // Satır başkasınınki, dönem kilitli değil ya da çalışan kartı yoksa aynı 404: satırın var olduğu sızdırılmaz.
        RecordResult<PayslipFile> notFound = RecordResult<PayslipFile>.Fail(RecordErrorCode.NotFound, PayslipMessages.LineNotFound);
        Guid? employeeId = await MyEmployeeIdAsync(cancellationToken);
        if (employeeId is null)
        {
            return notFound;
        }

        PayrollLine? line = await Set<PayrollLine>().SingleOrDefaultAsync(l => l.Id == lineId && l.EmployeeId == employeeId, cancellationToken);
        PayrollPeriod? period = line is null ? null : await Set<PayrollPeriod>().SingleOrDefaultAsync(p => p.Id == line.PeriodId, cancellationToken);
        if (line is null || period is null || period.Status != PayrollPeriod.Statuses.Locked)
        {
            return notFound;
        }

        IReadOnlyList<PayslipPdfModel> models = await BuildAsync(period, [line], cancellationToken);
        byte[] pdf = PayslipPdf.Render(models, showEmployerCost: false);
        await AuditAsync(1, "own", new Dictionary<string, string> { ["lineId"] = lineId.ToString(), ["periodId"] = period.Id.ToString() }, cancellationToken);
        return RecordResult<PayslipFile>.Ok(new PayslipFile(FileName(period, models[0]), pdf));
    }

    /// <summary>Kilitlenmiş dönemde (kilit sonradan iptal edilse de) satırlar dondurulmuştur; hiç kilitlenmemiş taslak/iptal dönemde yoktur.</summary>
    private static bool HasFrozenResults(PayrollPeriod period) =>
        period.Status == PayrollPeriod.Statuses.Locked || (period.Status == PayrollPeriod.Statuses.Cancelled && period.LockedAt is not null);

    private async Task<Guid?> MyEmployeeIdAsync(CancellationToken cancellationToken)
    {
        Guid? userId = context.CurrentUserId;
        return userId is null
            ? null
            : await Set<Employee>().Where(e => e.UserId == userId).Select(e => (Guid?)e.Id).FirstOrDefaultAsync(cancellationToken);
    }

    private Task AuditAsync(int count, string kind, Dictionary<string, string> filters, CancellationToken cancellationToken) =>
        exportAudit.RecordAsync(HrModule.Entities.PayrollLine, count, filters, new JsonObject { ["payslip"] = kind }, cancellationToken);

    private static string FileName(PayrollPeriod period, PayslipPdfModel model) =>
        string.Create(CultureInfo.InvariantCulture, $"pusula-{period.Year}-{period.Month:00}-{Safe(model.EmployeeNumber)}.pdf");

    private static string Safe(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "calisan" : new string([.. value.Where(char.IsAsciiLetterOrDigit)]) is { Length: > 0 } s ? s : "calisan";

    private async Task<IReadOnlyList<PayslipPdfModel>> BuildAsync(PayrollPeriod period, IReadOnlyList<PayrollLine> lines, CancellationToken cancellationToken)
    {
        List<Guid> lineIds = [.. lines.Select(l => l.Id)];
        List<Guid> employeeIds = [.. lines.Select(l => l.EmployeeId).Distinct()];
        var employees = (await Set<Employee>().Where(e => employeeIds.Contains(e.Id))
            .Join(Set<Person>(), e => e.PersonId, p => p.Id,
                (e, p) => new { e.Id, e.EmployeeNumber, e.JobTitle, e.BusinessUnitId, Name = (p.FirstName + " " + p.LastName).Trim() })
            .ToListAsync(cancellationToken)).ToDictionary(e => e.Id);
        List<PayrollLineItem> items = await Set<PayrollLineItem>().Where(i => lineIds.Contains(i.LineId)).ToListAsync(cancellationToken);
        Dictionary<Guid, string> units = await BusinessUnitNames.PathsAsync(context, employees.Values.Select(e => e.BusinessUnitId), cancellationToken);
        string generatedAt = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(3)).ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
        bool cancelled = period.Status == PayrollPeriod.Statuses.Cancelled;

        return [.. lines
            .Select(l => (Line: l, Employee: employees.GetValueOrDefault(l.EmployeeId)))
            .OrderBy(x => x.Employee?.Name, StringComparer.CurrentCulture)
            .Select(x =>
            {
                PayrollLine l = x.Line;
                return new PayslipPdfModel(
                    null, period.Year, period.Month, cancelled, x.Employee?.Name ?? string.Empty, x.Employee?.EmployeeNumber, x.Employee?.JobTitle,
                    x.Employee?.BusinessUnitId is { } unit ? units.GetValueOrDefault(unit) : null,
                    l.PayableDays, l.WorkedDays, l.PaidLeaveDays, l.UnpaidLeaveDays, l.OvertimeHours, l.MonthlyGross, l.GrossPay,
                    [.. items.Where(i => i.LineId == l.Id && i.Kind == PayrollLineItem.Kinds.Addition).Select(i => new PayslipPdfItem(i.Description, i.Amount))],
                    l.TotalGross, l.SgkBase, l.SgkEmployee, l.UnemploymentEmployee, l.GvBase, l.CumulativeGvBase, l.IncomeTax, l.IncomeTaxExemption,
                    l.StampTax, l.StampTaxExemption,
                    [.. items.Where(i => i.LineId == l.Id && i.Kind == PayrollLineItem.Kinds.Deduction).Select(i => new PayslipPdfItem(i.Description, i.Amount))],
                    l.DeductionsTotal, l.NetPay, l.EmployerCost, generatedAt);
            })];
    }
}
