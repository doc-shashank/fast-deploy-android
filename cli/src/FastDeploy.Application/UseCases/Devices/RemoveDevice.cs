using FastDeploy.Application.Ports;
using FastDeploy.Domain;
using FastDeploy.Domain.Devices;

namespace FastDeploy.Application.UseCases.Devices;

public sealed record RemoveDeviceCommand(string DeviceId);
public sealed record RemoveDeviceResponse(string DeviceId);

public sealed class RemoveDeviceHandler(IDeviceRepository repository)
{
    public async Task<Result<RemoveDeviceResponse>> HandleAsync(
        RemoveDeviceCommand command,
        CancellationToken cancellationToken = default)
    {
        if (!Device.IsValidDeviceId(command.DeviceId))
            return DeviceErrors.InvalidId(command.DeviceId);

        var deleted = await repository.DeleteAsync(command.DeviceId, cancellationToken);
        if (!deleted)
            return DeviceErrors.NotFound(command.DeviceId);

        return new RemoveDeviceResponse(command.DeviceId);
    }
}
