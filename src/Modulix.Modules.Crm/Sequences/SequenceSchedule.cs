using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Sequences;

/// <summary>
/// Satış sırası vade hesabı (saf, veritabanına dokunmaz): bekleme günü takvim günü ya da hafta içi olarak sayılır; resmi tatil yoktur.
/// Hafta içi modunda hafta sonuna denk gelen vade bir sonraki pazartesiye kayar.
/// </summary>
public static class SequenceSchedule
{
    public static DateOnly Due(DateOnly from, int waitDays, string dayMode)
    {
        if (waitDays < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(waitDays));
        }

        if (dayMode != SalesSequenceDayMode.Weekdays)
        {
            return from.AddDays(waitDays);
        }

        DateOnly date = from;
        int remaining = waitDays;
        while (remaining > 0)
        {
            date = date.AddDays(1);
            if (IsWeekday(date))
            {
                remaining--;
            }
        }

        // Başlangıç (ya da 0 gün bekleme) hafta sonuna denk geliyorsa pazartesiye kayar.
        while (!IsWeekday(date))
        {
            date = date.AddDays(1);
        }

        return date;
    }

    private static bool IsWeekday(DateOnly date) => date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);
}
