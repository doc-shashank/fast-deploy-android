using System.IO.Compression;
using System.Text;
using FastDeploy.Domain;
using FastDeploy.Domain.Devices;
using FastDeploy.Infrastructure.Adb;
using FastDeploy.Infrastructure.Apk;
using FastDeploy.Infrastructure.Persistence;
using Xunit;

namespace FastDeploy.UnitTests.Infrastructure;

public sealed class AdbAndApkTests : IDisposable
{
    private readonly string _tempDir;

    public AdbAndApkTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"fastdeploy-infra-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void ParseDevicesAndMdnsOutput_ParsesCorrectly()
    {
        const string devicesOut = """
            List of devices attached
            192.168.1.42:37891     device product:panther model:Pixel_7 device:panther transport_id:4
            192.168.1.99:5555      offline
            """;

        var devices = AdbGateway.ParseDevicesOutput(devicesOut);
        Assert.Equal(2, devices.Count);
        Assert.Equal("Pixel_7", devices[0].Model);
        Assert.Equal("offline", devices[1].State);

        const string mdnsOut = """
            List of discovered mdns services
            adb-R5CR123456-xyz	_adb-tls-connect._tcp	192.168.1.42:41235
            """;
        var services = AdbGateway.ParseMdnsOutput(mdnsOut);
        Assert.Single(services);
        Assert.Equal("192.168.1.42:41235", services[0].Endpoint);
    }

    [Fact]
    public void ParseForwardsOutput_ParsesEntriesCorrectly()
    {
        const string forwardsOut = """
            192.168.1.42:37891 tcp:54321 tcp:47832
            192.168.1.42:37891 tcp:8081 tcp:8081
            emulator-5554 tcp:55111 tcp:47832
            """;

        var forwards = AdbGateway.ParseForwardsOutput(forwardsOut);
        Assert.Equal(3, forwards.Count);
        Assert.Equal("192.168.1.42:37891", forwards[0].Target);
        Assert.Equal("tcp:54321", forwards[0].Local);
        Assert.Equal("tcp:47832", forwards[0].Remote);
        Assert.Equal("emulator-5554", forwards[2].Target);
    }

    [Fact]
    public void ParseDeviceIpAddresses_PrioritizesWifiAndHotspotAndExcludesCellularAndLoopback()
    {
        const string ipAddrOut = """
            1: lo: <LOOPBACK,UP,LOWER_UP> mtu 65536
                inet 127.0.0.1/8 scope host lo
            12: rmnet_data0: <UP,LOWER_UP> mtu 1500
                inet 10.123.45.67/30 scope global rmnet_data0
            15: tun0: <POINTOPOINT,UP,LOWER_UP> mtu 1500
                inet 10.8.0.2/32 scope global tun0
            20: eth0: <BROADCAST,MULTICAST,UP,LOWER_UP> mtu 1500
                inet 192.168.50.10/24 brd 192.168.50.255 scope global eth0
            31: ap0: <BROADCAST,MULTICAST,UP,LOWER_UP> mtu 1500
                inet 192.168.43.1/24 brd 192.168.43.255 scope global ap0
            32: wlan0: <BROADCAST,MULTICAST,UP,LOWER_UP> mtu 1500
                inet 169.254.12.34/16 scope link wlan0
                inet 192.168.1.42/24 brd 192.168.1.255 scope global wlan0
            """;

        var ips = AdbGateway.ParseDeviceIpAddresses(ipAddrOut);

        Assert.Equal(["192.168.43.1", "192.168.1.42", "192.168.50.10"], ips);
    }

    [Fact]
    public async Task JsonDeviceRepository_PersistsAndReloadsDevices()
    {
        var path = Path.Combine(_tempDir, "devices.json");
        var repo = new JsonDeviceRepository(path);
        var now = DateTimeOffset.UtcNow;

        var device = Device.Register("Pixel7", "SER1", "adb-SER1", "192.168.1.42:5555", "Pixel 7", now).Value;
        await repo.SaveAsync(device);

        var reloaded = new JsonDeviceRepository(path);
        var fetched = await reloaded.GetByIdAsync("pixel7");
        Assert.NotNull(fetched);
        Assert.Equal("SER1", fetched!.Serial);
        Assert.True(await reloaded.DeleteAsync("PIXEL7"));
        Assert.Empty(await reloaded.ListAllAsync());
    }

    [Fact]
    public async Task ApkInspector_ExtractsManifestAndSha256()
    {
        var apkPath = Path.Combine(_tempDir, "sample.apk");
        using (var zip = ZipFile.Open(apkPath, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("AndroidManifest.xml");
            await using var s = entry.Open();
            await s.WriteAsync(BuildMinimalAxml("com.example.demo", "1.4.2", 42, "Demo App"));
        }

        var inspector = new ApkInspector();
        var result = await inspector.InspectAsync(apkPath);

        Assert.True(result.IsSuccess);
        Assert.Equal("com.example.demo", result.Value.PackageName);
        Assert.Equal("1.4.2", result.Value.VersionName);
        Assert.Equal(42, result.Value.VersionCode);
        Assert.Equal("Demo App", result.Value.AppLabel);

        var missing = await inspector.InspectAsync(Path.Combine(_tempDir, "missing.apk"));
        Assert.False(missing.IsSuccess);
        Assert.Equal(ErrorType.Validation, missing.Error!.Type);
    }

    [Fact]
    public async Task LaunchCompanionArgs_IncludesWaitFlag()
    {
        var stubPath = Path.Combine(_tempDir, "echo-adb.cmd");
        await File.WriteAllTextAsync(stubPath, "@echo off\r\necho %*\r\n");

        var gateway = new AdbGateway(stubPath);
        var result = await gateway.LaunchCompanionForConfirmationAsync(
            "192.168.1.42:37000",
            "com.quartztech.fastdeploy/.MainActivity",
            "tok-123",
            "req-456");

        Assert.True(result.IsSuccess);
        var tokens = result.StdOut.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        var startIdx = Array.IndexOf(tokens, "start");
        Assert.True(startIdx >= 0 && startIdx + 1 < tokens.Length, $"Unexpected argv: '{result.StdOut}'");
        Assert.Equal("-W", tokens[startIdx + 1]);
    }

    [Fact]
    public async Task ApkInspector_MalformedStringPoolWithOversizedCount_ReturnsValidationErrorWithoutThrowing()
    {
        var oversizedApkPath = Path.Combine(_tempDir, "oversized-pool.apk");
        using (var zip = ZipFile.Open(oversizedApkPath, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("AndroidManifest.xml");
            await using var s = entry.Open();

            // Root ResXML (8 bytes) + ResStringPool (64 bytes) declaring stringCount = 50000
            using var ms = new MemoryStream();
            using var bw = new BinaryWriter(ms);
            bw.Write((ushort)0x0003); // ResXmlType
            bw.Write((ushort)8);      // rootHeaderSize
            bw.Write((uint)72);       // rootSize

            bw.Write((ushort)0x0001); // ResStringPoolType
            bw.Write((ushort)28);     // headerSize
            bw.Write((uint)64);       // chunkSize
            bw.Write((uint)50000);    // oversized stringCount
            bw.Write((uint)0);        // styleCount
            bw.Write((uint)(1 << 8)); // UTF-8 flag
            bw.Write((uint)28);       // stringsStart
            bw.Write((uint)0);        // stylesStart
            bw.Write(new byte[36]);   // remaining bytes of 64-byte chunk

            await s.WriteAsync(ms.ToArray());
        }

        var inspector = new ApkInspector();
        var oversizedRes = await inspector.InspectAsync(oversizedApkPath);

        Assert.False(oversizedRes.IsSuccess);
        Assert.Equal("Apk.InvalidManifest", oversizedRes.Error!.Code);
        Assert.Equal(ErrorType.Validation, oversizedRes.Error.Type);

        // Second case: truncated UTF-8 string length bytes at end of string pool chunk
        var truncatedApkPath = Path.Combine(_tempDir, "truncated-utf8.apk");
        using (var zip = ZipFile.Open(truncatedApkPath, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("AndroidManifest.xml");
            await using var s = entry.Open();

            using var ms = new MemoryStream();
            using var bw = new BinaryWriter(ms);
            bw.Write((ushort)0x0003); // ResXmlType
            bw.Write((ushort)8);
            bw.Write((uint)(8 + 33));

            bw.Write((ushort)0x0001); // ResStringPoolType
            bw.Write((ushort)28);     // headerSize
            bw.Write((uint)33);       // chunkSize (only 1 byte after offset table!)
            bw.Write((uint)1);        // stringCount = 1
            bw.Write((uint)0);
            bw.Write((uint)(1 << 8)); // UTF-8 flag
            bw.Write((uint)32);       // stringsStart = 32
            bw.Write((uint)0);
            bw.Write((uint)0);        // offset[0] = 0 -> strPos = 32
            bw.Write((byte)0x80);     // multi-byte UTF-8 length truncated mid-sequence!

            await s.WriteAsync(ms.ToArray());
        }

        var truncatedRes = await inspector.InspectAsync(truncatedApkPath);
        Assert.False(truncatedRes.IsSuccess);
        Assert.Equal("Apk.InvalidManifest", truncatedRes.Error!.Code);
        Assert.Equal(ErrorType.Validation, truncatedRes.Error.Type);
    }

    [Fact]
    public async Task JsonDeviceRepository_ConcurrentSaves_SucceedWithoutFileCollision()
    {
        var path = Path.Combine(_tempDir, "concurrent-devices.json");
        var repo = new JsonDeviceRepository(path);
        var now = DateTimeOffset.UtcNow;

        var tasks = Enumerable.Range(0, 16)
            .Select(i => Task.Run(async () =>
            {
                var device = Device.Register($"dev-{i:D2}", $"SER-{i:D2}", $"adb-SER-{i:D2}", $"192.168.1.{10 + i}:5555", "Pixel", now).Value;
                await repo.SaveAsync(device);
            }))
            .ToArray();

        await Task.WhenAll(tasks);

        var reloaded = new JsonDeviceRepository(path);
        var all = await reloaded.ListAllAsync();
        Assert.Equal(16, all.Count);
    }

    [Fact]
    public void InnoSetupScript_Dotnet10Check_UsesLiteralPhraseFlag()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? issPath = null;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "installer", "fastdeploy.iss");
            if (File.Exists(candidate))
            {
                issPath = candidate;
                break;
            }
            dir = dir.Parent;
        }

        Assert.NotNull(issPath);
        var content = File.ReadAllText(issPath!);
        Assert.Contains("/L /C:\"Microsoft.NETCore.App 10.\"", content);
    }

    private static byte[] BuildMinimalAxml(string packageName, string versionName, int versionCode, string appLabel)
    {
        var strings = new[] { "manifest", "package", packageName, "versionName", versionName, "versionCode", "application", "label", appLabel };
        using var stringDataMs = new MemoryStream();
        var offsets = new List<uint>();
        foreach (var str in strings)
        {
            offsets.Add((uint)stringDataMs.Position);
            var utf8 = Encoding.UTF8.GetBytes(str);
            stringDataMs.WriteByte((byte)str.Length);
            stringDataMs.WriteByte((byte)utf8.Length);
            stringDataMs.Write(utf8);
            stringDataMs.WriteByte(0);
        }
        while (stringDataMs.Position % 4 != 0) stringDataMs.WriteByte(0);

        const int headerSize = 28;
        var stringsStart = (uint)(headerSize + strings.Length * 4);
        var poolSize = stringsStart + (uint)stringDataMs.Length;

        byte[] poolChunk;
        using (var ms = new MemoryStream())
        using (var bw = new BinaryWriter(ms))
        {
            bw.Write((ushort)0x0001);
            bw.Write((ushort)headerSize);
            bw.Write(poolSize);
            bw.Write((uint)strings.Length);
            bw.Write((uint)0);
            bw.Write((uint)(1 << 8));
            bw.Write(stringsStart);
            bw.Write((uint)0);
            foreach (var off in offsets) bw.Write(off);
            bw.Write(stringDataMs.ToArray());
            poolChunk = ms.ToArray();
        }

        var manifestEl = BuildStartElement(0, [(1, 2, 0x03, 2), (3, 4, 0x03, 4), (5, -1, 0x10, versionCode)]);
        var appEl = BuildStartElement(6, [(7, 8, 0x03, 8)]);

        using var rootMs = new MemoryStream();
        using var rootBw = new BinaryWriter(rootMs);
        rootBw.Write((ushort)0x0003);
        rootBw.Write((ushort)8);
        rootBw.Write((uint)(8 + poolChunk.Length + manifestEl.Length + appEl.Length));
        rootBw.Write(poolChunk);
        rootBw.Write(manifestEl);
        rootBw.Write(appEl);
        return rootMs.ToArray();
    }

    private static byte[] BuildStartElement(int elementNameIdx, (int nameIdx, int rawIdx, byte dataType, int typedData)[] attrs)
    {
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write((ushort)0x0102);
        bw.Write((ushort)16);
        bw.Write((uint)(16 + 20 + attrs.Length * 20));
        bw.Write(1);
        bw.Write(-1);
        bw.Write(-1);
        bw.Write(elementNameIdx);
        bw.Write((ushort)20);
        bw.Write((ushort)20);
        bw.Write((ushort)attrs.Length);
        bw.Write((ushort)0);
        bw.Write((ushort)0);
        bw.Write((ushort)0);
        foreach (var a in attrs)
        {
            bw.Write(-1);
            bw.Write(a.nameIdx);
            bw.Write(a.rawIdx);
            bw.Write((ushort)8);
            bw.Write((byte)0);
            bw.Write(a.dataType);
            bw.Write(a.typedData);
        }
        return ms.ToArray();
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
    }
}
