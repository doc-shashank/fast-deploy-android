using System.CommandLine;
using FastDeploy.Cli.Commands;

namespace FastDeploy.Cli;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var rootCommand = BuildRootCommand();
        return await rootCommand.Parse(args).InvokeAsync();
    }

    public static RootCommand BuildRootCommand()
    {
        var rootCommand = new RootCommand(
            "FastDeploy CLI (v0.0.1) — Agent-friendly wireless Android APK deployment with on-device approval.");

        var jsonOption = new Option<bool>("--json")
        {
            Description = "Emit deterministic JSON output suitable for AI agents and automation.",
            Recursive = true
        };

        var adbPathOption = new Option<string?>("--adb-path")
        {
            Description = "Custom path to the adb executable (defaults to 'adb' on PATH).",
            Recursive = true
        };

        rootCommand.Options.Add(jsonOption);
        rootCommand.Options.Add(adbPathOption);

        rootCommand.Subcommands.Add(RegisterCommand.Build(jsonOption, adbPathOption));
        rootCommand.Subcommands.Add(DeployCommand.Build(jsonOption, adbPathOption));
        rootCommand.Subcommands.Add(ListCommand.Build(jsonOption, adbPathOption));
        rootCommand.Subcommands.Add(RemoveCommand.Build(jsonOption));
        rootCommand.Subcommands.Add(DoctorCommand.Build(jsonOption, adbPathOption));

        return rootCommand;
    }
}
