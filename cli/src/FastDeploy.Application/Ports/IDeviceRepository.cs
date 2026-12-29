using FastDeploy.Domain.Devices;

namespace FastDeploy.Application.Ports;

public interface IDeviceRepository
{
    string StorageLocation { get; }
    Task<IReadOnlyList<Device>> ListAllAsync(CancellationToken cancellationToken = default);
    Task<Device?> GetByIdAsync(string deviceId, CancellationToken cancellationToken = default);
    Task SaveAsync(Device device, CancellationToken cancellationToken = default);
    Task<bool> DeleteAsync(string deviceId, CancellationToken cancellationToken = default);
}
