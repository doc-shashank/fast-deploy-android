using System.CommandLine;

namespace FastDeploy.Cli.Commands;

public sealed class GlobalCliOptions
{
    public Option<bool> Json { get; } = new("--json")
    {
        Description = "Emit deterministic JSON output suitable for AI agents and shell piping.",
        Recursive = true
    };

    public Option<bool> Silent { get; } = new("--silent")
    {
        Description = "Suppress non-essential diagnostic output.",
        Recursive = true
    };

    public Option<string?> AdbPath { get; } = new("--adb-path")
    {
        Description = "Custom path to the adb executable (defaults to 'adb' on PATH).",
        Recursive = true
    };
}
