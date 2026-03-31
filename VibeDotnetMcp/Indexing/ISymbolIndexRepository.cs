namespace VibeDotnetMcp.Indexing;

internal interface ISymbolIndexRepository
{
    Task InitializeAsync(CancellationToken cancellationToken);

    Task ReplaceProjectIndexAsync(IndexedProjectPayload payload, CancellationToken cancellationToken);

    Task<SymbolResult?> FindSymbolByFullNameAsync(
        string fullName,
        string? projectName,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<SymbolResult>> SearchSymbolsAsync(
        string query,
        string? kind,
        string? projectName,
        int limit,
        CancellationToken cancellationToken);

    Task<string?> GetMethodSignatureAsync(string fullName, CancellationToken cancellationToken);

    Task<IReadOnlyList<DependencyResult>> GetSymbolDependenciesAsync(
        string fullName,
        string direction,
        int limit,
        CancellationToken cancellationToken);

    Task<SyntaxResult?> GetSymbolSyntaxAsync(string fullName, CancellationToken cancellationToken);

    Task StartIndexRunAsync(DateTimeOffset startedUtc, CancellationToken cancellationToken);

    Task CompleteIndexRunAsync(
        DateTimeOffset completedUtc,
        string status,
        int projectsCount,
        int symbolsCount,
        int dependenciesCount,
        string? errorText,
        CancellationToken cancellationToken);

    Task<IndexStatusResult> GetIndexStatusAsync(CancellationToken cancellationToken);
}
