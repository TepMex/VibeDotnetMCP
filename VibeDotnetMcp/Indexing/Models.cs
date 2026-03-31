namespace VibeDotnetMcp.Indexing;

internal sealed record ProjectRecord(
    string Name,
    string CsprojPath,
    string? TargetFramework);

internal sealed record DocumentRecord(
    string FilePath,
    string? Checksum,
    DateTimeOffset LastWriteUtc);

internal sealed record SymbolRecord(
    string SymbolKey,
    string MetadataName,
    string FullyQualifiedName,
    string Kind,
    string Accessibility,
    bool IsStatic,
    bool IsAbstract,
    int SpanStart,
    int SpanLength,
    int Line,
    int Column,
    string? ContainingSymbolKey);

internal sealed record SignatureRecord(
    string SymbolKey,
    string ReturnType,
    string ParameterJson,
    string TypeParameterJson,
    string ConstraintsJson,
    string DisplaySignature);

internal sealed record DependencyRecord(
    string SourceSymbolKey,
    string TargetSymbolKey,
    string DependencyKind);

internal sealed record SyntaxNodeRecord(
    string SymbolKey,
    string NodeKind,
    int SpanStart,
    int SpanLength,
    string Snippet,
    string NodeHash);

internal sealed record IndexedProjectPayload(
    ProjectRecord Project,
    IReadOnlyList<DocumentRecord> Documents,
    IReadOnlyList<SymbolRecord> Symbols,
    IReadOnlyList<SignatureRecord> Signatures,
    IReadOnlyList<DependencyRecord> Dependencies,
    IReadOnlyList<SyntaxNodeRecord> SyntaxNodes);

internal sealed record SymbolResult(
    string SymbolKey,
    string FullyQualifiedName,
    string Kind,
    string Accessibility,
    string? Signature,
    string ProjectName);

internal sealed record DependencyResult(
    string SourceFullName,
    string TargetFullName,
    string DependencyKind);

internal sealed record SyntaxResult(
    string SymbolFullName,
    string NodeKind,
    int SpanStart,
    int SpanLength,
    string Snippet);

internal sealed record IndexStatusResult(
    string Status,
    DateTimeOffset? StartedUtc,
    DateTimeOffset? CompletedUtc,
    int ProjectsCount,
    int SymbolsCount,
    int DependenciesCount,
    string? ErrorText);
