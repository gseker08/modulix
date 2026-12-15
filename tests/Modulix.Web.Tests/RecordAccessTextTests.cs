using Modulix.Shared.Crm;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>Erişimi yönet penceresinin saf mantığı: hak bayrağı çevirisi ve neden anahtarı (ADR-0069).</summary>
public class RecordAccessTextTests
{
    private static HashSet<string> TurkishKeys()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "src", "Modulix.Core", "Localization", "Texts", "tr.json")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        string path = Path.Combine(directory!.FullName, "src", "Modulix.Core", "Localization", "Texts", "tr.json");
        return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))!.Keys.ToHashSet();
    }

    [Fact]
    public void Read_stays_on_when_a_right_is_turned_off()
    {
        int rights = RecordAccessText.Set(RecordShareRightsDto.Read, RecordShareRightsDto.Update, true);
        Assert.Equal(RecordShareRightsDto.Read | RecordShareRightsDto.Update, rights);

        Assert.Equal(RecordShareRightsDto.Read, RecordAccessText.Set(rights, RecordShareRightsDto.Update, false));
        Assert.Equal(RecordShareRightsDto.Read, RecordAccessText.Set(RecordShareRightsDto.Read, RecordShareRightsDto.Read, false));
        Assert.True(RecordAccessText.Has(rights, RecordShareRightsDto.Update));
        Assert.False(RecordAccessText.Has(rights, RecordShareRightsDto.Share));
    }

    [Fact]
    public void Every_right_and_reason_has_a_turkish_text()
    {
        var keys = TurkishKeys();
        foreach (int right in RecordAccessText.Rights)
        {
            Assert.Contains(RecordAccessText.RightKey(right)!, keys);
        }

        Assert.Null(RecordAccessText.RightKey(1024));
        foreach (string reason in new[]
        {
            RecordAccessReasonDto.OwnerScope, RecordAccessReasonDto.ShareDirect, RecordAccessReasonDto.ShareTeam,
            RecordAccessReasonDto.PermissionMissing, RecordAccessReasonDto.OutOfScope, RecordAccessReasonDto.CompanyScope,
            RecordAccessReasonDto.LicenseReadOnly,
        })
        {
            Assert.Contains(RecordAccessText.ReasonKey(reason), keys);
            Assert.NotEqual("crm.share.reason.unknown", RecordAccessText.ReasonKey(reason));
        }

        Assert.Equal("crm.share.reason.unknown", RecordAccessText.ReasonKey("yeni-neden"));
        Assert.Contains("crm.share.reason.unknown", keys);
    }
}
