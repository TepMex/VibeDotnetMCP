using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using VibeDotnetMcp.Configuration;
using VibeDotnetMcp.Indexing;

namespace VibeDotnetMcp.Tests;

public sealed class IndexingIntegrationTests : IDisposable
{
    private readonly string _tempRoot = Path.Combine(Path.GetTempPath(), $"vibedotnetmcp-tests-{Guid.NewGuid():N}");

    [Fact]
    public async Task IndexingAndReindexing_UpdatesStoredSymbols()
    {
        Directory.CreateDirectory(_tempRoot);
        var fixtureProjectPath = CreateFixtureProject(_tempRoot);
        var dbPath = Path.Combine(_tempRoot, "index.sqlite");

        var settings = Options.Create(new ServerSettings
        {
            ProjectPaths = [fixtureProjectPath],
            DatabasePath = dbPath,
            EnableStartupIndexing = false,
            MaxSnippetLength = 500
        });

        var repository = new SqliteSymbolIndexRepository(new SqliteConnectionFactory(settings));
        var indexer = new RoslynProjectIndexer(settings, NullLogger<RoslynProjectIndexer>.Instance);
        var coordinator = new IndexCoordinator(repository, indexer, settings, NullLogger<IndexCoordinator>.Instance);

        await repository.InitializeAsync(CancellationToken.None);

        await coordinator.IndexAsync(CancellationToken.None);
        var initialResults = await repository.SearchSymbolsAsync("Demo.Calculator", "Method", "FixtureProject", 50, CancellationToken.None);
        Assert.Contains(initialResults, r => r.FullyQualifiedName.Contains("Add", StringComparison.Ordinal));

        var sourcePath = Path.Combine(_tempRoot, "Calculator.cs");
        await File.WriteAllTextAsync(sourcePath, """
            namespace Demo;

            public sealed class Calculator
            {
                public int Multiply(int left, int right) => left * right;
            }
            """);

        await coordinator.IndexAsync(CancellationToken.None);
        var refreshedResults = await repository.SearchSymbolsAsync("Demo.Calculator", "Method", "FixtureProject", 50, CancellationToken.None);

        Assert.DoesNotContain(refreshedResults, r => r.FullyQualifiedName.Contains("Add", StringComparison.Ordinal));
        Assert.Contains(refreshedResults, r => r.FullyQualifiedName.Contains("Multiply", StringComparison.Ordinal));
    }

    [Fact]
    public async Task QueryApis_ReturnSymbolSignatureDependencyAndSyntax()
    {
        Directory.CreateDirectory(_tempRoot);
        var fixtureProjectPath = CreateFixtureProject(_tempRoot);
        var dbPath = Path.Combine(_tempRoot, "index.sqlite");

        var settings = Options.Create(new ServerSettings
        {
            ProjectPaths = [fixtureProjectPath],
            DatabasePath = dbPath,
            EnableStartupIndexing = false,
            MaxSnippetLength = 500
        });

        var repository = new SqliteSymbolIndexRepository(new SqliteConnectionFactory(settings));
        var indexer = new RoslynProjectIndexer(settings, NullLogger<RoslynProjectIndexer>.Instance);
        var coordinator = new IndexCoordinator(repository, indexer, settings, NullLogger<IndexCoordinator>.Instance);

        await repository.InitializeAsync(CancellationToken.None);
        await coordinator.IndexAsync(CancellationToken.None);

        var symbol = (await repository.SearchSymbolsAsync("Demo.Calculator.Add", "Method", "FixtureProject", 1, CancellationToken.None)).Single();
        var signature = await repository.GetMethodSignatureAsync(symbol.FullyQualifiedName, CancellationToken.None);
        var dependencies = await repository.GetSymbolDependenciesAsync(symbol.FullyQualifiedName, "outgoing", 20, CancellationToken.None);
        var syntax = await repository.GetSymbolSyntaxAsync(symbol.FullyQualifiedName, CancellationToken.None);

        Assert.NotNull(signature);
        Assert.Contains("Add", signature, StringComparison.Ordinal);
        Assert.NotEmpty(dependencies);
        Assert.NotNull(syntax);
        Assert.Contains("Add", syntax!.Snippet, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    private static string CreateFixtureProject(string root)
    {
        var projectPath = Path.Combine(root, "FixtureProject.csproj");
        File.WriteAllText(projectPath, """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net8.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
            </Project>
            """);

        File.WriteAllText(Path.Combine(root, "Calculator.cs"), """
            namespace Demo;

            public sealed class Calculator
            {
                public int Add(int left, int right) => SumInternal(left, right);

                private static int SumInternal(int left, int right)
                {
                    return left + right;
                }
            }
            """);

        return projectPath;
    }
}
