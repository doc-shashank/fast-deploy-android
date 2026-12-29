using System.Text.Json;
using FastDeploy.Application.Ports;
using FastDeploy.Domain.Devices;

namespace FastDeploy.Infrastructure.Persistence;

public sealed class JsonDeviceRepository : IDeviceRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public string StorageLocation { get; }

    public JsonDeviceRepository(string? registryPath = null)
    {
        if (!string.IsNullOrWhiteSpace(registryPath))
        {
            StorageLocation = registryPath;
        }
        else
        {
            var appData = System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData);
            StorageLocation = Path.Combine(appData, "FastDeploy", "devices.json");
        }
    }

    public async Task<IReadOnlyList<Device>> ListAllAsync(CancellationToken cancellationToken = default)
    {
        var doc = await LoadAsync(cancellationToken);
        return doc.Devices
            .OrderBy(d => d.DeviceId, StringComparer.OrdinalIgnoreCase)
            .Select(ToDomain)
            .ToList();
    }

    public async Task<Device?> GetByIdAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        var doc = await LoadAsync(cancellationToken);
        var match = doc.Devices.FirstOrDefault(d =>
            string.Equals(d.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase));
        return match is null ? null : ToDomain(match);
    }

    public async Task SaveAsync(Device device, CancellationToken cancellationToken = default)
    {
        var doc = await LoadAsync(cancellationToken);
        var model = ToPersistence(device);
        var idx = doc.Devices.FindIndex(d =>
            string.Equals(d.DeviceId, device.DeviceId, StringComparison.OrdinalIgnoreCase));

        if (idx >= 0)
            doc.Devices[idx] = model;
        else
            doc.Devices.Add(model);

        await PersistAsync(doc, cancellationToken);
    }

    public async Task<bool> DeleteAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        var doc = await LoadAsync(cancellationToken);
        var removed = doc.Devices.RemoveAll(d =>
            string.Equals(d.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase)) > 0;

        if (removed)
            await PersistAsync(doc, cancellationToken);

        return removed;
    }

    private async Task<DeviceRegistryFile> LoadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(StorageLocation))
            return new DeviceRegistryFile(1, []);

        await using var stream = File.OpenRead(StorageLocation);
        var doc = await JsonSerializer.DeserializeAsync<DeviceRegistryFile>(stream, JsonOptions, cancellationToken);
        return doc ?? new DeviceRegistryFile(1, []);
    }

    private async Task PersistAsync(DeviceRegistryFile doc, CancellationToken cancellationToken)
    {
        var dir = Path.GetDirectoryName(StorageLocation);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tempPath = StorageLocation + ".tmp";
        await using (var stream = File.Create(tempPath))
        {
            await JsonSerializer.SerializeAsync(stream, doc, JsonOptions, cancellationToken);
        }

        File.Move(tempPath, StorageLocation, overwrite: true);
    }

    private static Device ToDomain(DevicePersistenceModel m) =>
        Device.Rehydrate(m.DeviceId, m.Serial, m.MdnsServiceName, m.LastEndpoint, m.Model, m.RegisteredAtUtc, m.LastSeenAtUtc);

    private static DevicePersistenceModel ToPersistence(Device d) =>
        new(d.DeviceId, d.Serial, d.MdnsServiceName, d.LastEndpoint, d.Model, d.RegisteredAtUtc, d.LastSeenAtUtc);

    private sealed record DevicePersistenceModel(
        string DeviceId,
        string? Serial,
        string? MdnsServiceName,
        string? LastEndpoint,
        string? Model,
        DateTimeOffset RegisteredAtUtc,
        DateTimeOffset LastSeenAtUtc
    );

    private sealed record DeviceRegistryFile(int SchemaVersion, List<DevicePersistenceModel> Devices);
}
