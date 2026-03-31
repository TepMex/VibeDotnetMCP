using Microsoft.Extensions.Options;

namespace VibeDotnetMcp.Configuration;

internal sealed class ServerSettingsValidator : IValidateOptions<ServerSettings>
{
    public ValidateOptionsResult Validate(string? name, ServerSettings options)
    {
        if (options.MaxSnippetLength <= 0)
        {
            return ValidateOptionsResult.Fail("ServerSettings.MaxSnippetLength must be greater than zero.");
        }

        if (string.IsNullOrWhiteSpace(options.DatabasePath))
        {
            return ValidateOptionsResult.Fail("ServerSettings.DatabasePath is required.");
        }

        foreach (var projectPath in options.ProjectPaths)
        {
            if (string.IsNullOrWhiteSpace(projectPath))
            {
                return ValidateOptionsResult.Fail("ServerSettings.ProjectPaths contains an empty value.");
            }

            if (!Path.IsPathRooted(projectPath))
            {
                return ValidateOptionsResult.Fail($"Project path must be absolute: '{projectPath}'.");
            }

            if (!projectPath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            {
                return ValidateOptionsResult.Fail($"Project path must point to a .csproj file: '{projectPath}'.");
            }
        }

        return ValidateOptionsResult.Success;
    }
}
