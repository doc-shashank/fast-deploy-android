namespace FastDeploy.Domain.Devices;

public static class DeviceErrors
{
    public static Error InvalidId(string? deviceId) =>
        new("Device.InvalidId", $"Device ID '{deviceId}' must be 1-64 non-whitespace characters (letters, digits, '.', '_', '-').", ErrorType.Validation);

    public static Error PairingCodeRequired() =>
        new("Device.PairingCodeRequired", "--code is required when using --pair.", ErrorType.Validation);

    public static Error NotFound(string deviceId) =>
        new("Device.NotFound", $"Device '{deviceId}' is not registered.", ErrorType.NotFound);

    public static Error AlreadyRegistered(string deviceId) =>
        new("Device.AlreadyRegistered", $"Device '{deviceId}' is already registered. Use --force to update it.", ErrorType.Conflict);

    public static Error Offline(string deviceId) =>
        new("Device.Offline", $"Device '{deviceId}' could not be reached via Wireless ADB or mDNS.", ErrorType.Conflict);

    public static Error AmbiguousDiscovery() =>
        new("Device.AmbiguousDiscovery", "No unique device found. Pass --host <ip:port> or ensure Wireless Debugging is active on the same network.", ErrorType.Conflict);
}
