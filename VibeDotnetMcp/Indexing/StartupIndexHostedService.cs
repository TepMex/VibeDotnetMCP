using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace VibeDotnetMcp.Indexing;

internal sealed class StartupIndexHostedService(
    IndexCoordinator coordinator,
    ISymbolIndexRepository repository,
    ILogger<StartupIndexHostedService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await repository.InitializeAsync(cancellationToken);

        if (!coordinator.StartupIndexingEnabled)
        {
            logger.LogInformation("Startup indexing is disabled.");
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await coordinator.IndexAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Startup indexing failed.");
            }
        }, cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
