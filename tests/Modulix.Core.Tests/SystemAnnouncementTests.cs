using Modulix.Core.Announcements;

namespace Modulix.Core.Tests;

/// <summary>ADR-0073: duyuru durum geçişleri, kilitli alanlar, doğrulama ve güncel/geçmiş sınırı.</summary>
public class SystemAnnouncementTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 30, 45, TimeSpan.Zero);

    private static SystemAnnouncementContent Content() => new(
        "Planlı bakım", "Sistem bir saat kapalı olacak.", SystemAnnouncementKind.Maintenance, SystemAnnouncementTargetKind.All, null, [],
        SystemAnnouncementAudience.AllUsers, null, null, ShowBanner: true, IsDismissible: true, SendEmail: false);

    [Fact]
    public void Draft_is_published_once_and_then_withdrawn()
    {
        SystemAnnouncement announcement = SystemAnnouncement.CreateDraft(Content(), Now);
        Assert.Equal((SystemAnnouncementStatus.Draft, 1), (announcement.Status, announcement.Version));
        Assert.False(announcement.IsCurrent(Now));
        Assert.Throws<InvalidOperationException>(announcement.Withdraw);

        announcement.Publish(Now);

        // Boş başlangıç "şimdi"dir; dakikaya yuvarlanır.
        Assert.Equal(new DateTimeOffset(2026, 12, 22, 10, 30, 0, TimeSpan.Zero), announcement.StartsAt);
        Assert.True(announcement.IsCurrent(Now));
        Assert.Throws<InvalidOperationException>(() => announcement.Publish(Now));

        announcement.Withdraw();
        Assert.Equal((SystemAnnouncementStatus.Withdrawn, 3), (announcement.Status, announcement.Version));
        Assert.False(announcement.IsStarted(Now));
        Assert.Throws<InvalidOperationException>(() => announcement.Update(Content()));
        Assert.Throws<InvalidOperationException>(() => announcement.Publish(Now));
    }

    [Fact]
    public void Current_and_past_split_exactly_at_the_end_and_future_start_is_neither()
    {
        SystemAnnouncement announcement = SystemAnnouncement.CreateDraft(Content() with { StartsAt = Now, EndsAt = Now.AddHours(1) }, Now);
        announcement.Publish(Now);

        Assert.False(announcement.IsStarted(Now.AddTicks(-1)));
        Assert.True(announcement.IsCurrent(Now));
        Assert.True(announcement.IsCurrent(Now.AddHours(1).AddTicks(-1)));
        Assert.False(announcement.IsCurrent(Now.AddHours(1)));
        Assert.True(announcement.IsPast(Now.AddHours(1)));
    }

    [Fact]
    public void Publishing_needs_an_end_after_the_start_and_in_the_future()
    {
        Assert.Equal(
            SystemAnnouncementError.EndsBeforeStart,
            SystemAnnouncement.CreateDraft(Content() with { EndsAt = Now.AddHours(-1) }, Now).PublishProblem(Now));
        Assert.Equal(
            SystemAnnouncementError.EndsInPast,
            SystemAnnouncement.CreateDraft(Content() with { StartsAt = Now.AddHours(-3), EndsAt = Now.AddHours(-1) }, Now).PublishProblem(Now));
    }

    [Fact]
    public void Published_announcement_locks_target_audience_start_and_email_but_not_the_text()
    {
        Guid tenant = Guid.NewGuid();
        SystemAnnouncementContent original = Content() with { TargetKind = SystemAnnouncementTargetKind.Selected, TargetTenantIds = [tenant] };
        SystemAnnouncement announcement = SystemAnnouncement.CreateDraft(original, Now);
        Assert.Empty(announcement.LockedChanges(original with { TargetKind = SystemAnnouncementTargetKind.All }, [tenant]));
        announcement.Publish(Now);

        Assert.Equal(
            ["audience", "sendEmail", "startsAt", "targetTenantIds"],
            announcement.LockedChanges(
                original with
                {
                    TargetTenantIds = [Guid.NewGuid()],
                    Audience = SystemAnnouncementAudience.Administrators,
                    StartsAt = Now.AddDays(1),
                    SendEmail = true,
                },
                [tenant]).Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["targetKind"], announcement.LockedChanges(original with { TargetKind = SystemAnnouncementTargetKind.All }, [tenant]).Keys);

        SystemAnnouncementContent edited = original with { Title = "Yeni başlık", Kind = SystemAnnouncementKind.Outage, EndsAt = Now.AddDays(1), ShowBanner = false };
        Assert.Empty(announcement.LockedChanges(edited, [tenant]));
        announcement.Update(edited);
        Assert.Equal(("Yeni başlık", SystemAnnouncementKind.Outage, false), (announcement.Title, announcement.Kind, announcement.ShowBanner));
    }

    [Fact]
    public void Validation_reports_each_field_and_normalization_clears_foreign_target_fields()
    {
        Dictionary<string, SystemAnnouncementError> errors = (Content() with
        {
            Title = " ",
            Body = new string('a', SystemAnnouncement.BodyMaxLength + 1),
            Kind = 0,
            Audience = 0,
            TargetKind = SystemAnnouncementTargetKind.Selected,
            StartsAt = Now,
            EndsAt = Now,
        }).Normalize().Validate();

        Assert.Equal(["audience", "body", "endsAt", "kind", "targetTenantIds", "title"], errors.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(SystemAnnouncementError.TitleTooLong, (Content() with { Title = new string('a', 201) }).Validate()["title"]);
        Assert.Equal(SystemAnnouncementError.TitleInvalid, (Content() with { Title = "a\nBcc: x" }).Validate()["title"]);
        Assert.Equal(
            SystemAnnouncementError.ModuleRequired,
            (Content() with { TargetKind = SystemAnnouncementTargetKind.Module, ModuleKey = " " }).Normalize().Validate()["moduleKey"]);

        SystemAnnouncementContent normalized = (Content() with { ModuleKey = "crm", TargetTenantIds = [Guid.NewGuid()], Body = "a\r\nb" }).Normalize();
        Assert.Null(normalized.ModuleKey);
        Assert.Empty(normalized.TargetTenantIds);
        Assert.Equal("a\nb", normalized.Body);
    }
}
