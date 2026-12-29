using System.Globalization;
using System.Text;
using Modulix.Core.Hosting;
using Modulix.Modules.Support.Lifecycle;

namespace Modulix.Modules.Support.Endpoints;

/// <summary>Rapor özetini <c>section,measure,key,value</c> satırlarına döker. Süreler dakikadır; hesaplanamayan değer boş hücredir.</summary>
internal static class ReportCsv
{
    public static string Write(ReportOverview report)
    {
        var csv = new StringBuilder().AppendLine("section,measure,key,value");

        void Add(string section, string measure, string key, object? value) => csv.AppendLine(string.Join(
            ',', CsvText.Escape(section), CsvText.Escape(measure), CsvText.Escape(key), CsvText.Escape(Text(value))));

        void Counts(string section, string measure, IEnumerable<CountItem> items)
        {
            foreach (var item in items)
            {
                Add(section, measure, item.Key, item.Count);
            }
        }

        void Duration(string measure, DurationStats stats)
        {
            Add("times", measure, "count", stats.Count);
            Add("times", measure, "mean", stats.Mean);
            Add("times", measure, "median", stats.Median);
            Add("times", measure, "p90", stats.P90);
            Add("times", measure, "p95", stats.P95);
            Add("times", measure, "min", stats.Min);
            Add("times", measure, "max", stats.Max);
        }

        Add("meta", "period", "from", report.Meta.From);
        Add("meta", "period", "to", report.Meta.To);
        Add("meta", "period", "granularity", report.Meta.Granularity);
        Add("meta", "period", "truncated", report.Meta.Truncated ? "true" : "false");

        Add("volume", "created", "total", report.Volume.Total);
        foreach (var point in report.Volume.Series)
        {
            Add("volume", "series", Text(point.Bucket), point.Created);
        }

        Counts("volume", "status", report.Volume.ByStatus);
        Counts("volume", "type", report.Volume.ByType);
        Counts("volume", "channel", report.Volume.ByChannel);
        Counts("volume", "priority", report.Volume.ByPriority);

        Add("backlog", "open", "total", report.Backlog.Open);
        Add("backlog", "open", "unassigned", report.Backlog.Unassigned);
        Add("backlog", "open", "oldestDays", report.Backlog.OldestDays);
        foreach (var bucket in report.Backlog.Buckets)
        {
            Add("backlog", "age", bucket.Key, bucket.Count);
        }

        Duration("firstResponseCalendar", report.Times.FirstResponseCalendar);
        Duration("firstResponseBusiness", report.Times.FirstResponseBusiness);
        Duration("resolutionCalendar", report.Times.ResolutionCalendar);
        Duration("resolutionBusiness", report.Times.ResolutionBusiness);
        Add("times", "notYet", "responded", report.Times.NotYetResponded);
        Add("times", "notYet", "resolved", report.Times.NotYetResolved);

        foreach (var sla in report.Sla)
        {
            Add("sla", sla.Metric, "met", sla.Counts.Met);
            Add("sla", sla.Metric, "missed", sla.Counts.Missed);
            Add("sla", sla.Metric, "breached", sla.Counts.Breached);
            Add("sla", sla.Metric, "inProgress", sla.Counts.InProgress);
            Add("sla", sla.Metric, "cancelled", sla.Counts.Cancelled);
            Add("sla", sla.Metric, "compliancePercent", sla.CompliancePercent);
        }

        Add("reopen", "reopen", "resolved", report.Reopen.Resolved);
        Add("reopen", "reopen", "reopened", report.Reopen.Reopened);
        Add("reopen", "reopen", "ratePercent", report.Reopen.RatePercent);
        Add("reopen", "reopen", "totalReopens", report.Reopen.TotalReopens);

        Add("csat", "survey", "sent", report.Csat.Sent);
        Add("csat", "survey", "notSent", report.Csat.NotSent);
        Add("csat", "survey", "answered", report.Csat.Answered);
        Add("csat", "survey", "responseRatePercent", report.Csat.ResponseRatePercent);
        Add("csat", "survey", "averageRating", report.Csat.AverageRating);
        Add("csat", "survey", "low", report.Csat.Low);
        Counts("csat", "rating", report.Csat.Distribution);

        if (report.Comparison is { } previous)
        {
            Add("previous", "period", "from", previous.PreviousFrom);
            Add("previous", "period", "to", previous.PreviousTo);
            Add("previous", "created", "total", previous.Created);
            Add("previous", "firstResponseCalendar", "median", previous.FirstResponseMedianMinutes);
            Add("previous", "resolutionCalendar", "median", previous.ResolutionMedianMinutes);
            Add("previous", "Resolution", "compliancePercent", previous.ResolutionCompliancePercent);
            Add("previous", "survey", "averageRating", previous.AverageRating);
        }

        return csv.ToString();
    }

    private static string Text(object? value) => value switch
    {
        null => string.Empty,
        DateOnly day => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };
}
