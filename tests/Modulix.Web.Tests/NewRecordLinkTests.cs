using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>Kayıt detayındaki "+" (yeni kayıt, 28.12.2026). Bileşen test altyapısı olmadığı için bağlantı kaynak metinden denetlenir.</summary>
public sealed class NewRecordLinkTests
{
    private const string Record = "crm/teklifler/6f9619ff-8b86-d011-b42d-00cf4fc964ff";

    [Fact]
    public void Going_from_a_record_to_the_new_page_rebuilds_the_page()
    {
        var key = new NewRecordPageKey();
        int onRecord = key.For(Record);

        Assert.NotEqual(onRecord, key.For("crm/teklifler/yeni"));
    }

    [Fact]
    public void Going_back_from_the_new_page_to_the_same_record_rebuilds_the_page()
    {
        var key = new NewRecordPageKey();
        key.For(Record);
        int onNew = key.For("crm/teklifler/yeni");

        Assert.NotEqual(onNew, key.For(Record));
    }

    [Fact]
    public void Going_from_a_record_to_another_record_of_the_same_list_rebuilds_the_page()
    {
        var key = new NewRecordPageKey();
        int onRecord = key.For(Record);

        Assert.NotEqual(onRecord, key.For("crm/teklifler/11111111-1111-1111-1111-111111111111"));
    }

    [Fact]
    public void Saving_on_the_new_page_keeps_the_page()
    {
        var key = new NewRecordPageKey();
        key.For(Record);
        int onNew = key.For("crm/teklifler/yeni");

        Assert.Equal(onNew, key.For("crm/teklifler/11111111-1111-1111-1111-111111111111"));
    }

    [Theory]
    [InlineData("crm/teklifler/yeni", Record)]
    [InlineData(Record, Record + "?sekme=2")]
    [InlineData("crm/teklifler", "crm/teklifler/yeni")]
    [InlineData(Record, "sozlesmeler/yeni")]
    public void Other_navigations_keep_the_page(string from, string to)
    {
        var key = new NewRecordPageKey();
        int before = key.For(from);

        Assert.Equal(before, key.For(to));
    }

    [Fact]
    public void The_link_is_an_icon_only_anchor_named_by_its_title()
    {
        string source = File.ReadAllText(Path.Combine(WebDirectory(), "Components", "NewRecordLink.razor"));

        Assert.Contains("<a class=\"btn btn-icon record-action\" href=\"@Href\" title=\"@Title\" aria-label=\"@Title\"><AppIcon Name=\"plus\" Size=\"18\" /></a>", source);
        Assert.DoesNotContain("btn-primary", source);
    }

    private static string WebDirectory()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Modulix.slnx")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(directory!.FullName, "src", "Modulix.Web");
    }
}
