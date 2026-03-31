using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VibeDotnetMcp.Configuration;

namespace VibeDotnetMcp.Indexing;

internal sealed class IndexCoordinator(
    ISymbolIndexRepository repository,
    RoslynProjectIndexer indexer,
    IOptions<ServerSettings> options,
    ILogger<IndexCoordinator> logger)
{
    private readonly ServerSettings _settings = options.Value;
    private readonly SemaphoreSlim _indexLock = new(1, 1);

    public async Task<IndexStatusResult> IndexAsync(CancellationToken cancellationToken)
    {
        await _indexLock.WaitAsync(cancellationToken);
        try
        {
            var startedUtc = DateTimeOffset.UtcNow;
            await repository.StartIndexRunAsync(startedUtc, cancellationToken);
            try
            {
                var payloads = await indexer.IndexConfiguredProjectsAsync(cancellationToken);
                foreach (var payload in payloads)
                {
                    await repository.ReplaceProjectIndexAsync(payload, cancellationToken);
                }

                var symbolsCount = payloads.Sum(p => p.Symbols.Count);
                var depsCount = payloads.Sum(p => p.Dependencies.Count);
                await repository.CompleteIndexRunAsync(
                    DateTimeOffset.UtcNow,
                    "completed",
                    payloads.Count,
                    symbolsCount,
                    depsCount,
                    null,
                    cancellationToken);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Indexing failed.");
                await repository.CompleteIndexRunAsync(
                    DateTimeOffset.UtcNow,
                    "failed",
                    0,
                    0,
                    0,
                    ex.Message,
                    cancellationToken);
            }

            return await repository.GetIndexStatusAsync(cancellationToken);
        }
        finally
        {
            _indexLock.Release();
        }
    }

    public bool StartupIndexingEnabled => _settings.EnableStartupIndexing;
}
