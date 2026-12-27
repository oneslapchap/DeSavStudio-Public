using GameFactory.Production;

namespace GameFactory.Web;

internal sealed class LocalProductionWorker(
    ProductionQueue queue,
    LocalResourceProbe resources,
    Learning.LearningJournal journal,
    ILogger<LocalProductionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                var snapshot = await queue.SnapshotAsync();
                if (snapshot.Paused || snapshot.Batch is not { } batch)
                {
                    continue;
                }

                var resource = resources.Check();
                var context = new ProductionStepContext(PauseReason: resource.CanDispatch ? null : resource.Detail);
                var result = await queue.StepAsync(context, stoppingToken, batchOnly: true, expectedBatch: batch);
                if (result.Status == ProductionStepStatus.Failed && result.Job is { } failed)
                {
                    journal.RecordFailure(new Learning.FailedIdea(failed.Id, $"{failed.GameId} seed {failed.Seed}",
                        result.Reason, DateTimeOffset.UtcNow));
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or InvalidDataException or InvalidOperationException or
                                      UnauthorizedAccessException or OperationCanceledException or System.Text.Json.JsonException)
        {
            logger.LogError(error, "The local batch worker stopped after a state or resource error.");
            try
            {
                await queue.StopAsync();
            }
            catch (Exception stopError) when (stopError is IOException or InvalidDataException or InvalidOperationException or
                                              UnauthorizedAccessException or OperationCanceledException or System.Text.Json.JsonException)
            {
                logger.LogError(stopError, "The batch worker could not persist its stopped state.");
            }
        }
    }
}
