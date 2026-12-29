namespace FastDeploy.Cli.Models;

public sealed record DeviceRecord(
    string DeviceId,
    string? Serial,
    string? MdnsServiceName,
    string? LastEndpoint,
    string? Model,
    DateTimeOffset RegisteredAtUtc,
    DateTimeOffset LastSeenAtUtc
);

public sealed record DeviceRegistryDocument(
    int SchemaVersion,
    List<DeviceRecord> Devices
);
