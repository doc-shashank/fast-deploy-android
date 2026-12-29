using System.Text.Json;
using System.Text.Json.Serialization;

namespace FastDeploy.Cli.Services;

public sealed class OutputWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly bool _json;
    private readonly TextWriter _stdout;
    private readonly TextWriter _stderr;

    public OutputWriter(bool json, TextWriter? stdout = null, TextWriter? stderr = null)
    {
        _json = json;
        _stdout = stdout ?? Console.Out;
        _stderr = stderr ?? Console.Error;
    }

    public bool IsJson => _json;

    public void WriteResult(object payload, string plainMessage, bool isError = false)
    {
        if (_json)
        {
            _stdout.WriteLine(JsonSerializer.Serialize(payload, JsonOptions));
            return;
        }

        if (isError)
        {
            _stderr.WriteLine(plainMessage);
        }
        else
        {
            _stdout.WriteLine(plainMessage);
        }
    }

    public void WriteInfo(string message)
    {
        if (!_json)
        {
            _stdout.WriteLine(message);
        }
    }
}
