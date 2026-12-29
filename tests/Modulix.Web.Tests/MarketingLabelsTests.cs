using System.Text.Json;
using Modulix.Web.Services;

namespace Modulix.Web.Tests;

/// <summary>
/// ADR-0034 (dilim 13): Pazarlama modülünün etiket tabloları (<see cref="MarketingLabels"/>) sözlükten okunur. Sözlük yüklenmemişken kaynak
/// (Türkçe) metin gösterilir; testler her kaynak satırının üç sözlükte karşılığı olduğunu ve Türkçe sözlüğün kaynakla aynı kaldığını denetler.
/// </summary>
public class MarketingLabelsTests
{
    private static Dictionary<string, string> Dictionary(string language)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "src", "Modulix.Core", "Localization", "Texts", "tr.json")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        var path = Path.Combine(directory!.FullName, "src", "Modulix.Core", "Localization", "Texts", $"{language}.json");
        return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))!;
    }

    // Sözlük testte yüklenmediği için tablolar kaynak metni döndürür.
    private static IEnumerable<(string Group, IReadOnlyList<(string Key, string Label)> Rows)> Tables() =>
    [
        (MarketingLabels.TargetGroup, MarketingLabels.Targets),
        (MarketingLabels.KindGroup, MarketingLabels.Kinds),
        (MarketingLabels.StatusGroup, MarketingLabels.Statuses),
        (MarketingLabels.JourneyStatusGroup, MarketingLabels.JourneyStatuses),
        (MarketingLabels.JourneyReentryGroup, MarketingLabels.JourneyReentryPolicies),
        (MarketingLabels.EnrollmentStatusGroup, MarketingLabels.EnrollmentStatuses),
        (MarketingLabels.EnrollmentReasonGroup, MarketingLabels.EnrollmentReasons),
        (MarketingLabels.JourneyExitReasonGroup, MarketingLabels.JourneyExitReasons),
        (MarketingLabels.JourneySkipGroup, MarketingLabels.JourneySkipReasons),
        (MarketingLabels.OperatorGroup, MarketingLabels.Operators),
        (MarketingLabels.ResponseKindGroup, MarketingLabels.ResponseKinds),
        (MarketingLabels.ResponseStatusGroup, MarketingLabels.ResponseStatuses),
        (MarketingLabels.ChannelGroup, MarketingLabels.Channels),
        (MarketingLabels.CampaignStatusGroup, MarketingLabels.CampaignStatuses),
        (MarketingLabels.CampaignTypeGroup, MarketingLabels.CampaignTypeList),
        (MarketingLabels.RecipientRuleGroup, MarketingLabels.RecipientRules),
        (MarketingLabels.RoleGroup, MarketingLabels.Roles),
        (MarketingLabels.ReasonGroup, MarketingLabels.Reasons),
        (MarketingLabels.RunStatusGroup, MarketingLabels.RunStatuses),
        (MarketingLabels.DeliveryStatusGroup, MarketingLabels.DeliveryStatuses),
        (MarketingLabels.DeliveryCodeGroup, MarketingLabels.DeliveryCodes),
        (MarketingLabels.ActivityChannelGroup, MarketingLabels.ActivityChannels),
        (MarketingLabels.ActivityKindGroup, MarketingLabels.ActivityKinds),
        (MarketingLabels.ActivityPriorityGroup, MarketingLabels.ActivityPriorities),
        (MarketingLabels.ActivityStatusGroup, MarketingLabels.ActivityStatuses),
        (MarketingLabels.ActivityOutcomeGroup, MarketingLabels.ActivityOutcomes),
        (MarketingLabels.ActivitySkipGroup, MarketingLabels.ActivitySkipReasons),
        (MarketingLabels.RecipientStatusGroup, MarketingLabels.RecipientStatuses),
    ];

    [Theory]
    [InlineData("tr")]
    [InlineData("en")]
    [InlineData("az")]
    public void Every_table_row_has_a_text_in_each_language(string language)
    {
        var texts = Dictionary(language);
        var missing = Tables()
            .SelectMany(t => t.Rows.Select(r => MarketingLabels.KeyOf(t.Group, r.Key)))
            .Append("marketing.nullNote")
            .Where(k => !texts.TryGetValue(k, out var text) || string.IsNullOrWhiteSpace(text))
            .ToList();

        Assert.True(missing.Count == 0, string.Join(Environment.NewLine, missing));
    }

    [Fact]
    public void Turkish_dictionary_matches_the_source_labels()
    {
        var texts = Dictionary("tr");
        var different = Tables()
            .SelectMany(t => t.Rows.Select(r => (Key: MarketingLabels.KeyOf(t.Group, r.Key), r.Label)))
            .Append((Key: "marketing.nullNote", Label: MarketingLabels.NullNote))
            .Where(r => texts[r.Key] != r.Label)
            .Select(r => $"{r.Key}: {texts[r.Key]} != {r.Label}")
            .ToList();

        Assert.True(different.Count == 0, string.Join(Environment.NewLine, different));
    }

    [Fact]
    public void Turkish_labels_do_not_use_the_word_lead()
    {
        Assert.DoesNotContain(Tables().SelectMany(t => t.Rows), r => r.Label.Contains("Lead", StringComparison.Ordinal));
        Assert.Equal("Müşteri adayı", MarketingLabels.Label(MarketingLabels.Targets, "Lead"));
    }

    [Fact]
    public void Lookups_return_the_source_text_for_known_keys_and_the_key_otherwise()
    {
        Assert.Equal("eşittir", MarketingLabels.Operator("eq"));
        Assert.Equal("xyz", MarketingLabels.Operator("xyz"));
        Assert.Equal("Görüşme talebi", MarketingLabels.ResponseKind("MeetingRequest"));
        Assert.Equal("Müşteri adayına dönüştü", MarketingLabels.ResponseStatus("Converted"));
        Assert.Equal("Odd", MarketingLabels.ResponseStatus("Odd"));
        Assert.Equal("Sağlayıcıya kabul edildi", MarketingLabels.DeliveryStatus("Accepted"));
        Assert.Equal("Günlük ileti sınırı doldu", MarketingLabels.DeliveryReason("frequency-limit"));
        Assert.Equal("Engelli: elle engellenmiş", MarketingLabels.DeliveryReason("suppressed:manual"));
        Assert.Equal("bilinmeyen-kod", MarketingLabels.Reason("bilinmeyen-kod"));
        Assert.Equal("Uygun", MarketingLabels.RecipientStatus("Eligible"));
        Assert.Equal("Alıcı yok", MarketingLabels.RecipientStatus("Other"));
        Assert.Equal("marketing.reason.suppressed-hard-bounce", MarketingLabels.KeyOf(MarketingLabels.ReasonGroup, "suppressed:hard-bounce"));
        Assert.Equal("crm.role.purchasing", MarketingLabels.KeyOf(MarketingLabels.RoleGroup, "Purchasing"));
    }

    [Fact]
    public void A_stable_exit_reason_code_is_translated_and_a_manual_reason_is_shown_as_typed()
    {
        Assert.Equal("Abonelikten çıktı", MarketingLabels.EnrollmentReason("unsubscribed"));
        Assert.Equal("Çıkış koşulu sağlandı", MarketingLabels.EnrollmentReason("exit-condition"));
        Assert.Equal("Müşteri aradı, istemiyor", MarketingLabels.EnrollmentReason("Müşteri aradı, istemiyor"));
    }

    [Fact]
    public void Enrollment_badges_separate_active_completed_and_exited()
    {
        Assert.Equal(3, new[] { "Active", "Completed", "Exited" }.Select(MarketingLabels.EnrollmentBadge).Distinct().Count());
    }

    [Fact]
    public void A_journey_skip_code_falls_back_to_the_consent_reasons_and_then_to_the_code_itself()
    {
        Assert.Equal("Günlük ileti sınırı doldu", MarketingLabels.JourneySkipReason("frequency-limit"));
        Assert.Equal(MarketingLabels.Reason("denied"), MarketingLabels.JourneySkipReason("denied"));
        Assert.Equal("yeni-kod", MarketingLabels.JourneySkipReason("yeni-kod"));
    }

    [Fact]
    public void The_manual_exit_group_in_the_report_is_labelled()
    {
        Assert.Equal("Elle çıkarıldı", MarketingLabels.JourneyExitReason("manual"));
    }
}
