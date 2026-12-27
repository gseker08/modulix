using Modulix.Shared.Records;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>
/// Güncellenemeyen kayıtta yazma düğmeleri gizlenir, form salt okunur açılır. Bayrak kuralı birim testle; bileşen test altyapısı olmadığı için
/// ekran bağlantıları kaynak metinden denetlenir.
/// </summary>
public class RecordAllowedScreenTests
{
    [Fact]
    public void Flags_restrict_only_the_record_they_name()
    {
        var closed = Guid.NewGuid();
        var open = Guid.NewGuid();
        var flags = new Dictionary<Guid, RecordAllowedDto>
        {
            [closed] = new(closed, false, false),
            [open] = new(open, true, true),
        };

        Assert.False(RecordAllowed.CanUpdate(flags, closed));
        Assert.False(RecordAllowed.CanDelete(flags, closed));
        Assert.True(RecordAllowed.CanUpdate(flags, open));
        Assert.True(RecordAllowed.CanDelete(flags, open));
    }

    [Fact]
    public void Missing_flags_keep_the_buttons()
    {
        Assert.True(RecordAllowed.CanUpdate(null, Guid.NewGuid()));
        Assert.True(RecordAllowed.CanDelete(new Dictionary<Guid, RecordAllowedDto>(), Guid.NewGuid()));
    }

    [Theory]
    [InlineData("Components/CustomsDeclarationEditor.razor")]
    [InlineData("Components/VehicleEditor.razor")]
    public void Editors_lock_the_form_and_hide_save_when_read_only(string path)
    {
        string source = Source(path);

        Assert.Contains("<LayoutForm ReadOnly=\"ReadOnly\"", source);
        // Her Kaydet düğmesi salt okunur koşulunun içindedir.
        Assert.Equal(Count(source, "type=\"submit\""), Count(source, "@if (!ReadOnly)"));
    }

    [Fact]
    public void The_form_lock_leaves_the_tab_bar_usable()
    {
        string source = Source("Components/LayoutForm.razor");

        Assert.True(source.IndexOf("<TabBar", StringComparison.Ordinal) < source.IndexOf("<fieldset disabled=\"@ReadOnly\">", StringComparison.Ordinal));
    }

    [Fact]
    public void Declaration_delete_and_lines_follow_the_flags()
    {
        Assert.Contains("@if (form.Id is not null && CanDelete)", Source("Components/CustomsDeclarationEditor.razor"));
        Assert.Contains("CanWrite=\"@(Session.Can(WarehouseAccess.DeclarationsWrite) && CanUpdateSelected)\"", Source("Pages/Warehouse/CustomsDeclarations.razor"));
    }

    [Fact]
    public void Vehicle_notes_and_credentials_follow_the_flag()
    {
        Assert.Contains("CanWrite=\"@(Session.Can(FleetAccess.VehiclesWrite) && !ReadOnly)\"", Source("Components/VehicleEditor.razor"));
        Assert.Contains("CanWrite=\"@(Session.Can(FleetAccess.VehiclesWrite) && RecordAllowed.CanUpdate(flags, selected.Id))\"", Source("Pages/Fleet/Vehicles.razor"));
    }

    [Fact]
    public void Sales_target_form_is_locked_and_hides_save_and_delete()
    {
        string source = Source("Pages/Crm/SalesTargets.razor");

        Assert.Contains("<fieldset disabled=\"@FormReadOnly\">", source);
        Assert.Contains("@if (!FormReadOnly)", source);
        Assert.Contains("RecordAllowed.CanDelete(flags, deletable)", source);
    }

    [Theory]
    [InlineData("Components/CargoEditor.razor", "Denied")]
    [InlineData("Components/TripEditor.razor", "Denied")]
    public void Logistics_editors_lock_the_form_and_hide_save_when_denied(string path, string flag)
    {
        string source = Source(path);

        Assert.Contains("<LayoutForm ReadOnly=\"ReadOnly\"", source);
        Assert.Contains("private bool ReadOnly => StatusLocked || Denied;", source);
        // Gönder düğmesi düz button ya da ToolbarButton Submit="true" olabilir; her biri bayrakla gizlenir.
        Assert.Equal(Count(source, "type=\"submit\"") + Count(source, "<ToolbarButton Submit=\"true\""), Count(source, $"@if (!{flag})"));
        // Kilitli kayıtta sorumlu değişikliği de yazmadır.
        Assert.Contains("@if (StatusLocked && !Denied && Record is not null)", source);
    }

    [Fact]
    public void Cargo_list_passes_the_flag_and_delivery_stays_on_permission()
    {
        Assert.Contains("CanUpdate=\"@(selected is null || RecordAllowed.CanUpdate(flags, selected.Id))\"", Source("Components/CargoList.razor"));
        string editor = Source("Components/CargoEditor.razor");
        Assert.Contains("CanWrite=\"@(CanWrite && !Denied)\"", editor);
        Assert.Contains("<DeliveryProofPanel Shipment=\"Record\" CanWrite=\"@Session.Can(LogisticsAccess.ShipmentsWrite)\"", editor);
    }

    [Fact]
    public void Trip_planning_follows_the_trip_flag_while_arrival_and_expenses_stay_open_to_the_driver()
    {
        Assert.Contains("CanUpdate=\"@(selected is null || RecordAllowed.CanUpdate(flags, selected.Id))\"", Source("Pages/Logistics/Trips.razor"));
        string editor = Source("Components/TripEditor.razor");
        Assert.Contains("CanPlan=\"!Denied\"", editor);
        Assert.Contains("<TripExpensesPanel Trip=\"Record\" Lookups=\"Lookups\" CanWrite=\"@Session.Can(LogisticsAccess.ExpensesWrite)\"", editor);
        string stops = Source("Components/TripStopsPanel.razor");
        Assert.Equal(3, Count(stops, "CanWrite && CanPlan"));
        Assert.Contains("CanWrite && InProgress && arrived is null && RecordAllowed.CanUpdate(stopFlags, stop.Id)", stops);
    }

    [Fact]
    public void Employee_card_is_read_only_and_hides_save_when_not_updatable()
    {
        string editor = Source("Components/EmployeeEditor.razor");
        Assert.Contains("<LayoutForm ReadOnly=\"!CanWrite\"", editor);
        Assert.Contains("private bool CanWrite => Session.Can(HrAccess.EmployeesWrite) && (Employee is null || CanUpdate);", editor);
        Assert.Equal(Count(editor, "type=\"submit\""), Count(editor, "@if (CanWrite)\n            {\n                <button type=\"submit\"") + Count(editor, "@if (CanWrite)\n            {\n                <div class=\"form-actions\">"));
        string page = Source("Pages/Hr/Employees.razor");
        Assert.Contains("CanUpdate=\"@(selected is null || RecordAllowed.CanUpdate(flags, selected.Id))\"", page);
        Assert.Contains("var editable = Session.Can(HrAccess.EmployeesWrite) && RecordAllowed.CanUpdate(flags, employee.Id);", page);
    }

    [Fact]
    public void Merged_flags_keep_the_earlier_ones_when_the_second_query_fails()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var current = new Dictionary<Guid, RecordAllowedDto> { [first] = new(first, false, false) };

        Assert.Same(current, RecordAllowed.Merge(current, null));
        var merged = RecordAllowed.Merge(current, new Dictionary<Guid, RecordAllowedDto> { [second] = new(second, false, false) });
        Assert.False(RecordAllowed.CanUpdate(merged, first));
        Assert.False(RecordAllowed.CanUpdate(merged, second));
    }

    private static int Count(string source, string value) => source.Split(value).Length - 1;

    private static string Source(string path)
    {
        string relative = "src/Modulix.Web/" + path;
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, relative)))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(directory!.FullName, relative)).ReplaceLineEndings("\n");
    }
}
