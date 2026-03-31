using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using VibeDotnetMcp.Configuration;
using VibeDotnetMcp.Indexing;
using VibeDotnetMcp.Tools;

var builder = Host.CreateApplicationBuilder(args);

// Configure all logs to go to stderr (stdout is used for the MCP protocol messages).
builder.Logging.AddConsole(o => o.LogToStandardErrorThreshold = LogLevel.Trace);

builder.Configuration
    .AddJsonFile("ServerSettings.json", optional: true, reloadOnChange: false)
    .AddEnvironmentVariables();

builder.Services
    .AddOptions<ServerSettings>()
    .Bind(builder.Configuration.GetSection(ServerSettings.SectionName))
    .ValidateOnStart();
builder.Services.AddSingleton<Microsoft.Extensions.Options.IValidateOptions<ServerSettings>, ServerSettingsValidator>();

builder.Services.AddSingleton<SqliteConnectionFactory>();
builder.Services.AddSingleton<ISymbolIndexRepository, SqliteSymbolIndexRepository>();
builder.Services.AddSingleton<RoslynProjectIndexer>();
builder.Services.AddSingleton<IndexCoordinator>();
builder.Services.AddHostedService<StartupIndexHostedService>();

// Add the MCP services: the transport to use (stdio) and the tools to register.
builder.Services
    .AddMcpServer()
    .WithStdioServerTransport()
    .WithTools<CodeIndexTools>();

await builder.Build().RunAsync();
