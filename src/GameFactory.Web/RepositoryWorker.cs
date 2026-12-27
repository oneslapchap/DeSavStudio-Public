using GameFactory.Repositories;

namespace GameFactory.Web;

// Only verified Library versions are eligible. A crash or offline machine
// leaves them pending in SQLite, independent of production queue lifetimes.
public sealed class RepositoryWorker(GameRepositoryService repositories, ILogger<RepositoryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!repositories.Enabled) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        do
        {
            try
            {
                foreach (var id in await repositories.PendingAsync())
                {
                    stoppingToken.ThrowIfCancellationRequested();
                    try { await repositories.SyncAsync(id, stoppingToken); }
                    catch (RepositoryException error)
                    {
                        logger.LogWarning("Game repository {GameId} pending. {Reason}", id, error.Message);
                    }
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                logger.LogWarning("Could not read the repository queue. Check local storage. {Kind}", error.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
