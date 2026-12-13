using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Sequences;
using Xunit;

namespace Modulix.Modules.Crm.Tests;

public sealed class SequenceScheduleTests
{
    // 2026-12-14 pazartesi.
    private static readonly DateOnly Monday = new(2026, 12, 14);

    [Theory]
    [InlineData(0, "2026-12-14")]
    [InlineData(3, "2026-12-17")]
    [InlineData(7, "2026-12-21")]
    public void Calendar_gun_sayar(int days, string expected) =>
        Assert.Equal(DateOnly.Parse(expected), SequenceSchedule.Due(Monday, days, SalesSequenceDayMode.Calendar));

    [Theory]
    [InlineData(0, "2026-12-14")]
    [InlineData(4, "2026-12-18")]
    [InlineData(5, "2026-12-21")]
    [InlineData(6, "2026-12-22")]
    public void Weekdays_hafta_sonunu_atlar(int days, string expected) =>
        Assert.Equal(DateOnly.Parse(expected), SequenceSchedule.Due(Monday, days, SalesSequenceDayMode.Weekdays));

    [Fact]
    public void Weekdays_cumartesiden_baslayan_sifir_gun_pazartesiye_kayar() =>
        Assert.Equal(new DateOnly(2026, 12, 21), SequenceSchedule.Due(new DateOnly(2026, 12, 19), 0, SalesSequenceDayMode.Weekdays));

    [Fact]
    public void Weekdays_cuma_artisi_bir_gun_pazartesidir() =>
        Assert.Equal(new DateOnly(2026, 12, 21), SequenceSchedule.Due(new DateOnly(2026, 12, 18), 1, SalesSequenceDayMode.Weekdays));

    [Fact]
    public void Negatif_gun_reddedilir() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => SequenceSchedule.Due(Monday, -1, SalesSequenceDayMode.Calendar));

    [Theory]
    [InlineData(0, true)]
    [InlineData(14, true)]
    [InlineData(15, false)]
    [InlineData(-1, false)]
    public void Ertele_en_fazla_14_gun(int offset, bool valid) =>
        Assert.Equal(valid, SequenceRules.IsValidSnooze(Monday, Monday.AddDays(offset)));
}
