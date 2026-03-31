using System.ComponentModel;
using ModelContextProtocol.Server;
using VibeDotnetMcp.Indexing;

namespace VibeDotnetMcp.Tools;

[McpServerToolType]
internal sealed class CodeIndexTools(
    ISymbolIndexRepository repository,
    IndexCoordinator coordinator)
{
    [McpServerTool]
    [Description("Find a symbol by full name.")]
    public Task<SymbolResult?> FindSymbolByFullName(
        [Description("Fully qualified symbol name.")] string fullName,
        [Description("Optional project name filter.")] string? projectName = null,
        CancellationToken cancellationToken = default)
        => repository.FindSymbolByFullNameAsync(fullName, projectName, cancellationToken);

    [McpServerTool]
    [Description("Search symbols with optional kind and project filters.")]
    public Task<IReadOnlyList<SymbolResult>> SearchSymbols(
        [Description("Text query against fully qualified names.")] string query,
        [Description("Optional symbol kind filter, e.g. Method, NamedType.")] string? kind = null,
        [Description("Optional project name filter.")] string? projectName = null,
        [Description("Maximum number of results.")] int limit = 50,
        CancellationToken cancellationToken = default)
        => repository.SearchSymbolsAsync(query, kind, projectName, Math.Clamp(limit, 1, 500), cancellationToken);

    [McpServerTool]
    [Description("Get a method signature by symbol full name.")]
    public Task<string?> GetMethodSignature(
        [Description("Method fully qualified symbol name.")] string symbolFullName,
        CancellationToken cancellationToken = default)
        => repository.GetMethodSignatureAsync(symbolFullName, cancellationToken);

    [McpServerTool]
    [Description("Get dependencies for a symbol.")]
    public Task<IReadOnlyList<DependencyResult>> GetSymbolDependencies(
        [Description("Symbol fully qualified name.")] string symbolFullName,
        [Description("Direction: outgoing or incoming.")] string direction = "outgoing",
        [Description("Maximum dependencies to return.")] int limit = 100,
        CancellationToken cancellationToken = default)
        => repository.GetSymbolDependenciesAsync(symbolFullName, direction, Math.Clamp(limit, 1, 1000), cancellationToken);

    [McpServerTool]
    [Description("Get minimal syntax node info for a symbol.")]
    public Task<SyntaxResult?> GetSymbolSyntax(
        [Description("Symbol fully qualified name.")] string symbolFullName,
        CancellationToken cancellationToken = default)
        => repository.GetSymbolSyntaxAsync(symbolFullName, cancellationToken);

    [McpServerTool]
    [Description("Trigger manual reindex for configured projects.")]
    public Task<IndexStatusResult> ReindexProjects(CancellationToken cancellationToken = default)
        => coordinator.IndexAsync(cancellationToken);

    [McpServerTool]
    [Description("Get latest index run status and counters.")]
    public Task<IndexStatusResult> GetIndexStatus(CancellationToken cancellationToken = default)
        => repository.GetIndexStatusAsync(cancellationToken);
}
