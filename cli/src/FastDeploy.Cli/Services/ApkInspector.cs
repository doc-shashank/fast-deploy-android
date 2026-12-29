using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using FastDeploy.Cli.Models;

namespace FastDeploy.Cli.Services;

public interface IApkInspector
{
    Task<ApkMetadata> InspectAsync(string apkPath, CancellationToken ct = default);
}

public sealed class ApkInspector : IApkInspector
{
    private const ushort ResXmlType = 0x0003;
    private const ushort ResStringPoolType = 0x0001;
    private const ushort ResXmlStartElementType = 0x0102;
    private const uint Utf8Flag = 1 << 8;

    private const byte TypeString = 0x03;
    private const byte TypeIntDec = 0x10;
    private const byte TypeIntHex = 0x11;

    public async Task<ApkMetadata> InspectAsync(string apkPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(apkPath) || !File.Exists(apkPath))
        {
            throw new FileNotFoundException($"APK file not found: {apkPath}", apkPath);
        }

        var fullPath = Path.GetFullPath(apkPath);
        var fileInfo = new FileInfo(fullPath);

        string sha256;
        await using (var fs = File.OpenRead(fullPath))
        {
            var hash = await SHA256.HashDataAsync(fs, ct);
            sha256 = Convert.ToHexString(hash).ToLowerInvariant();
        }

        byte[] manifestBytes;
        using (var archive = ZipFile.OpenRead(fullPath))
        {
            var entry = archive.GetEntry("AndroidManifest.xml")
                ?? throw new InvalidDataException("Invalid APK: missing AndroidManifest.xml.");

            await using var entryStream = entry.Open();
            using var ms = new MemoryStream();
            await entryStream.CopyToAsync(ms, ct);
            manifestBytes = ms.ToArray();
        }

        var parsed = ParseBinaryManifest(manifestBytes);
        var fallbackLabel = Path.GetFileNameWithoutExtension(fullPath);
        var appLabel = string.IsNullOrWhiteSpace(parsed.AppLabel) ? fallbackLabel : parsed.AppLabel;

        return new ApkMetadata(
            FilePath: fullPath,
            PackageName: parsed.PackageName,
            AppLabel: appLabel,
            VersionName: string.IsNullOrWhiteSpace(parsed.VersionName) ? "unknown" : parsed.VersionName,
            VersionCode: parsed.VersionCode,
            FileSizeBytes: fileInfo.Length,
            Sha256: sha256
        );
    }

    internal static ParsedManifest ParseBinaryManifest(byte[] data)
    {
        if (data.Length < 8)
        {
            throw new InvalidDataException("Invalid AndroidManifest.xml: file is too small.");
        }

        using var ms = new MemoryStream(data);
        using var br = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true);

        var rootType = br.ReadUInt16();
        var rootHeaderSize = br.ReadUInt16();
        var rootSize = br.ReadUInt32();

        if (rootType != ResXmlType)
        {
            throw new InvalidDataException($"Unsupported AndroidManifest.xml header type: 0x{rootType:X4}.");
        }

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
            {
                break;
            }

            if (chunkType == ResStringPoolType)
            {
                strings = ReadStringPool(data, (int)chunkStart, (int)chunkSize);
            }
            else if (chunkType == ResXmlStartElementType && strings.Length > 0)
            {
                // ResXMLTree_node header (16 bytes) followed by ResXMLTree_attrExt
                var extStart = chunkStart + chunkHeaderSize;
                if (extStart + 20 <= chunkStart + chunkSize)
                {
                    ms.Position = extStart;
                    _ = br.ReadInt32(); // ns
                    var nameIdx = br.ReadInt32();
                    var attributeStart = br.ReadUInt16();
                    var attributeSize = br.ReadUInt16();
                    var attributeCount = br.ReadUInt16();

                    var elementName = GetString(strings, nameIdx);
                    var attrsBase = extStart + attributeStart;

                    if (elementName == "manifest" || elementName == "application")
                    {
                        for (var i = 0; i < attributeCount; i++)
                        {
                            var attrPos = attrsBase + (long)i * attributeSize;
                            if (attrPos + 20 > chunkStart + chunkSize)
                            {
                                break;
                            }

                            ms.Position = attrPos;
                            _ = br.ReadInt32(); // attr ns
                            var attrNameIdx = br.ReadInt32();
                            var rawValueIdx = br.ReadInt32();
                            _ = br.ReadUInt16(); // typedValue size
                            _ = br.ReadByte();   // res0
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
                                        if (dataType == TypeIntDec || dataType == TypeIntHex)
                                        {
                                            versionCode = (uint)typedData;
                                        }
                                        break;
                                    case "versionCodeMajor":
                                        if (dataType == TypeIntDec || dataType == TypeIntHex)
                                        {
                                            versionCodeMajor = (uint)typedData;
                                        }
                                        break;
                                }
                            }
                            else if (elementName == "application" && attrName == "label")
                            {
                                var candidate = ResolveStringValue(strings, rawValueIdx, dataType, typedData);
                                if (!string.IsNullOrWhiteSpace(candidate))
                                {
                                    appLabel = candidate;
                                }
                            }
                        }
                    }
                }
            }

            ms.Position = chunkStart + chunkSize;
        }

        if (string.IsNullOrWhiteSpace(packageName))
        {
            throw new InvalidDataException("Invalid APK: could not extract package name from AndroidManifest.xml.");
        }

        var fullVersionCode = (versionCodeMajor << 32) | (versionCode & 0xFFFFFFFFL);
        return new ParsedManifest(packageName, versionName, fullVersionCode, appLabel);
    }

    private static string[] ReadStringPool(byte[] data, int chunkStart, int chunkSize)
    {
        using var ms = new MemoryStream(data, chunkStart, chunkSize, writable: false);
        using var br = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true);

        _ = br.ReadUInt16(); // type
        var headerSize = br.ReadUInt16();
        _ = br.ReadUInt32(); // size
        var stringCount = br.ReadUInt32();
        _ = br.ReadUInt32(); // styleCount
        var flags = br.ReadUInt32();
        var stringsStart = br.ReadUInt32();
        _ = br.ReadUInt32(); // stylesStart

        var isUtf8 = (flags & Utf8Flag) != 0;
        var offsets = new uint[stringCount];
        ms.Position = headerSize;
        for (var i = 0; i < stringCount; i++)
        {
            offsets[i] = br.ReadUInt32();
        }

        var result = new string[stringCount];
        for (var i = 0; i < stringCount; i++)
        {
            var strPos = (int)stringsStart + (int)offsets[i];
            if (strPos < 0 || strPos >= chunkSize)
            {
                result[i] = string.Empty;
                continue;
            }

            ms.Position = strPos;
            if (isUtf8)
            {
                _ = ReadUtf8Length(br); // UTF-16 char length
                var byteLen = ReadUtf8Length(br);
                var bytes = br.ReadBytes(byteLen);
                result[i] = Encoding.UTF8.GetString(bytes);
            }
            else
            {
                var charLen = ReadUtf16Length(br);
                var bytes = br.ReadBytes(charLen * 2);
                result[i] = Encoding.Unicode.GetString(bytes);
            }
        }

        return result;
    }

    private static int ReadUtf8Length(BinaryReader br)
    {
        var b = br.ReadByte();
        if ((b & 0x80) != 0)
        {
            var low = br.ReadByte();
            return ((b & 0x7F) << 8) | low;
        }
        return b;
    }

    private static int ReadUtf16Length(BinaryReader br)
    {
        var u = br.ReadUInt16();
        if ((u & 0x8000) != 0)
        {
            var low = br.ReadUInt16();
            return ((u & 0x7FFF) << 16) | low;
        }
        return u;
    }

    private static string? ResolveStringValue(string[] strings, int rawValueIdx, byte dataType, int typedData)
    {
        if (rawValueIdx >= 0 && rawValueIdx < strings.Length)
        {
            return strings[rawValueIdx];
        }

        if (dataType == TypeString && typedData >= 0 && typedData < strings.Length)
        {
            return strings[typedData];
        }

        return null;
    }

    private static string? GetString(string[] strings, int index)
    {
        return index >= 0 && index < strings.Length ? strings[index] : null;
    }

    internal sealed record ParsedManifest(
        string PackageName,
        string? VersionName,
        long VersionCode,
        string? AppLabel
    );
}
