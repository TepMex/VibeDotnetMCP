namespace VibeDotnetMcp.Configuration;

internal sealed class ServerSettings
{
    public const string SectionName = "ServerSettings";

    public List<string> ProjectPaths { get; init; } = [];

    public string DatabasePath { get; init; } = ".data/vibedotnetmcp-index.sqlite";

    public int MaxSnippetLength { get; init; } = 500;

    public bool EnableStartupIndexing { get; init; } = true;
}
