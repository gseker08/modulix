using Modulix.Core.Contracts.Diagnostics;
using Modulix.Infrastructure.Sanctions;

namespace Modulix.Api.Sanctions;

/// <summary>
/// Resmi yaptırım listelerini sunucu düzeyinde alır (ADR-0085): açılışta ve <c>Sanctions:IntervalHours</c> (24) saatte bir. Varsayılan kapalıdır
/// (<c>Sanctions:Enabled</c>): on-prem kurulumlar dış ağa çıkmak zorunda kalmaz. Liste tenant verisi değildir; firma iş duraklatmaları etkilemez.
/// </summary>
public sealed class SanctionsListWorker(
    IServiceScopeFactory scopes, IConfiguration configuration, IJobMetrics metrics, ILogger<SanctionsListWorker> logger) : BackgroundService
{
    public const string JobName = "sanctions.lists";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Sanctions:Enabled", false))
        {
            return;
        }

        TimeSpan interval = TimeSpan.FromHours(Math.Max(configuration.GetValue("Sanctions:IntervalHours", 24), 1));

        // Uygulamanın açılışını bekletmesin.
        await Task.Yield();
        using PeriodicTimer timer = new(interval);
        do
        {
            try
            {
                await using AsyncServiceScope scope = scopes.CreateAsyncScope();
                IReadOnlyList<SanctionsRefreshResult> results =
                    await scope.ServiceProvider.GetRequiredService<SanctionsListRefresh>().RefreshAllAsync(stoppingToken);
                foreach (SanctionsRefreshResult result in results.Where(r => r.Outcome != SanctionsRefreshOutcome.NotConfigured))
                {
                    logger.Log(
                        result.Outcome == SanctionsRefreshOutcome.Failed ? LogLevel.Warning : LogLevel.Information,
                        "Yaptırım listesi {Source}: {Outcome} {Error}", result.Source, result.Outcome, result.ErrorCode);
                }

                metrics.TurnCompleted(JobName);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                metrics.TurnFailed(JobName);
                logger.LogWarning(exception, "Yaptırım listesi turu çalıştırılamadı.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
