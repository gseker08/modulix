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
