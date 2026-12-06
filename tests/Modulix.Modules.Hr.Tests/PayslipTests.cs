using Modulix.Core.Contracts.Modules;
using Modulix.Core.Modules;
using Modulix.Modules.Hr.Endpoints;

namespace Modulix.Modules.Hr.Tests;

/// <summary>ADR-0063 dilim 2: pusula PDF'i ve bordro izinlerinin ".read" sızıntısına karşı kuralları (veritabanı gerektirmez).</summary>
public class PayslipTests
{
    private static PayslipPdfModel Model(bool cancelled = false) => new(
        "Örnek A.Ş.", 2026, 1, cancelled, "Bora Asgari", "B-1", "Uzman", "Merkez › Finans",
        30m, 28m, 2m, 0m, 0m, 33030m, 33030m, [new PayslipPdfItem("Prim", 1000m)], 34030m, 34030m, 4764.2m, 340.3m, 28925.5m, 28925.5m,
        4000m, 4000m, 250m, 250m, [new PayslipPdfItem("Avans", 500m)], 500m, 28075.5m, 41000m, "05.12.2026 10:00");

    [Fact]
    public void Payslip_pdf_is_a_non_empty_pdf_for_one_and_many_payslips()
    {
        byte[] single = PayslipPdf.Render(Model(), showEmployerCost: false);
        Assert.True(single.Length > 0);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(single, 0, 4));

        byte[] many = PayslipPdf.Render([Model(), Model(cancelled: true), Model()], showEmployerCost: true);
        Assert.Equal("%PDF", System.Text.Encoding.ASCII.GetString(many, 0, 4));
        Assert.True(many.Length > single.Length);
    }

    [Fact]
    public void Employer_cost_flag_changes_the_document()
    {
        byte[] without = PayslipPdf.Render(Model(), showEmployerCost: false);
        byte[] with = PayslipPdf.Render(Model(), showEmployerCost: true);
        Assert.NotEqual(without.Length, with.Length);
    }

    [Fact]
    public void Payroll_permissions_never_end_with_read_so_they_stay_out_of_read_only_and_support_roles()
    {
        IModule hr = new HrModule();
        Assert.DoesNotContain(hr.Permissions, p => p.Key.StartsWith("hr.payroll.", StringComparison.Ordinal) && p.Key.EndsWith(".read", StringComparison.Ordinal));
        Assert.Contains(hr.Permissions, p => p.Key == HrModule.Permissions.PayrollOwnPayslips);

        var templates = ModuleCatalog.Create(hr).TemplatesFor(new HashSet<string> { "hr" });
        RoleTemplate readOnly = templates.Single(t => t.Key == ModuleCatalog.ReadOnlyTemplateKey);
        Assert.DoesNotContain(readOnly.Permissions, p => p.StartsWith("hr.payroll.", StringComparison.Ordinal));
        Assert.NotEmpty(readOnly.Permissions);

        string[] own = ["hr.staff", "hr.manager"];
        Assert.All(own, key => Assert.Contains(HrModule.Permissions.PayrollOwnPayslips, templates.Single(t => t.Key == key).Permissions));
        Assert.DoesNotContain(templates.Where(t => !own.Contains(t.Key) && t.Key != "hr.payroll-specialist"),
            t => t.Permissions.Contains(HrModule.Permissions.PayrollOwnPayslips));
    }
}
