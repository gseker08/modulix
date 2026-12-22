using Modulix.Core.Jobs;

namespace Modulix.Core.Tests;

public class JobHistoryRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 10, 0, 0, TimeSpan.Zero);

    private static JobRunReport Report(
        JobRunStatus status, ModuleJobTrigger trigger = ModuleJobTrigger.Scheduled, int? processed = null, bool summary = false, string? code = null, DateTimeOffset? at = null) =>
        new("x.job", at ?? Now, 5, status, trigger, processed, summary, code, null);

    private static JobStateSnapshot State(JobRunStatus? status, string? code = null, DateTimeOffset? lastRunAt = null) => new(status, code, lastRunAt ?? Now.AddSeconds(-10));

    [Fact]
    public void Idle_success_writes_no_run_and_updates_state_at_most_once_a_minute()
    {
        var recent = JobHistoryRules.Decide(Report(JobRunStatus.Completed), State(JobRunStatus.Completed), null);
        Assert.Equal(new JobHistoryDecision(false, false), recent);

        var stale = JobHistoryRules.Decide(Report(JobRunStatus.Completed), State(JobRunStatus.Completed, lastRunAt: Now.AddMinutes(-2)), null);
        Assert.Equal(new JobHistoryDecision(false, true), stale);

        var first = JobHistoryRules.Decide(Report(JobRunStatus.Completed), null, null);
        Assert.Equal(new JobHistoryDecision(false, true), first);
    }

    [Fact]
    public void Work_failure_and_manual_runs_write_a_row()
    {
        Assert.True(JobHistoryRules.Decide(Report(JobRunStatus.Completed, processed: 3), State(JobRunStatus.Completed, lastRunAt: Now.AddMinutes(-1)), null).WriteRun);
        Assert.True(JobHistoryRules.Decide(Report(JobRunStatus.Completed, summary: true), State(JobRunStatus.Completed, lastRunAt: Now.AddMinutes(-1)), null).WriteRun);
        Assert.False(JobHistoryRules.Decide(Report(JobRunStatus.Completed, processed: 0), State(JobRunStatus.Completed), null).WriteRun);
        Assert.True(JobHistoryRules.Decide(Report(JobRunStatus.Completed, ModuleJobTrigger.Manual), State(JobRunStatus.Completed), null).WriteRun);
        Assert.True(JobHistoryRules.Decide(Report(JobRunStatus.Locked, ModuleJobTrigger.Manual), State(JobRunStatus.Locked), null).WriteRun);
    }

    [Fact]
    public void Busy_queue_job_rows_are_sampled_not_written_every_turn()
    {
        // Kuyruk işi 5 sn'de bir iş yapıyor: 30 sn dolmadan ikinci satır yazılmaz, durum değişimi ya da süre dolunca yazılır.
        Assert.False(JobHistoryRules.Decide(Report(JobRunStatus.Completed, processed: 3), State(JobRunStatus.Completed, lastRunAt: Now.AddSeconds(-5)), null).WriteRun);
        Assert.True(JobHistoryRules.Decide(Report(JobRunStatus.Completed, processed: 3), State(JobRunStatus.Completed, lastRunAt: Now.AddSeconds(-31)), null).WriteRun);
        Assert.True(JobHistoryRules.Decide(Report(JobRunStatus.Completed, processed: 3), State(JobRunStatus.Failed, lastRunAt: Now.AddSeconds(-5)), null).WriteRun);
    }

    [Fact]
    public void Skipped_locked_and_paused_write_only_on_first_transition()
    {
        foreach (var status in new[] { JobRunStatus.Skipped, JobRunStatus.Locked, JobRunStatus.Paused })
        {
            Assert.True(JobHistoryRules.Decide(Report(status), State(JobRunStatus.Completed), null).WriteRun);
            Assert.True(JobHistoryRules.Decide(Report(status), null, null).WriteRun);
            Assert.False(JobHistoryRules.Decide(Report(status), State(status), null).WriteRun);
        }
    }

    [Fact]
    public void Repeated_failure_writes_once_per_ten_minutes()
    {
        string code = JobErrorCodes.Network;
        var first = JobHistoryRules.Decide(Report(JobRunStatus.Failed, code: code), State(JobRunStatus.Completed), null);
        Assert.True(first.WriteRun);

        var state = State(JobRunStatus.Failed, code);
        Assert.False(JobHistoryRules.Decide(Report(JobRunStatus.Failed, code: code), state, Now.AddMinutes(-3)).WriteRun);
        Assert.True(JobHistoryRules.Decide(Report(JobRunStatus.Failed, code: code), state, Now.AddMinutes(-10)).WriteRun);
        Assert.True(JobHistoryRules.Decide(Report(JobRunStatus.Failed, code: JobErrorCodes.Database), state, Now.AddMinutes(-1)).WriteRun);
    }

    [Fact]
    public void Error_codes_map_from_exception_type_and_never_use_the_message()
    {
        Assert.Equal(JobErrorCodes.Timeout, JobHistoryRules.ErrorCodeFor(new TimeoutException("gizli")));
        Assert.Equal(JobErrorCodes.Timeout, JobHistoryRules.ErrorCodeFor(new TaskCanceledException()));
        Assert.Equal(JobErrorCodes.Cancelled, JobHistoryRules.ErrorCodeFor(new OperationCanceledException()));
        Assert.Equal(JobErrorCodes.Network, JobHistoryRules.ErrorCodeFor(new HttpRequestException("ic-adres")));
        Assert.Equal(JobErrorCodes.Permission, JobHistoryRules.ErrorCodeFor(new UnauthorizedAccessException()));
        Assert.Equal(JobErrorCodes.Unknown, JobHistoryRules.ErrorCodeFor(new InvalidOperationException("sifre=123")));

        foreach (string code in JobErrorCodes.All)
        {
            string message = JobHistoryRules.MessageForError(code);
            Assert.NotEmpty(message);
            Assert.True(message.Length <= JobHistoryRules.MessageMaxLength);
        }

        Assert.Equal(JobHistoryRules.MessageForError(JobErrorCodes.Unknown), JobHistoryRules.MessageForError("bilinmeyen"));
        Assert.DoesNotContain("sifre", JobHistoryRules.MessageFor(JobRunStatus.Failed, null, JobErrorCodes.Unknown));
    }

    [Fact]
    public void Messages_are_limited_to_300_characters()
    {
        Assert.Equal(300, JobHistoryRules.Limit(new string('a', 1000))!.Length);
        Assert.Null(JobHistoryRules.Limit(null));
        foreach (var status in Enum.GetValues<JobRunStatus>())
        {
            Assert.True(JobHistoryRules.MessageFor(status, 123456, JobErrorCodes.Unknown)!.Length <= 300);
        }
    }
}
