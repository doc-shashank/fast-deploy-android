using System.CommandLine;
using System.Text;
using FastDeploy.Cli.Services;

namespace FastDeploy.Cli.Commands;

public static class ListCommand
{
    public static Command Build(Option<bool> jsonOption, Option<string?> adbPathOption)
    {
        var command = new Command("list", "List registered devices and their live Wireless ADB reachability.");

        command.SetAction(async (parseResult, ct) =>
        {
            var json = parseResult.GetValue(jsonOption);
            var adbPath = parseResult.GetValue(adbPathOption);

            var output = new OutputWriter(json);
            var registry = new JsonDeviceRegistry();
            var adb = new AdbRunner(adbPath);

            var devices = await registry.ListAsync(ct);
            var adbAvailable = await adb.GetVersionAsync(ct) is not null;
            var onlineTransports = adbAvailable ? await adb.ListDevicesAsync(ct) : [];
            var mdnsServices = adbAvailable ? await adb.ListMdnsServicesAsync(ct) : [];

            var rows = devices.Select(d =>
            {
                var isOnline = onlineTransports.Any(t =>
                    string.Equals(t.State, "device", StringComparison.OrdinalIgnoreCase) &&
                    ((!string.IsNullOrWhiteSpace(d.LastEndpoint) && string.Equals(t.TransportId, d.LastEndpoint, StringComparison.OrdinalIgnoreCase)) ||
                     (!string.IsNullOrWhiteSpace(d.MdnsServiceName) && t.TransportId.StartsWith(d.MdnsServiceName, StringComparison.OrdinalIgnoreCase)) ||
                     (!string.IsNullOrWhiteSpace(d.Serial) && string.Equals(t.TransportId, d.Serial, StringComparison.OrdinalIgnoreCase))));

                var mdnsMatch = mdnsServices.FirstOrDefault(m =>
                    m.ServiceType.Contains("_adb-tls-connect", StringComparison.OrdinalIgnoreCase) &&
                    ((!string.IsNullOrWhiteSpace(d.MdnsServiceName) && string.Equals(m.ServiceName, d.MdnsServiceName, StringComparison.OrdinalIgnoreCase)) ||
                     (!string.IsNullOrWhiteSpace(d.Serial) && m.ServiceName.Contains(d.Serial, StringComparison.OrdinalIgnoreCase))));

                var status = isOnline
                    ? "online"
                    : mdnsMatch is not null
                        ? "mdns_discovered"
                        : adbAvailable ? "offline" : "adb_unavailable";

                return new
                {
                    deviceId = d.DeviceId,
                    model = d.Model,
                    serial = d.Serial,
                    endpoint = mdnsMatch?.Endpoint ?? d.LastEndpoint,
                    mdnsServiceName = d.MdnsServiceName,
                    status,
                    lastSeenAtUtc = d.LastSeenAtUtc
                };
            }).ToList();

            var sb = new StringBuilder();
            if (rows.Count == 0)
            {
                sb.Append("No devices registered. Use 'fastdeploy register <device-id> ...' to add one.");
            }
            else
            {
                sb.AppendLine("DEVICE_ID\tSTATUS\tMODEL\tENDPOINT");
                foreach (var r in rows)
                {
                    sb.AppendLine($"{r.deviceId}\t{r.status}\t{r.model ?? "-"}\t{r.endpoint ?? "-"}");
                }
            }

            output.WriteResult(
                new { status = "ok", exitCode = ExitCodes.Success, count = rows.Count, devices = rows },
                sb.ToString().TrimEnd());

            return ExitCodes.Success;
        });

        return command;
    }
}
