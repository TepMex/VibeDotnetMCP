using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Build.Locator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.MSBuild;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VibeDotnetMcp.Configuration;

namespace VibeDotnetMcp.Indexing;

internal sealed class RoslynProjectIndexer(
    IOptions<ServerSettings> options,
    ILogger<RoslynProjectIndexer> logger)
{
    private readonly ServerSettings _settings = options.Value;

    public async Task<IReadOnlyList<IndexedProjectPayload>> IndexConfiguredProjectsAsync(CancellationToken cancellationToken)
    {
        var payloads = new List<IndexedProjectPayload>();
        if (_settings.ProjectPaths.Count == 0)
        {
            logger.LogInformation("No projects configured. Skipping indexing.");
            return payloads;
        }

        if (!MSBuildLocator.IsRegistered)
        {
            MSBuildLocator.RegisterDefaults();
        }

        using var workspace = MSBuildWorkspace.Create();
        foreach (var projectPath in _settings.ProjectPaths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!File.Exists(projectPath))
            {
                logger.LogWarning("Skipping missing project path: {ProjectPath}", projectPath);
                continue;
            }

            logger.LogInformation("Indexing project {ProjectPath}", projectPath);
            var project = await workspace.OpenProjectAsync(projectPath, cancellationToken: cancellationToken);
            var compilation = await project.GetCompilationAsync(cancellationToken);
            if (compilation is null)
            {
                continue;
            }

            payloads.Add(await BuildProjectPayloadAsync(project, compilation, cancellationToken));
        }

        return payloads;
    }

    private async Task<IndexedProjectPayload> BuildProjectPayloadAsync(Project project, Compilation compilation, CancellationToken cancellationToken)
    {
        var projectRecord = new ProjectRecord(
            project.Name,
            project.FilePath ?? project.Name,
            null);

        var documents = project.Documents
            .Where(d => d.FilePath is not null)
            .Select(d => new DocumentRecord(
                d.FilePath!,
                null,
                File.Exists(d.FilePath!) ? File.GetLastWriteTimeUtc(d.FilePath!) : DateTime.UtcNow))
            .ToList();

        var symbolRecords = new ConcurrentDictionary<string, SymbolRecord>(StringComparer.Ordinal);
        var signatureRecords = new ConcurrentDictionary<string, SignatureRecord>(StringComparer.Ordinal);
        var syntaxRecords = new ConcurrentDictionary<string, SyntaxNodeRecord>(StringComparer.Ordinal);
        var dependencyRecords = new ConcurrentDictionary<string, DependencyRecord>(StringComparer.Ordinal);

        CollectSymbols(compilation.GlobalNamespace, symbolRecords, signatureRecords, syntaxRecords);

        foreach (var document in project.Documents)
        {
            if (document.SupportsSemanticModel is false)
            {
                continue;
            }

            var root = await document.GetSyntaxRootAsync(cancellationToken);
            if (root is null)
            {
                continue;
            }

            var semanticModel = await document.GetSemanticModelAsync(cancellationToken);
            if (semanticModel is null)
            {
                continue;
            }

            foreach (var node in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
            {
                var sourceSymbol = semanticModel.GetEnclosingSymbol(node.SpanStart, cancellationToken);
                var targetSymbol = semanticModel.GetSymbolInfo(node, cancellationToken).Symbol;
                AddDependency(sourceSymbol, targetSymbol, "invokes", dependencyRecords);
            }

            foreach (var node in root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>())
            {
                var sourceSymbol = semanticModel.GetEnclosingSymbol(node.SpanStart, cancellationToken);
                var targetSymbol = semanticModel.GetSymbolInfo(node, cancellationToken).Symbol;
                AddDependency(sourceSymbol, targetSymbol, "creates", dependencyRecords);
            }
        }

        return new IndexedProjectPayload(
            projectRecord,
            documents,
            symbolRecords.Values.ToList(),
            signatureRecords.Values.ToList(),
            dependencyRecords.Values.ToList(),
            syntaxRecords.Values.ToList());
    }

    private void CollectSymbols(
        INamespaceOrTypeSymbol container,
        ConcurrentDictionary<string, SymbolRecord> symbols,
        ConcurrentDictionary<string, SignatureRecord> signatures,
        ConcurrentDictionary<string, SyntaxNodeRecord> syntaxNodes)
    {
        foreach (var member in container.GetMembers())
        {
            if (member is INamespaceSymbol namespaceSymbol)
            {
                CollectSymbols(namespaceSymbol, symbols, signatures, syntaxNodes);
                continue;
            }

            AddSymbol(member, symbols, signatures, syntaxNodes);

            if (member is INamedTypeSymbol namedType)
            {
                CollectSymbols(namedType, symbols, signatures, syntaxNodes);
            }
        }
    }

    private void AddSymbol(
        ISymbol symbol,
        ConcurrentDictionary<string, SymbolRecord> symbols,
        ConcurrentDictionary<string, SignatureRecord> signatures,
        ConcurrentDictionary<string, SyntaxNodeRecord> syntaxNodes)
    {
        if (symbol.Locations.Length == 0 || !symbol.Locations[0].IsInSource)
        {
            return;
        }

        var location = symbol.Locations[0];
        var lineSpan = location.GetLineSpan();
        var symbolKey = BuildSymbolKey(symbol);
        var fullName = symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
        if (string.IsNullOrWhiteSpace(symbolKey) || string.IsNullOrWhiteSpace(fullName))
        {
            return;
        }

        var record = new SymbolRecord(
            symbolKey,
            symbol.MetadataName,
            fullName,
            symbol.Kind.ToString(),
            symbol.DeclaredAccessibility.ToString(),
            symbol.IsStatic,
            symbol.IsAbstract,
            location.SourceSpan.Start,
            location.SourceSpan.Length,
            lineSpan.StartLinePosition.Line + 1,
            lineSpan.StartLinePosition.Character + 1,
            symbol.ContainingSymbol is null ? null : BuildSymbolKey(symbol.ContainingSymbol));

        symbols.TryAdd(symbolKey, record);

        if (symbol is IMethodSymbol methodSymbol)
        {
            var signature = new SignatureRecord(
                symbolKey,
                methodSymbol.ReturnType.ToDisplayString(),
                JsonSerializer.Serialize(methodSymbol.Parameters.Select(p => $"{p.Type.ToDisplayString()} {p.Name}")),
                JsonSerializer.Serialize(methodSymbol.TypeParameters.Select(tp => tp.Name)),
                JsonSerializer.Serialize(methodSymbol.TypeParameters.Select(tp => tp.ConstraintTypes.Select(ct => ct.ToDisplayString()))),
                methodSymbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat));
            signatures.TryAdd(symbolKey, signature);
        }

        var syntaxRef = symbol.DeclaringSyntaxReferences.FirstOrDefault();
        if (syntaxRef is null)
        {
            return;
        }

        var syntax = syntaxRef.GetSyntax(CancellationToken.None);
        var snippet = syntax.ToString();
        if (snippet.Length > _settings.MaxSnippetLength)
        {
            snippet = snippet[.._settings.MaxSnippetLength];
        }

        var syntaxNode = new SyntaxNodeRecord(
            symbolKey,
            syntax.GetType().Name,
            syntax.SpanStart,
            syntax.Span.Length,
            snippet,
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snippet))));
        syntaxNodes.TryAdd(symbolKey, syntaxNode);
    }

    private static void AddDependency(
        ISymbol? sourceSymbol,
        ISymbol? targetSymbol,
        string kind,
        ConcurrentDictionary<string, DependencyRecord> dependencies)
    {
        if (sourceSymbol is null || targetSymbol is null)
        {
            return;
        }

        var sourceKey = BuildSymbolKey(sourceSymbol);
        var targetKey = BuildSymbolKey(targetSymbol);
        if (string.IsNullOrWhiteSpace(sourceKey) || string.IsNullOrWhiteSpace(targetKey))
        {
            return;
        }

        var dep = new DependencyRecord(sourceKey, targetKey, kind);
        dependencies.TryAdd($"{sourceKey}->{targetKey}:{kind}", dep);
    }

    private static string BuildSymbolKey(ISymbol symbol)
    {
        var full = symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var location = symbol.Locations.FirstOrDefault(l => l.IsInSource);
        if (location is null)
        {
            return full;
        }

        return $"{full}|{location.SourceTree?.FilePath}:{location.SourceSpan.Start}:{location.SourceSpan.Length}";
    }
}
