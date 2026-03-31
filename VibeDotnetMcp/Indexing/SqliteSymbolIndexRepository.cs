using System.Text.Json;
using System.Data.Common;
using Microsoft.Data.Sqlite;

namespace VibeDotnetMcp.Indexing;

internal sealed class SqliteSymbolIndexRepository(SqliteConnectionFactory connectionFactory) : ISymbolIndexRepository
{
    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        await using var connection = connectionFactory.Create();
        await connection.OpenAsync(cancellationToken);
        var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA foreign_keys = ON;

            CREATE TABLE IF NOT EXISTS projects (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                name TEXT NOT NULL,
                csproj_path TEXT NOT NULL UNIQUE,
                target_framework TEXT NULL,
                last_indexed_utc TEXT NULL,
                index_version TEXT NOT NULL DEFAULT 'v1'
            );

            CREATE TABLE IF NOT EXISTS documents (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                project_id INTEGER NOT NULL,
                file_path TEXT NOT NULL,
                checksum TEXT NULL,
                last_write_utc TEXT NOT NULL,
                FOREIGN KEY(project_id) REFERENCES projects(id) ON DELETE CASCADE
            );

            CREATE TABLE IF NOT EXISTS symbols (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                project_id INTEGER NOT NULL,
                symbol_key TEXT NOT NULL,
                metadata_name TEXT NOT NULL,
                fully_qualified_name TEXT NOT NULL,
                kind TEXT NOT NULL,
                accessibility TEXT NOT NULL,
                is_static INTEGER NOT NULL,
                is_abstract INTEGER NOT NULL,
                span_start INTEGER NOT NULL,
                span_length INTEGER NOT NULL,
                line INTEGER NOT NULL,
                column INTEGER NOT NULL,
                containing_symbol_key TEXT NULL,
                FOREIGN KEY(project_id) REFERENCES projects(id) ON DELETE CASCADE
            );

            CREATE UNIQUE INDEX IF NOT EXISTS idx_symbols_project_key
                ON symbols(project_id, symbol_key);
            CREATE INDEX IF NOT EXISTS idx_symbols_fqn ON symbols(fully_qualified_name);

            CREATE TABLE IF NOT EXISTS signatures (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                symbol_key TEXT NOT NULL UNIQUE,
                return_type TEXT NOT NULL,
                parameter_json TEXT NOT NULL,
                type_parameter_json TEXT NOT NULL,
                constraints_json TEXT NOT NULL,
                display_signature TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS dependencies (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                source_symbol_key TEXT NOT NULL,
                target_symbol_key TEXT NOT NULL,
                dependency_kind TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_dependencies_source ON dependencies(source_symbol_key);
            CREATE INDEX IF NOT EXISTS idx_dependencies_target ON dependencies(target_symbol_key);

            CREATE TABLE IF NOT EXISTS syntax_nodes (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                symbol_key TEXT NOT NULL,
                node_kind TEXT NOT NULL,
                span_start INTEGER NOT NULL,
                span_length INTEGER NOT NULL,
                snippet TEXT NOT NULL,
                node_hash TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_syntax_symbol ON syntax_nodes(symbol_key);

            CREATE TABLE IF NOT EXISTS index_runs (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                started_utc TEXT NOT NULL,
                completed_utc TEXT NULL,
                status TEXT NOT NULL,
                error_text TEXT NULL,
                projects_count INTEGER NOT NULL DEFAULT 0,
                symbols_count INTEGER NOT NULL DEFAULT 0,
                deps_count INTEGER NOT NULL DEFAULT 0
            );
            """;
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task ReplaceProjectIndexAsync(IndexedProjectPayload payload, CancellationToken cancellationToken)
    {
        await using var connection = connectionFactory.Create();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        var projectId = await UpsertProjectAsync(connection, transaction, payload.Project, cancellationToken);
        await DeleteProjectDataAsync(connection, transaction, projectId, cancellationToken);
        await InsertDocumentsAsync(connection, transaction, projectId, payload.Documents, cancellationToken);
        await InsertSymbolsAsync(connection, transaction, projectId, payload.Symbols, cancellationToken);
        await InsertSignaturesAsync(connection, transaction, payload.Signatures, cancellationToken);
        await InsertDependenciesAsync(connection, transaction, payload.Dependencies, cancellationToken);
        await InsertSyntaxNodesAsync(connection, transaction, payload.SyntaxNodes, cancellationToken);
        await UpdateProjectIndexUtcAsync(connection, transaction, projectId, cancellationToken);

        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<SymbolResult?> FindSymbolByFullNameAsync(string fullName, string? projectName, CancellationToken cancellationToken)
    {
        await using var connection = connectionFactory.Create();
        await connection.OpenAsync(cancellationToken);
        var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.symbol_key, s.fully_qualified_name, s.kind, s.accessibility, sig.display_signature, p.name
            FROM symbols s
            JOIN projects p ON p.id = s.project_id
            LEFT JOIN signatures sig ON sig.symbol_key = s.symbol_key
            WHERE s.fully_qualified_name = $fullName
            AND ($projectName IS NULL OR p.name = $projectName)
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$fullName", fullName);
        command.Parameters.AddWithValue("$projectName", (object?)projectName ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new SymbolResult(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.GetString(5));
    }

    public async Task<IReadOnlyList<SymbolResult>> SearchSymbolsAsync(string query, string? kind, string? projectName, int limit, CancellationToken cancellationToken)
    {
        await using var connection = connectionFactory.Create();
        await connection.OpenAsync(cancellationToken);
        var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.symbol_key, s.fully_qualified_name, s.kind, s.accessibility, sig.display_signature, p.name
            FROM symbols s
            JOIN projects p ON p.id = s.project_id
            LEFT JOIN signatures sig ON sig.symbol_key = s.symbol_key
            WHERE s.fully_qualified_name LIKE $query
              AND ($kind IS NULL OR s.kind = $kind)
              AND ($projectName IS NULL OR p.name = $projectName)
            ORDER BY s.fully_qualified_name
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$query", $"%{query}%");
        command.Parameters.AddWithValue("$kind", (object?)kind ?? DBNull.Value);
        command.Parameters.AddWithValue("$projectName", (object?)projectName ?? DBNull.Value);
        command.Parameters.AddWithValue("$limit", limit);

        var results = new List<SymbolResult>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            results.Add(new SymbolResult(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetString(5)));
        }

        return results;
    }

    public async Task<string?> GetMethodSignatureAsync(string fullName, CancellationToken cancellationToken)
    {
        await using var connection = connectionFactory.Create();
        await connection.OpenAsync(cancellationToken);
        var command = connection.CreateCommand();
        command.CommandText = """
            SELECT sig.display_signature
            FROM symbols s
            JOIN signatures sig ON sig.symbol_key = s.symbol_key
            WHERE s.fully_qualified_name = $fullName
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$fullName", fullName);
        return (string?)await command.ExecuteScalarAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<DependencyResult>> GetSymbolDependenciesAsync(string fullName, string direction, int limit, CancellationToken cancellationToken)
    {
        await using var connection = connectionFactory.Create();
        await connection.OpenAsync(cancellationToken);
        var command = connection.CreateCommand();
        command.CommandText = direction.Equals("incoming", StringComparison.OrdinalIgnoreCase)
            ? """
              SELECT source.fully_qualified_name, target.fully_qualified_name, d.dependency_kind
              FROM symbols target
              JOIN dependencies d ON d.target_symbol_key = target.symbol_key
              JOIN symbols source ON source.symbol_key = d.source_symbol_key
              WHERE target.fully_qualified_name = $fullName
              LIMIT $limit;
              """
            : """
              SELECT source.fully_qualified_name, target.fully_qualified_name, d.dependency_kind
              FROM symbols source
              JOIN dependencies d ON d.source_symbol_key = source.symbol_key
              JOIN symbols target ON target.symbol_key = d.target_symbol_key
              WHERE source.fully_qualified_name = $fullName
              LIMIT $limit;
              """;
        command.Parameters.AddWithValue("$fullName", fullName);
        command.Parameters.AddWithValue("$limit", limit);
        var results = new List<DependencyResult>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            results.Add(new DependencyResult(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2)));
        }

        return results;
    }

    public async Task<SyntaxResult?> GetSymbolSyntaxAsync(string fullName, CancellationToken cancellationToken)
    {
        await using var connection = connectionFactory.Create();
        await connection.OpenAsync(cancellationToken);
        var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.fully_qualified_name, n.node_kind, n.span_start, n.span_length, n.snippet
            FROM symbols s
            JOIN syntax_nodes n ON n.symbol_key = s.symbol_key
            WHERE s.fully_qualified_name = $fullName
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$fullName", fullName);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new SyntaxResult(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetInt32(2),
            reader.GetInt32(3),
            reader.GetString(4));
    }

    public async Task StartIndexRunAsync(DateTimeOffset startedUtc, CancellationToken cancellationToken)
    {
        await using var connection = connectionFactory.Create();
        await connection.OpenAsync(cancellationToken);
        var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO index_runs(started_utc, status)
            VALUES($startedUtc, 'running');
            """;
        command.Parameters.AddWithValue("$startedUtc", startedUtc.UtcDateTime.ToString("O"));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task CompleteIndexRunAsync(
        DateTimeOffset completedUtc,
        string status,
        int projectsCount,
        int symbolsCount,
        int dependenciesCount,
        string? errorText,
        CancellationToken cancellationToken)
    {
        await using var connection = connectionFactory.Create();
        await connection.OpenAsync(cancellationToken);
        var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE index_runs
            SET completed_utc = $completedUtc,
                status = $status,
                projects_count = $projectsCount,
                symbols_count = $symbolsCount,
                deps_count = $depsCount,
                error_text = $errorText
            WHERE id = (SELECT id FROM index_runs ORDER BY id DESC LIMIT 1);
            """;
        command.Parameters.AddWithValue("$completedUtc", completedUtc.UtcDateTime.ToString("O"));
        command.Parameters.AddWithValue("$status", status);
        command.Parameters.AddWithValue("$projectsCount", projectsCount);
        command.Parameters.AddWithValue("$symbolsCount", symbolsCount);
        command.Parameters.AddWithValue("$depsCount", dependenciesCount);
        command.Parameters.AddWithValue("$errorText", (object?)errorText ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<IndexStatusResult> GetIndexStatusAsync(CancellationToken cancellationToken)
    {
        await using var connection = connectionFactory.Create();
        await connection.OpenAsync(cancellationToken);
        var command = connection.CreateCommand();
        command.CommandText = """
            SELECT status, started_utc, completed_utc, projects_count, symbols_count, deps_count, error_text
            FROM index_runs
            ORDER BY id DESC
            LIMIT 1;
            """;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return new IndexStatusResult("not_started", null, null, 0, 0, 0, null);
        }

        return new IndexStatusResult(
            reader.GetString(0),
            DateTimeOffset.Parse(reader.GetString(1)),
            reader.IsDBNull(2) ? null : DateTimeOffset.Parse(reader.GetString(2)),
            reader.GetInt32(3),
            reader.GetInt32(4),
            reader.GetInt32(5),
            reader.IsDBNull(6) ? null : reader.GetString(6));
    }

    private static async Task<long> UpsertProjectAsync(
        SqliteConnection connection,
        DbTransaction transaction,
        ProjectRecord project,
        CancellationToken cancellationToken)
    {
        var upsertCommand = connection.CreateCommand();
        upsertCommand.Transaction = (SqliteTransaction)transaction;
        upsertCommand.CommandText = """
            INSERT INTO projects(name, csproj_path, target_framework)
            VALUES($name, $path, $tfm)
            ON CONFLICT(csproj_path) DO UPDATE SET
                name = excluded.name,
                target_framework = excluded.target_framework;
            """;
        upsertCommand.Parameters.AddWithValue("$name", project.Name);
        upsertCommand.Parameters.AddWithValue("$path", project.CsprojPath);
        upsertCommand.Parameters.AddWithValue("$tfm", (object?)project.TargetFramework ?? DBNull.Value);
        await upsertCommand.ExecuteNonQueryAsync(cancellationToken);

        var idCommand = connection.CreateCommand();
        idCommand.Transaction = (SqliteTransaction)transaction;
        idCommand.CommandText = "SELECT id FROM projects WHERE csproj_path = $path LIMIT 1;";
        idCommand.Parameters.AddWithValue("$path", project.CsprojPath);
        var value = await idCommand.ExecuteScalarAsync(cancellationToken);
        return (long)(value ?? 0L);
    }

    private static async Task DeleteProjectDataAsync(
        SqliteConnection connection,
        DbTransaction transaction,
        long projectId,
        CancellationToken cancellationToken)
    {
        var symbolsForProject = connection.CreateCommand();
        symbolsForProject.Transaction = (SqliteTransaction)transaction;
        symbolsForProject.CommandText = "SELECT symbol_key FROM symbols WHERE project_id = $projectId;";
        symbolsForProject.Parameters.AddWithValue("$projectId", projectId);

        var projectSymbolKeys = new List<string>();
        await using (var reader = await symbolsForProject.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                projectSymbolKeys.Add(reader.GetString(0));
            }
        }

        foreach (var symbolKey in projectSymbolKeys)
        {
            await ExecuteAsync(connection, transaction, "DELETE FROM signatures WHERE symbol_key = $symbolKey;", ("$symbolKey", symbolKey), cancellationToken);
            await ExecuteAsync(connection, transaction, "DELETE FROM dependencies WHERE source_symbol_key = $symbolKey OR target_symbol_key = $symbolKey;", ("$symbolKey", symbolKey), cancellationToken);
            await ExecuteAsync(connection, transaction, "DELETE FROM syntax_nodes WHERE symbol_key = $symbolKey;", ("$symbolKey", symbolKey), cancellationToken);
        }

        await ExecuteAsync(connection, transaction, "DELETE FROM symbols WHERE project_id = $projectId;", ("$projectId", projectId), cancellationToken);
        await ExecuteAsync(connection, transaction, "DELETE FROM documents WHERE project_id = $projectId;", ("$projectId", projectId), cancellationToken);
    }

    private static async Task InsertDocumentsAsync(
        SqliteConnection connection,
        DbTransaction transaction,
        long projectId,
        IReadOnlyList<DocumentRecord> documents,
        CancellationToken cancellationToken)
    {
        foreach (var doc in documents)
        {
            var command = connection.CreateCommand();
            command.Transaction = (SqliteTransaction)transaction;
            command.CommandText = """
                INSERT INTO documents(project_id, file_path, checksum, last_write_utc)
                VALUES($projectId, $filePath, $checksum, $lastWriteUtc);
                """;
            command.Parameters.AddWithValue("$projectId", projectId);
            command.Parameters.AddWithValue("$filePath", doc.FilePath);
            command.Parameters.AddWithValue("$checksum", (object?)doc.Checksum ?? DBNull.Value);
            command.Parameters.AddWithValue("$lastWriteUtc", doc.LastWriteUtc.UtcDateTime.ToString("O"));
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static async Task InsertSymbolsAsync(
        SqliteConnection connection,
        DbTransaction transaction,
        long projectId,
        IReadOnlyList<SymbolRecord> symbols,
        CancellationToken cancellationToken)
    {
        foreach (var symbol in symbols)
        {
            var command = connection.CreateCommand();
            command.Transaction = (SqliteTransaction)transaction;
            command.CommandText = """
                INSERT INTO symbols(
                    project_id, symbol_key, metadata_name, fully_qualified_name, kind, accessibility, is_static,
                    is_abstract, span_start, span_length, line, column, containing_symbol_key)
                VALUES(
                    $projectId, $symbolKey, $metadataName, $fullyQualifiedName, $kind, $accessibility, $isStatic,
                    $isAbstract, $spanStart, $spanLength, $line, $column, $containingSymbolKey);
                """;
            command.Parameters.AddWithValue("$projectId", projectId);
            command.Parameters.AddWithValue("$symbolKey", symbol.SymbolKey);
            command.Parameters.AddWithValue("$metadataName", symbol.MetadataName);
            command.Parameters.AddWithValue("$fullyQualifiedName", symbol.FullyQualifiedName);
            command.Parameters.AddWithValue("$kind", symbol.Kind);
            command.Parameters.AddWithValue("$accessibility", symbol.Accessibility);
            command.Parameters.AddWithValue("$isStatic", symbol.IsStatic ? 1 : 0);
            command.Parameters.AddWithValue("$isAbstract", symbol.IsAbstract ? 1 : 0);
            command.Parameters.AddWithValue("$spanStart", symbol.SpanStart);
            command.Parameters.AddWithValue("$spanLength", symbol.SpanLength);
            command.Parameters.AddWithValue("$line", symbol.Line);
            command.Parameters.AddWithValue("$column", symbol.Column);
            command.Parameters.AddWithValue("$containingSymbolKey", (object?)symbol.ContainingSymbolKey ?? DBNull.Value);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static async Task InsertSignaturesAsync(
        SqliteConnection connection,
        DbTransaction transaction,
        IReadOnlyList<SignatureRecord> signatures,
        CancellationToken cancellationToken)
    {
        foreach (var signature in signatures)
        {
            var command = connection.CreateCommand();
            command.Transaction = (SqliteTransaction)transaction;
            command.CommandText = """
                INSERT INTO signatures(symbol_key, return_type, parameter_json, type_parameter_json, constraints_json, display_signature)
                VALUES($symbolKey, $returnType, $parameterJson, $typeParamJson, $constraintsJson, $displaySignature);
                """;
            command.Parameters.AddWithValue("$symbolKey", signature.SymbolKey);
            command.Parameters.AddWithValue("$returnType", signature.ReturnType);
            command.Parameters.AddWithValue("$parameterJson", signature.ParameterJson);
            command.Parameters.AddWithValue("$typeParamJson", signature.TypeParameterJson);
            command.Parameters.AddWithValue("$constraintsJson", signature.ConstraintsJson);
            command.Parameters.AddWithValue("$displaySignature", signature.DisplaySignature);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static async Task InsertDependenciesAsync(
        SqliteConnection connection,
        DbTransaction transaction,
        IReadOnlyList<DependencyRecord> dependencies,
        CancellationToken cancellationToken)
    {
        foreach (var dependency in dependencies)
        {
            var command = connection.CreateCommand();
            command.Transaction = (SqliteTransaction)transaction;
            command.CommandText = """
                INSERT INTO dependencies(source_symbol_key, target_symbol_key, dependency_kind)
                VALUES($source, $target, $kind);
                """;
            command.Parameters.AddWithValue("$source", dependency.SourceSymbolKey);
            command.Parameters.AddWithValue("$target", dependency.TargetSymbolKey);
            command.Parameters.AddWithValue("$kind", dependency.DependencyKind);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static async Task InsertSyntaxNodesAsync(
        SqliteConnection connection,
        DbTransaction transaction,
        IReadOnlyList<SyntaxNodeRecord> syntaxNodes,
        CancellationToken cancellationToken)
    {
        foreach (var node in syntaxNodes)
        {
            var command = connection.CreateCommand();
            command.Transaction = (SqliteTransaction)transaction;
            command.CommandText = """
                INSERT INTO syntax_nodes(symbol_key, node_kind, span_start, span_length, snippet, node_hash)
                VALUES($symbolKey, $nodeKind, $spanStart, $spanLength, $snippet, $nodeHash);
                """;
            command.Parameters.AddWithValue("$symbolKey", node.SymbolKey);
            command.Parameters.AddWithValue("$nodeKind", node.NodeKind);
            command.Parameters.AddWithValue("$spanStart", node.SpanStart);
            command.Parameters.AddWithValue("$spanLength", node.SpanLength);
            command.Parameters.AddWithValue("$snippet", node.Snippet);
            command.Parameters.AddWithValue("$nodeHash", node.NodeHash);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static async Task UpdateProjectIndexUtcAsync(
        SqliteConnection connection,
        DbTransaction transaction,
        long projectId,
        CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        command.Transaction = (SqliteTransaction)transaction;
        command.CommandText = "UPDATE projects SET last_indexed_utc = $utc WHERE id = $projectId;";
        command.Parameters.AddWithValue("$utc", DateTimeOffset.UtcNow.UtcDateTime.ToString("O"));
        command.Parameters.AddWithValue("$projectId", projectId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task ExecuteAsync(
        SqliteConnection connection,
        DbTransaction transaction,
        string sql,
        (string Name, object Value) parameter,
        CancellationToken cancellationToken)
    {
        var command = connection.CreateCommand();
        command.Transaction = (SqliteTransaction)transaction;
        command.CommandText = sql;
        command.Parameters.AddWithValue(parameter.Name, parameter.Value);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
