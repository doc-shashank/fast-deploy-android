using System.Reflection;
using System.Runtime.InteropServices;
using FastDeploy.Application.Ports;

namespace FastDeploy.Infrastructure.Environment;

public sealed class CompanionApkLocator : ICompanionApkLocator
{
    public string? ResolveApkPath(string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
            return File.Exists(explicitPath) ? Path.GetFullPath(explicitPath) : null;

        var bundled = Path.Combine(AppContext.BaseDirectory, "companion", "fastdeploy-companion.apk");
        return File.Exists(bundled) ? bundled : null;
    }
}

public sealed class SystemHostEnvironmentInfo : IHostEnvironmentInfo
{
    public string MachineName => System.Environment.MachineName;
    public string RuntimeDescription => RuntimeInformation.FrameworkDescription;
    public string CliVersion =>
        (Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly())
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0]
        ?? "0.0.4";
}
