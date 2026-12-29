using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using FastDeploy.Application.Ports;
using FastDeploy.Domain;
using FastDeploy.Domain.Deployments;

namespace FastDeploy.Infrastructure.Apk;

public sealed class ApkInspector : IApkInspector
{
    private const ushort ResXmlType = 0x0003;
    private const ushort ResStringPoolType = 0x0001;
    private const ushort ResXmlStartElementType = 0x0102;
    private const uint Utf8Flag = 1 << 8;

    private const byte TypeString = 0x03;
    private const byte TypeIntDec = 0x10;
    private const byte TypeIntHex = 0x11;

    public async Task<Result<ApkArtifact>> InspectAsync(string apkPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(apkPath) || !File.Exists(apkPath))
            return DeployErrors.ApkNotFound(apkPath);

        var fullPath = Path.GetFullPath(apkPath);
        var fileInfo = new FileInfo(fullPath);

        string sha256;
        await using (var fs = File.OpenRead(fullPath))
        {
            var hash = await SHA256.HashDataAsync(fs, cancellationToken);
            sha256 = Convert.ToHexString(hash).ToLowerInvariant();
        }

        byte[] manifestBytes;
        try
        {
            using var archive = ZipFile.OpenRead(fullPath);
            var entry = archive.GetEntry("AndroidManifest.xml");
            if (entry is null)
                return DeployErrors.InvalidApk("Invalid APK: missing AndroidManifest.xml.");

            await using var entryStream = entry.Open();
            using var ms = new MemoryStream();
            await entryStream.CopyToAsync(ms, cancellationToken);
            manifestBytes = ms.ToArray();
        }
        catch (Exception ex) when (ex is EndOfStreamException or InvalidDataException or IOException or ArgumentOutOfRangeException)
        {
            return DeployErrors.InvalidApk($"Invalid APK archive: {ex.Message}");
        }

        Result<ParsedManifest> parsedResult;
        try
        {
            parsedResult = ParseBinaryManifest(manifestBytes);
        }
        catch (Exception ex) when (ex is EndOfStreamException or InvalidDataException or IOException or ArgumentOutOfRangeException)
        {
            return DeployErrors.InvalidApk($"Invalid AndroidManifest.xml: {ex.Message}");
        }
        if (!parsedResult.IsSuccess)
            return parsedResult.Error!;

        var parsed = parsedResult.Value;
        var fallbackLabel = Path.GetFileNameWithoutExtension(fullPath);
        var appLabel = string.IsNullOrWhiteSpace(parsed.AppLabel) ? fallbackLabel : parsed.AppLabel;

        return ApkArtifact.Create(
            filePath: fullPath,
            packageName: parsed.PackageName,
            appLabel: appLabel,
            versionName: parsed.VersionName,
            versionCode: parsed.VersionCode,
            fileSizeBytes: fileInfo.Length,
            sha256: sha256);
    }

    private static Result<ParsedManifest> ParseBinaryManifest(byte[] data)
    {
        if (data.Length < 8)
            return DeployErrors.InvalidApk("Invalid AndroidManifest.xml: file is too small.");

        using var ms = new MemoryStream(data);
        using var br = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true);

        var rootType = br.ReadUInt16();
        var rootHeaderSize = br.ReadUInt16();
        var rootSize = br.ReadUInt32();

        if (rootType != ResXmlType)
            return DeployErrors.InvalidApk($"Unsupported AndroidManifest.xml header type: 0x{rootType:X4}.");

        if (rootHeaderSize < 8 || rootHeaderSize > data.Length)
            return DeployErrors.InvalidApk($"Invalid AndroidManifest.xml root header size: {rootHeaderSize}.");

        ms.Position = rootHeaderSize;
        var limit = Math.Min((long)rootSize, data.Length);

        string[] strings = [];
        string? packageName = null;
        string? versionName = null;
        long versionCode = 0;
        long versionCodeMajor = 0;
        string? appLabel = null;

        while (ms.Position + 8 <= limit)
        {
            var chunkStart = ms.Position;
            var chunkType = br.ReadUInt16();
            var chunkHeaderSize = br.ReadUInt16();
            var chunkSize = br.ReadUInt32();

            if (chunkSize < 8 || chunkStart + chunkSize > data.Length)
                break;

            if (chunkType == ResStringPoolType)
            {
                strings = ReadStringPool(data, (int)chunkStart, (int)chunkSize);
            }
            else if (chunkType == ResXmlStartElementType && strings.Length > 0)
            {
                var extStart = chunkStart + chunkHeaderSize;
                if (extStart + 20 <= chunkStart + chunkSize)
                {
                    ms.Position = extStart;
                    _ = br.ReadInt32();
                    var nameIdx = br.ReadInt32();
                    var attributeStart = br.ReadUInt16();
                    var attributeSize = br.ReadUInt16();
                    var attributeCount = br.ReadUInt16();

                    var elementName = GetString(strings, nameIdx);
                    var attrsBase = extStart + attributeStart;

                    if (elementName is "manifest" or "application")
                    {
                        for (var i = 0; i < attributeCount; i++)
                        {
                            var attrPos = attrsBase + (long)i * attributeSize;
                            if (attrPos + 20 > chunkStart + chunkSize) break;

                            ms.Position = attrPos;
                            _ = br.ReadInt32();
                            var attrNameIdx = br.ReadInt32();
                            var rawValueIdx = br.ReadInt32();
                            _ = br.ReadUInt16();
                            _ = br.ReadByte();
                            var dataType = br.ReadByte();
                            var typedData = br.ReadInt32();

                            var attrName = GetString(strings, attrNameIdx);
                            if (elementName == "manifest")
                            {
                                switch (attrName)
                                {
                                    case "package":
                                        packageName = ResolveStringValue(strings, rawValueIdx, dataType, typedData);
                                        break;
                                    case "versionName":
                                        versionName = ResolveStringValue(strings, rawValueIdx, dataType, typedData);
                                        break;
                                    case "versionCode":
                                        if (dataType is TypeIntDec or TypeIntHex) versionCode = (uint)typedData;
                                        break;
                                    case "versionCodeMajor":
                                        if (dataType is TypeIntDec or TypeIntHex) versionCodeMajor = (uint)typedData;
                                        break;
                                }
                            }
                            else if (elementName == "application" && attrName == "label")
                            {
                                var candidate = ResolveStringValue(strings, rawValueIdx, dataType, typedData);
                                if (!string.IsNullOrWhiteSpace(candidate)) appLabel = candidate;
                            }
                        }
                    }
                }
            }

            ms.Position = chunkStart + chunkSize;
        }

        if (string.IsNullOrWhiteSpace(packageName))
            return DeployErrors.InvalidApk("Invalid APK: could not extract package name from AndroidManifest.xml.");

        var fullVersionCode = (versionCodeMajor << 32) | (versionCode & 0xFFFFFFFFL);
        return new ParsedManifest(packageName, versionName, fullVersionCode, appLabel);
    }

    private static string[] ReadStringPool(byte[] data, int chunkStart, int chunkSize)
    {
        if (chunkSize < 28)
            throw new InvalidDataException("String pool chunk is too small.");

        using var ms = new MemoryStream(data, chunkStart, chunkSize, writable: false);
        using var br = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true);

        _ = br.ReadUInt16();
        var headerSize = br.ReadUInt16();
        _ = br.ReadUInt32();
        var stringCount = br.ReadUInt32();
        _ = br.ReadUInt32();
        var flags = br.ReadUInt32();
        var stringsStart = br.ReadUInt32();
        _ = br.ReadUInt32();

        if (headerSize < 28 || headerSize > chunkSize)
            throw new InvalidDataException("Invalid string pool header size.");
        if (stringsStart > (uint)chunkSize)
            throw new InvalidDataException("String pool data start exceeds chunk bounds.");
        var maxEntries = (uint)((chunkSize - headerSize) / 4);
        if (stringCount > maxEntries)
            throw new InvalidDataException($"String pool count {stringCount} exceeds chunk capacity {maxEntries}.");

        var isUtf8 = (flags & Utf8Flag) != 0;
        var offsets = new uint[stringCount];
        ms.Position = headerSize;
        for (var i = 0; i < stringCount; i++)
            offsets[i] = br.ReadUInt32();

        var result = new string[stringCount];
        for (var i = 0; i < stringCount; i++)
        {
            var strPos = (long)stringsStart + offsets[i];
            if (strPos < 0 || strPos >= chunkSize)
            {
                result[i] = string.Empty;
                continue;
            }

            ms.Position = strPos;
            if (isUtf8)
            {
                _ = ReadUtf8Length(br);
                var byteLen = ReadUtf8Length(br);
                if (byteLen < 0 || ms.Position + byteLen > chunkSize)
                    throw new InvalidDataException("UTF-8 string exceeds string pool chunk bounds.");
                result[i] = Encoding.UTF8.GetString(br.ReadBytes(byteLen));
            }
            else
            {
                var charLen = ReadUtf16Length(br);
                var byteLen = (long)charLen * 2;
                if (charLen < 0 || ms.Position + byteLen > chunkSize)
                    throw new InvalidDataException("UTF-16 string exceeds string pool chunk bounds.");
                result[i] = Encoding.Unicode.GetString(br.ReadBytes((int)byteLen));
            }
        }
        return result;
    }

    private static int ReadUtf8Length(BinaryReader br)
    {
        var b = br.ReadByte();
        return (b & 0x80) != 0 ? ((b & 0x7F) << 8) | br.ReadByte() : b;
    }

    private static int ReadUtf16Length(BinaryReader br)
    {
        var u = br.ReadUInt16();
        return (u & 0x8000) != 0 ? ((u & 0x7FFF) << 16) | br.ReadUInt16() : u;
    }

    private static string? ResolveStringValue(string[] strings, int rawValueIdx, byte dataType, int typedData)
    {
        if (rawValueIdx >= 0 && rawValueIdx < strings.Length) return strings[rawValueIdx];
        if (dataType == TypeString && typedData >= 0 && typedData < strings.Length) return strings[typedData];
        return null;
    }

    private static string? GetString(string[] strings, int index) =>
        index >= 0 && index < strings.Length ? strings[index] : null;

    private sealed record ParsedManifest(string PackageName, string? VersionName, long VersionCode, string? AppLabel);
}
