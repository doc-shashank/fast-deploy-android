using System.IO.Compression;
using System.Text;
using FastDeploy.Cli.Services;
using Xunit;

namespace FastDeploy.Cli.Tests;

public sealed class ApkInspectorTests : IDisposable
{
    private readonly string _tempDir;

    public ApkInspectorTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"fastdeploy-apk-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task InspectAsync_ExtractsManifestMetadataAndSha256()
    {
        var apkPath = Path.Combine(_tempDir, "sample.apk");
        var axml = BuildMinimalAxml(
            packageName: "com.example.demo",
            versionName: "1.4.2",
            versionCode: 42,
            appLabel: "Demo App");

        using (var zip = ZipFile.Open(apkPath, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("AndroidManifest.xml");
            await using var s = entry.Open();
            await s.WriteAsync(axml);
        }

        var inspector = new ApkInspector();
        var meta = await inspector.InspectAsync(apkPath);

        Assert.Equal("com.example.demo", meta.PackageName);
        Assert.Equal("1.4.2", meta.VersionName);
        Assert.Equal(42, meta.VersionCode);
        Assert.Equal("Demo App", meta.AppLabel);
        Assert.Equal(64, meta.Sha256.Length);
        Assert.True(meta.FileSizeBytes > 0);
    }

    [Fact]
    public async Task InspectAsync_ThrowsOnMissingFile()
    {
        var inspector = new ApkInspector();
        await Assert.ThrowsAsync<FileNotFoundException>(() =>
            inspector.InspectAsync(Path.Combine(_tempDir, "missing.apk")));
    }

    private static byte[] BuildMinimalAxml(string packageName, string versionName, int versionCode, string appLabel)
    {
        var strings = new[]
        {
            "manifest",
            "package",
            packageName,
            "versionName",
            versionName,
            "versionCode",
            "application",
            "label",
            appLabel
        };

        // Build UTF-8 string pool chunk (type 0x0001)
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
        while (stringDataMs.Position % 4 != 0)
        {
            stringDataMs.WriteByte(0);
        }

        var stringPoolHeaderSize = 28;
        var stringsStart = (uint)(stringPoolHeaderSize + strings.Length * 4);
        var stringPoolSize = stringsStart + (uint)stringDataMs.Length;

        byte[] stringPoolChunk;
        using (var ms = new MemoryStream())
        using (var bw = new BinaryWriter(ms))
        {
            bw.Write((ushort)0x0001); // RES_STRING_POOL_TYPE
            bw.Write((ushort)stringPoolHeaderSize);
            bw.Write(stringPoolSize);
            bw.Write((uint)strings.Length);
            bw.Write((uint)0); // styleCount
            bw.Write((uint)(1 << 8)); // UTF8_FLAG
            bw.Write(stringsStart);
            bw.Write((uint)0); // stylesStart
            foreach (var off in offsets)
            {
                bw.Write(off);
            }
            bw.Write(stringDataMs.ToArray());
            stringPoolChunk = ms.ToArray();
        }

        // Build <manifest> start element (type 0x0102)
        var manifestElement = BuildStartElement(
            elementNameIdx: 0,
            attributes:
            [
                (nameIdx: 1, rawValueIdx: 2, dataType: 0x03, typedData: 2),
                (nameIdx: 3, rawValueIdx: 4, dataType: 0x03, typedData: 4),
                (nameIdx: 5, rawValueIdx: -1, dataType: 0x10, typedData: versionCode)
            ]);

        // Build <application> start element (type 0x0102)
        var appElement = BuildStartElement(
            elementNameIdx: 6,
            attributes:
            [
                (nameIdx: 7, rawValueIdx: 8, dataType: 0x03, typedData: 8)
            ]);

        var totalSize = (uint)(8 + stringPoolChunk.Length + manifestElement.Length + appElement.Length);
        using var rootMs = new MemoryStream();
        using var rootBw = new BinaryWriter(rootMs);
        rootBw.Write((ushort)0x0003); // RES_XML_TYPE
        rootBw.Write((ushort)8);      // header size
        rootBw.Write(totalSize);
        rootBw.Write(stringPoolChunk);
        rootBw.Write(manifestElement);
        rootBw.Write(appElement);
        return rootMs.ToArray();
    }

    private static byte[] BuildStartElement(
        int elementNameIdx,
        (int nameIdx, int rawValueIdx, byte dataType, int typedData)[] attributes)
    {
        const ushort headerSize = 16;
        const ushort attrExtSize = 20;
        const ushort attrSize = 20;
        var chunkSize = (uint)(headerSize + attrExtSize + attributes.Length * attrSize);

        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);
        bw.Write((ushort)0x0102); // RES_XML_START_ELEMENT_TYPE
        bw.Write(headerSize);
        bw.Write(chunkSize);
        bw.Write(1); // lineNumber
        bw.Write(-1); // comment

        // ResXMLTree_attrExt
        bw.Write(-1); // ns
        bw.Write(elementNameIdx);
        bw.Write(attrExtSize); // attributeStart
        bw.Write(attrSize);    // attributeSize
        bw.Write((ushort)attributes.Length);
        bw.Write((ushort)0); // idIndex
        bw.Write((ushort)0); // classIndex
        bw.Write((ushort)0); // styleIndex

        foreach (var attr in attributes)
        {
            bw.Write(-1); // attr ns
            bw.Write(attr.nameIdx);
            bw.Write(attr.rawValueIdx);
            bw.Write((ushort)8); // typedValue size
            bw.Write((byte)0);   // res0
            bw.Write(attr.dataType);
            bw.Write(attr.typedData);
        }

        return ms.ToArray();
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }
}
