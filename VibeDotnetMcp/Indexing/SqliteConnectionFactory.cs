using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using VibeDotnetMcp.Configuration;

namespace VibeDotnetMcp.Indexing;

internal sealed class SqliteConnectionFactory(IOptions<ServerSettings> settings)
{
    private readonly ServerSettings _settings = settings.Value;

    public string DatabasePath => Path.GetFullPath(_settings.DatabasePath);

    public SqliteConnection Create()
    {
        var dbPath = DatabasePath;
        string? dbDirectory = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(dbDirectory))
        {
            Directory.CreateDirectory(dbDirectory);
        }

        return new SqliteConnection($"Data Source={dbPath}");
    }
}
