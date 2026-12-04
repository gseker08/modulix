using System.Reflection;
using Modulix.Core.Contracts.Reporting;
using Modulix.Core.Modules;
using Modulix.Modules.Hr.Domain;
using Modulix.Modules.Hr.Records;
using Modulix.Modules.Hr.Reporting;

namespace Modulix.Modules.Hr.Tests;

/// <summary>ADR-0054 dilim 4b: İK veri kümeleri katalog doğrulamasından geçer; departman çalışan kartından, ekip kullanıcıdan gelir.</summary>
public class HrReportDatasetsTests
{
    private static DatasetDefinition Leave => HrReportDatasets.Reporting.Datasets.Single(d => d.Key == "hr.leave-requests");

    private static DatasetDefinition Expense => HrReportDatasets.Reporting.Datasets.Single(d => d.Key == "hr.expense-claims");

    private static HashSet<string> Names(object store, string property) =>
        ((System.Collections.IEnumerable)store.GetType().GetProperty(property, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)!.GetValue(store)!)
            .Cast<object>().Select(f => (string)f.GetType().GetProperty("Name")!.GetValue(f)!).ToHashSet();

    [Fact]
    public void Catalog_accepts_both_datasets_with_their_ready_reports()
    {
        var catalog = ModuleCatalog.Create(new HrModule());

        Assert.Equal(HrModule.Entities.LeaveRequest, catalog.FindDataset("hr.leave-requests")!.Value.Dataset.EntityKey);
        Assert.Equal(HrModule.Entities.ExpenseClaim, catalog.FindDataset("hr.expense-claims")!.Value.Dataset.EntityKey);
        Assert.Equal(2, Leave.ReadyReports.Count);
        Assert.Single(Expense.ReadyReports);
    }

    [Fact]
    public void Unit_columns_come_from_the_employee_card_and_the_team_from_the_employee_user()
    {
        foreach (var dataset in new[] { Leave, Expense })
        {
            var unit = dataset.Columns.Single(c => c.Field == "employeeUnit");
            Assert.Equal(DatasetColumnKind.BusinessUnit, unit.Kind);
            Assert.Null(unit.DerivedFrom);
            Assert.Equal("employeeUnitId", unit.StoreFilter);
            Assert.Equal(1, dataset.Columns.Single(c => c.Field == "employeeTopUnit").RollUpToDepth);
            Assert.Equal("employeeUserId", dataset.Columns.Single(c => c.Field == "employeeTeam").DerivedFrom);
        }
    }

    [Fact]
    public void Store_filters_and_fields_exist_in_the_record_stores()
    {
        var checks = new (DatasetDefinition Dataset, object Store)[] { (Leave, new LeaveRequestRecordStore(null!)), (Expense, new ExpenseClaimRecordStore(null!)) };
        foreach (var (dataset, store) in checks)
        {
            var filters = (System.Collections.IDictionary)store.GetType().GetProperty("Filters", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)!.GetValue(store)!;
            var fields = Names(store, "Fields");
            Assert.True(filters.Contains("employeeUnitId"));
            Assert.Contains("employeeUnitId", fields);

            foreach (var column in dataset.Columns)
            {
                foreach (var name in new[] { column.StoreFilter, column.StoreFilterFrom, column.StoreFilterTo }.OfType<string>())
                {
                    Assert.True(filters.Contains(name), $"'{name}' süzgeci ({column.Field}) depoda yok.");
                }

                var source = column.Field switch { "employeeUnit" => "employeeUnitId", "employeeTopUnit" => "employeeUnitId", _ => column.Field };
                Assert.True(column.DerivedFrom is not null || fields.Contains(source), $"'{column.Field}' kayıt alanı değil.");
            }
        }
    }

    [Fact]
    public void Status_options_cover_every_domain_value()
    {
        var options = (DatasetDefinition d, string f) => d.Columns.Single(c => c.Field == f).Options!.Select(o => o.Key).Order().ToList();

        Assert.Equal(LeaveRequest.Statuses.All.Order(), options(Leave, "status"));
        Assert.Equal(ExpenseClaim.Statuses.All.Order(), options(Expense, "status"));
        Assert.Equal(new[] { "annual", "excuse", "sick", "unpaid" }, options(Leave, "leaveCategory"));
    }
}
