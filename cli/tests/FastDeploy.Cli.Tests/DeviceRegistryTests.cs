using FastDeploy.Cli.Models;
using FastDeploy.Cli.Services;
using Xunit;

namespace FastDeploy.Cli.Tests;

public sealed class DeviceRegistryTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _registryPath;

    public DeviceRegistryTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"fastdeploy-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
        _registryPath = Path.Combine(_tempDir, "devices.json");
    }

    [Fact]
    public async Task UpsertGetListAndRemove_WorksCaseInsensitively()
    {
        var registry = new JsonDeviceRegistry(_registryPath);
        var now = DateTimeOffset.UtcNow;

        var device = new DeviceRecord(
            DeviceId: "Pixel7",
            Serial: "R5CR123456",
            MdnsServiceName: "adb-R5CR123456-abc",
            LastEndpoint: "192.168.1.42:37891",
            Model: "Pixel 7",
            RegisteredAtUtc: now,
            LastSeenAtUtc: now);

        await registry.UpsertAsync(device);

        // Re-open with a fresh instance to verify disk persistence
        var reloaded = new JsonDeviceRegistry(_registryPath);
        var fetched = await reloaded.GetAsync("pixel7");
        Assert.NotNull(fetched);
        Assert.Equal("R5CR123456", fetched!.Serial);
        Assert.Equal("192.168.1.42:37891", fetched.LastEndpoint);

        // Update existing record
        await reloaded.UpsertAsync(fetched with { LastEndpoint = "192.168.1.42:40001" });
        var list = await reloaded.ListAsync();
        Assert.Single(list);
        Assert.Equal("192.168.1.42:40001", list[0].LastEndpoint);

        // Remove
        Assert.True(await reloaded.RemoveAsync("PIXEL7"));
        Assert.False(await reloaded.RemoveAsync("PIXEL7"));
        Assert.Empty(await reloaded.ListAsync());
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
