using System.Text.Json;
using FastDeploy.Cli.Models;

namespace FastDeploy.Cli.Services;

public interface IDeviceRegistry
{
    Task<IReadOnlyList<DeviceRecord>> ListAsync(CancellationToken ct = default);
    Task<DeviceRecord?> GetAsync(string deviceId, CancellationToken ct = default);
    Task UpsertAsync(DeviceRecord record, CancellationToken ct = default);
    Task<bool> RemoveAsync(string deviceId, CancellationToken ct = default);
    string RegistryPath { get; }
}

public sealed class JsonDeviceRegistry : IDeviceRegistry
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public string RegistryPath { get; }

    public JsonDeviceRegistry(string? registryPath = null)
    {
        if (!string.IsNullOrWhiteSpace(registryPath))
        {
            RegistryPath = registryPath;
        }
        else
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            RegistryPath = Path.Combine(appData, "FastDeploy", "devices.json");
        }
    }

    public async Task<IReadOnlyList<DeviceRecord>> ListAsync(CancellationToken ct = default)
    {
        var doc = await LoadAsync(ct);
        return doc.Devices
            .OrderBy(d => d.DeviceId, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<DeviceRecord?> GetAsync(string deviceId, CancellationToken ct = default)
    {
        var doc = await LoadAsync(ct);
        return doc.Devices.FirstOrDefault(d =>
            string.Equals(d.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));
    }

    public async Task UpsertAsync(DeviceRecord record, CancellationToken ct = default)
    {
        var doc = await LoadAsync(ct);
        var idx = doc.Devices.FindIndex(d =>
            string.Equals(d.DeviceId, record.DeviceId, StringComparison.OrdinalIgnoreCase));

        if (idx >= 0)
        {
            doc.Devices[idx] = record;
        }
        else
        {
            doc.Devices.Add(record);
        }

        await SaveAsync(doc, ct);
    }

    public async Task<bool> RemoveAsync(string deviceId, CancellationToken ct = default)
    {
        var doc = await LoadAsync(ct);
        var removed = doc.Devices.RemoveAll(d =>
            string.Equals(d.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase)) > 0;

        if (removed)
        {
            await SaveAsync(doc, ct);
        }

        return removed;
    }

    private async Task<DeviceRegistryDocument> LoadAsync(CancellationToken ct)
    {
        if (!File.Exists(RegistryPath))
        {
            return new DeviceRegistryDocument(1, []);
        }

        await using var stream = File.OpenRead(RegistryPath);
        var doc = await JsonSerializer.DeserializeAsync<DeviceRegistryDocument>(stream, JsonOptions, ct);
        return doc ?? new DeviceRegistryDocument(1, []);
    }

    private async Task SaveAsync(DeviceRegistryDocument doc, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(RegistryPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tempPath = RegistryPath + ".tmp";
        await using (var stream = File.Create(tempPath))
        {
            await JsonSerializer.SerializeAsync(stream, doc, JsonOptions, ct);
        }

        File.Move(tempPath, RegistryPath, overwrite: true);
    }
}
