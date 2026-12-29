using System.CommandLine;

namespace FastDeploy.Cli.Commands.Devices;

public sealed class DeviceCliCommand : Command
{
    public DeviceCliCommand(GlobalCliOptions globalOptions, IServiceProvider services)
        : base("device", "Manage registered wireless Android devices.")
    {
        Subcommands.Add(new RegisterDeviceCliCommand(globalOptions, services));
        Subcommands.Add(new ListDevicesCliCommand(globalOptions, services));
        Subcommands.Add(new RemoveDeviceCliCommand(globalOptions, services));
    }
}
