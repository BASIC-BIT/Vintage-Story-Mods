using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace BasicModManager;

internal sealed record Package(string Id, string Version, string Side, Dictionary<string, string> Dependencies);

internal static class Archive
{
    internal const long DownloadLimit = 128L * 1024 * 1024;
    private const long ExpandedLimit = 512L * 1024 * 1024;
    private const long MetadataLimit = 256 * 1024;
    private static readonly uint[] CrcTable = BuildCrcTable();

    internal static string Hash(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }

    internal static Package ReadMetadata(ZipArchive zip)
    {
        var entry = zip.GetEntry("modinfo.json") ?? throw new InvalidDataException("Missing root modinfo.json.");
        if (entry.Length > MetadataLimit) throw new InvalidDataException("modinfo.json exceeds the size limit.");
        using var stream = entry.Open();
        using var bounded = new MemoryStream();
        CopyBounded(stream, bounded, MetadataLimit);
        bounded.Position = 0;
        using var doc = JsonDocument.Parse(bounded, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        });
        var properties = doc.RootElement.EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value, StringComparer.OrdinalIgnoreCase);
        var id = properties["modid"].GetString() ?? throw new InvalidDataException("Missing mod ID.");
        var version = properties["version"].GetString() ?? throw new InvalidDataException("Missing mod version.");
        var sideValue = properties.GetValueOrDefault("side");
        var side = sideValue.ValueKind switch
        {
            JsonValueKind.Undefined => "universal",
            JsonValueKind.String => sideValue.GetString()!.ToLowerInvariant(),
            _ => throw new InvalidDataException("Invalid mod side in modinfo.json.")
        };
        if (side is not ("universal" or "server" or "client"))
            throw new InvalidDataException("Invalid mod side in modinfo.json.");
        var dependencies = properties.TryGetValue("dependencies", out var declared)
            ? declared.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? "", StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);
        return new Package(id, version, side, dependencies);
    }

    internal static Package Verify(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > DownloadLimit) throw new InvalidDataException("ZIP exceeds the download size limit.");
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        if (zip.Entries.Count > 16000) throw new InvalidDataException("Too many ZIP entries.");
        long total = 0;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName.TrimEnd('/');
            if (name.Contains('\\'))
                throw new InvalidDataException("ZIP entries must use forward slashes for loading on Linux.");
            if (!names.Add(name) || name.IndexOfAny([':', '\0']) >= 0 ||
                name.Split('/').Any(part => part is "" or "." or "..") ||
                (entry.ExternalAttributes >> 16 & 0xf000) == 0xa000)
                throw new InvalidDataException("ZIP contains an unsafe or duplicate entry path.");

            if (entry.Length > ExpandedLimit - total) throw new InvalidDataException("ZIP expands beyond the size limit.");
            using var contents = entry.Open();
            var actual = CopyBounded(contents, Stream.Null, entry.Length, entry.Crc32);
            if (actual != entry.Length) throw new InvalidDataException("ZIP entry length differs from its header.");
            total += actual;
        }
        return ReadMetadata(zip);
    }

    private static long CopyBounded(Stream input, Stream output, long limit, uint? expectedCrc = null)
    {
        var bytes = new byte[8192];
        long total = 0;
        var crc = uint.MaxValue;
        int count;
        while ((count = input.Read(bytes)) > 0)
        {
            total += count;
            if (total > limit) throw new InvalidDataException("ZIP entry exceeds its size limit.");
            if (expectedCrc.HasValue)
                for (var index = 0; index < count; index++)
                    crc = CrcTable[(crc ^ bytes[index]) & 0xff] ^ (crc >> 8);
            output.Write(bytes, 0, count);
        }
        if (expectedCrc.HasValue && ~crc != expectedCrc.Value)
            throw new InvalidDataException("ZIP entry checksum differs from its header.");
        return total;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint index = 0; index < table.Length; index++)
        {
            var value = index;
            for (var bit = 0; bit < 8; bit++)
                value = (value >> 1) ^ ((value & 1) == 0 ? 0 : 0xedb88320u);
            table[index] = value;
        }
        return table;
    }
}
