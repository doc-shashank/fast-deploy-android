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
