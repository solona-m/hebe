using System.IO.Compression;
using System.Text.Json;
using Hebe.Core;

namespace Hebe.Updates;

/// <summary>
/// Unpacks a .pmp into a new folder. Every name and the meta.json are checked before anything is written, and the bytes
/// are counted as they are written, since a zip's own sizes can lie.
/// </summary>
/// <param name="freeSpace">Free bytes where the folder will be.</param>
/// <param name="featuresSupported">Asks Penumbra whether it knows the pack's RequiredFeatures.</param>
public sealed class PackUnpacker(Func<string, long> freeSpace, Func<IReadOnlyList<string>, bool> featuresSupported)
{
    public const int NewestFormat = 4;
    private const int MaxMetaBytes = 64 * 1024 * 1024;

    private static readonly uint[] Crc = [.. Enumerable.Range(0, 256).Select(i =>
    {
        uint c = (uint)i;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    })];

    public long MaxBytes { get; init; } = 8L << 30;
    public int MaxEntries { get; init; } = 100_000;

    /// <summary>Returns the pack's own name and version.</summary>
    public PackMeta Unpack(string pack, string folder, CancellationToken ct)
    {
        bool started = false;
        try
        {
            using var zip = ZipFile.OpenRead(pack);
            if (zip.Entries.Count > MaxEntries) throw new UpdateException(UpdateProblem.UnsafePack, "too many files");
            var files = new List<(ZipArchiveEntry Entry, string Path)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long announced = 0;
            foreach (var e in zip.Entries)
            {
                bool isFolder = e.FullName.EndsWith('/') || e.FullName.EndsWith('\\');
                var path = PackPaths.Inside(folder, isFolder ? e.FullName[..^1] : e.FullName);
                if (isFolder) continue;
                if (!seen.Add(path)) throw new UpdateException(UpdateProblem.UnsafePack, "two files with one name");
                if (string.Equals(Path.GetFileName(path), OtherManagers.HeliosphereFile, StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(path) == Path.GetFullPath(folder))
                    throw new UpdateException(UpdateProblem.UnsafePack, "holds Heliosphere's file");
                files.Add((e, path));
                announced += e.Length;
                if (announced > MaxBytes) throw new UpdateException(UpdateProblem.UnsafePack, "too large");
            }
            var meta = ReadMeta(zip.GetEntry("meta.json") ?? throw new UpdateException(UpdateProblem.BadPack, "no meta.json"));
            if (freeSpace(folder) < announced + (64 << 20)) throw new UpdateException(UpdateProblem.NoSpace);

            Directory.CreateDirectory(folder);
            started = true;
            long written = 0;
            var buffer = new byte[1 << 16];
            foreach (var (entry, path) in files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var from = entry.Open();
                using var to = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                uint crc = uint.MaxValue;
                int n;
                while ((n = from.Read(buffer)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    if ((written += n) > MaxBytes) throw new UpdateException(UpdateProblem.UnsafePack, "too large");
                    to.Write(buffer, 0, n);
                    foreach (byte b in buffer.AsSpan(0, n)) crc = Crc[(byte)(crc ^ b)] ^ (crc >> 8);
                }
                // .NET stops reading at the size the zip claims and says nothing, so a cut-off file shows only here
                if (~crc != entry.Crc32) throw new UpdateException(UpdateProblem.BadPack, "a file is damaged");
            }
            return meta;
        }
        catch (Exception e)
        {
            if (started) TryDelete(folder);
            if (e is InvalidDataException or JsonException or NotSupportedException) throw new UpdateException(UpdateProblem.BadPack, e.Message, e);
            if (e is IOException or UnauthorizedAccessException) throw new UpdateException(UpdateProblem.Disk, e.Message, e);
            throw;
        }
    }

    private PackMeta ReadMeta(ZipArchiveEntry entry)
    {
        using var ms = new MemoryStream();
        using (var s = entry.Open())
        {
            var buffer = new byte[1 << 16];
            int n;
            while ((n = s.Read(buffer)) > 0)
            {
                if (ms.Length + n > MaxMetaBytes) throw new UpdateException(UpdateProblem.UnsafePack, "meta.json too large");
                ms.Write(buffer, 0, n);
            }
        }
        var meta = PackMeta.Read(ms.ToArray());
        if (meta.Name.Length == 0) throw new UpdateException(UpdateProblem.BadPack, "no name");
        if (meta.FileVersion > NewestFormat) throw new UpdateException(UpdateProblem.NeedsNewerPenumbra, "format " + meta.FileVersion);
        if (meta.RequiredFeatures.Count > 0 && !featuresSupported(meta.RequiredFeatures)) throw new UpdateException(UpdateProblem.NeedsNewerPenumbra, "features");
        return meta;
    }

    private static void TryDelete(string folder)
    {
        try { Directory.Delete(folder, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
