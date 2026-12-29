using System.Text.Json;
using System.Text.Json.Serialization;
using FastDeploy.Cli.Abstractions;
using FastDeploy.Domain;

namespace FastDeploy.Cli.Rendering;

public sealed class CliOutputRenderer(ICliConsole console)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public ICliConsole Console => console;

    public void WriteSuccess(object jsonPayload, string plainText, bool json, bool silent)
    {
        if (silent && !json)
            return;

        if (json)
        {
            console.Out.WriteLine(JsonSerializer.Serialize(jsonPayload, JsonOptions));
            return;
        }

        if (!string.IsNullOrEmpty(plainText))
        {
            console.Out.WriteLine(plainText);
        }
    }

    public int WriteFailure(Result result, bool json, bool silent)
    {
        return result.ToExitCode(console, json, silent);
    }
}

public static class CliResultExtensions
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static int ToExitCode(this Result result, ICliConsole console, bool json = false, bool silent = false)
    {
        if (result.IsSuccess)
            return ExitCodes.Success;

        var error = result.Error!;
        var exitCode = error.Type switch
        {
            ErrorType.Validation => ExitCodes.ValidationError,
            ErrorType.NotFound => ExitCodes.NotFound,
            ErrorType.Conflict => ExitCodes.Conflict,
            ErrorType.Unauthorized or ErrorType.Forbidden => ExitCodes.Unauthorized,
            _ => ExitCodes.GeneralError
        };

        if (json)
        {
            var payload = new
            {
                status = "error",
                exitCode,
                error = new
                {
                    code = error.Code,
                    description = error.Description,
                    type = error.Type.ToString()
                }
            };
            console.Error.WriteLine(JsonSerializer.Serialize(payload, JsonOptions));
        }
        else if (!silent)
        {
            console.Error.WriteLine($"Error [{error.Code}]: {error.Description}");
        }

        return exitCode;
    }
}
