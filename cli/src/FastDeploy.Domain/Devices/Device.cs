namespace FastDeploy.Domain.Devices;

public sealed class Device
{
    private Device(
        string deviceId,
        string? serial,
        string? mdnsServiceName,
        string? lastEndpoint,
        string? model,
        DateTimeOffset registeredAtUtc,
        DateTimeOffset lastSeenAtUtc)
    {
        DeviceId = deviceId;
        Serial = serial;
        MdnsServiceName = mdnsServiceName;
        LastEndpoint = lastEndpoint;
        Model = model;
        RegisteredAtUtc = registeredAtUtc;
        LastSeenAtUtc = lastSeenAtUtc;
    }

    public string DeviceId { get; private set; }
    public string? Serial { get; private set; }
    public string? MdnsServiceName { get; private set; }
    public string? LastEndpoint { get; private set; }
    public string? Model { get; private set; }
    public DateTimeOffset RegisteredAtUtc { get; private set; }
    public DateTimeOffset LastSeenAtUtc { get; private set; }

    public static Result<Device> Register(
        string deviceId,
        string? serial,
        string? mdnsServiceName,
        string? lastEndpoint,
        string? model,
        DateTimeOffset nowUtc)
    {
        if (!IsValidDeviceId(deviceId))
            return DeviceErrors.InvalidId(deviceId);

        return new Device(
            deviceId.Trim(),
            NormalizeOptional(serial),
            NormalizeOptional(mdnsServiceName),
            NormalizeOptional(lastEndpoint),
            NormalizeOptional(model),
            nowUtc,
            nowUtc);
    }

    public static Device Rehydrate(
        string deviceId,
        string? serial,
        string? mdnsServiceName,
        string? lastEndpoint,
        string? model,
        DateTimeOffset registeredAtUtc,
        DateTimeOffset lastSeenAtUtc)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        return new Device(deviceId, serial, mdnsServiceName, lastEndpoint, model, registeredAtUtc, lastSeenAtUtc);
    }

    public void UpdateRegistration(
        string? serial,
        string? mdnsServiceName,
        string? lastEndpoint,
        string? model,
        DateTimeOffset nowUtc)
    {
        Serial = NormalizeOptional(serial) ?? Serial;
        MdnsServiceName = NormalizeOptional(mdnsServiceName) ?? MdnsServiceName;
        LastEndpoint = NormalizeOptional(lastEndpoint) ?? LastEndpoint;
        Model = NormalizeOptional(model) ?? Model;
        LastSeenAtUtc = nowUtc;
    }

    public void RecordSeen(string? discoveredEndpoint, DateTimeOffset nowUtc)
    {
        if (!string.IsNullOrWhiteSpace(discoveredEndpoint))
        {
            LastEndpoint = discoveredEndpoint.Trim();
        }
        LastSeenAtUtc = nowUtc;
    }

    public bool MatchesTransport(string transportId)
    {
        if (string.IsNullOrWhiteSpace(transportId))
            return false;

        if (!string.IsNullOrWhiteSpace(LastEndpoint) &&
            string.Equals(transportId, LastEndpoint, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrWhiteSpace(MdnsServiceName) &&
            transportId.StartsWith(MdnsServiceName, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrWhiteSpace(Serial) &&
            string.Equals(transportId, Serial, StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    public bool MatchesMdnsService(string serviceName)
    {
        if (string.IsNullOrWhiteSpace(serviceName))
            return false;

        if (!string.IsNullOrWhiteSpace(MdnsServiceName) &&
            string.Equals(serviceName, MdnsServiceName, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrWhiteSpace(Serial) &&
            serviceName.Contains(Serial, StringComparison.OrdinalIgnoreCase))
            return true;

        return false;
    }

    public static bool IsValidDeviceId(string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            return false;

        var trimmed = deviceId.Trim();
        if (trimmed.Length is < 1 or > 64)
            return false;

        foreach (var ch in trimmed)
        {
            if (!(char.IsLetterOrDigit(ch) || ch is '-' or '_' or '.'))
                return false;
        }

        return true;
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
