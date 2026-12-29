using System.CommandLine;
using System.Text.Json;
using FastDeploy.Application.UseCases.Diagnostics;
using FastDeploy.Cli.Rendering;
using Microsoft.Extensions.DependencyInjection;

namespace FastDeploy.Cli.Commands.Diagnostics;

public sealed class LogcatCliCommand : Command
{
    private static readonly JsonSerializerOptions NdjsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public Option<string> DeviceOption { get; }
    public Option<string?> PackageOption { get; }
    public Option<string[]> TagOption { get; }
    public Option<string?> LevelOption { get; }
    public Option<bool> ClearOption { get; }
    public Option<int?> LinesOption { get; }
    public Option<bool> DumpOption { get; }
    public Option<bool> FollowOption { get; }
    public Option<int> TimeoutOption { get; }

    public LogcatCliCommand(GlobalCliOptions globalOptions, IServiceProvider services)
        : base("logcat", "Stream or snapshot Android logcat from a registered device (approval configurable in Companion App settings).")
    {
        DeviceOption = new Option<string>("--device", "-d")
        {
            Description = "Registered Device ID to read logs from.",
            Required = true
        };
        PackageOption = new Option<string?>("--package", "-p")
        {
            Description = "Optional Android package name to filter by its active PID."
        };
        TagOption = new Option<string[]>("--tag", "-t")
        {
            Description = "Optional logcat tag filter(s). Can be specified multiple times.",
            AllowMultipleArgumentsPerToken = true
        };
        LevelOption = new Option<string?>("--level", "-l")
        {
            Description = "Minimum logcat level: V, D, I, W, E, F, or S."
        };
        ClearOption = new Option<bool>("--clear", "-c")
        {
            Description = "Clear the device logcat buffer before reading."
        };
        LinesOption = new Option<int?>("--lines", "-n")
        {
            Description = "Capture a bounded snapshot of the last N lines (1-50000) and exit."
        };
        DumpOption = new Option<bool>("--dump")
        {
            Description = "Dump a bounded snapshot (default 100 lines) and exit."
        };
        FollowOption = new Option<bool>("--follow", "-f")
        {
            Description = "Stream logcat continuously until Ctrl+C (emits NDJSON when combined with --json)."
        };
        TimeoutOption = new Option<int>("--timeout")
        {
            Description = "Seconds to wait for human confirmation if enabled on the Android device (5-600).",
            DefaultValueFactory = _ => 60
        };

        Options.Add(DeviceOption);
        Options.Add(PackageOption);
        Options.Add(TagOption);
        Options.Add(LevelOption);
        Options.Add(ClearOption);
        Options.Add(LinesOption);
        Options.Add(DumpOption);
        Options.Add(FollowOption);
        Options.Add(TimeoutOption);

        SetAction(async (parseResult, cancellationToken) =>
        {
            await using var scope = services.CreateAsyncScope();
            var handler = scope.ServiceProvider.GetRequiredService<Handler>();
            var json = parseResult.GetValue(globalOptions.Json);
            var silent = parseResult.GetValue(globalOptions.Silent);
            var lines = parseResult.GetValue(LinesOption);
            var dump = parseResult.GetValue(DumpOption);
            var followFlag = parseResult.GetValue(FollowOption);

            // Snapshot mode when: --lines or --dump is specified, OR (--json without explicit --follow)
            var isFollow = followFlag || (!json && !dump && !lines.HasValue);

            return await handler.InvokeAsync(
                new GetLogcatCommand(
                    DeviceId: parseResult.GetValue(DeviceOption) ?? string.Empty,
                    PackageName: parseResult.GetValue(PackageOption),
                    Tags: parseResult.GetValue(TagOption) ?? [],
                    MinLevel: parseResult.GetValue(LevelOption),
                    ClearFirst: parseResult.GetValue(ClearOption),
                    Lines: lines,
                    Follow: isFollow,
                    TimeoutSeconds: parseResult.GetValue(TimeoutOption)),
                json: json,
                silent: silent,
                cancellationToken);
        });
    }

    public sealed class Handler(
        GetLogcatHandler useCaseHandler,
        CliOutputRenderer renderer)
    {
        public async Task<int> InvokeAsync(
            GetLogcatCommand command,
            bool json,
            bool silent,
            CancellationToken cancellationToken)
        {
            if (command.Follow)
            {
                var streamResult = await useCaseHandler.StreamAsync(
                    command,
                    line =>
                    {
                        if (silent) return;
                        if (json)
                        {
                            renderer.Console.Out.WriteLine(JsonSerializer.Serialize(new { line }, NdjsonOptions));
                        }
                        else
                        {
                            renderer.Console.Out.WriteLine(line);
                        }
                    },
                    cancellationToken);

                if (!streamResult.IsSuccess)
                    return renderer.WriteFailure(streamResult, json, silent);

                return ExitCodes.Success;
            }

            var snapshotResult = await useCaseHandler.GetSnapshotAsync(command, cancellationToken);
            if (!snapshotResult.IsSuccess)
                return renderer.WriteFailure(snapshotResult, json, silent);

            var data = snapshotResult.Value;
            var plainText = string.Join(Environment.NewLine, data.Lines);

            renderer.WriteSuccess(
                new
                {
                    status = "ok",
                    exitCode = ExitCodes.Success,
                    deviceId = data.DeviceId,
                    resolvedTarget = data.ResolvedTarget,
                    packageName = data.PackageName,
                    pid = data.Pid,
                    filter = data.FilterSummary,
                    autoApproved = data.AutoApproved,
                    lineCount = data.Lines.Count,
                    lines = data.Lines
                },
                plainText,
                json,
                silent);

            return ExitCodes.Success;
        }
    }
}
