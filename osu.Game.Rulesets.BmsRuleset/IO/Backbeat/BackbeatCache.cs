using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;

namespace osu.Game.Rulesets.BmsRuleset.IO.Backbeat;

internal sealed class BackbeatCache : IDisposable
{
    // Earlier development builds could share inodes with Backbeat. Never reuse those cache entries.
    public const string DIRECTORY_NAME = "bms-backbeat-v2";
    public const int COPY_LIMIT_MIB = 512;
    internal const string STAGING_DIRECTORY = ".staging";
    private const string copy_ledger_name = "copied-bytes";
    private static readonly HashSet<string> reserved_names = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "CLOCK$", "CONIN$", "CONOUT$",
    };

    private readonly string root;
    private readonly string staging;
    private readonly FileStream writeLock;
    private readonly long copyLimit;
    private long? previouslyMaterialisedBytes;

    public BackbeatCache(string root, string storeRoot, long copyLimit = COPY_LIMIT_MIB * 1024L * 1024)
    {
        this.root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        this.copyLimit = copyLimit;
        if (contains(storeRoot, this.root) || contains(this.root, storeRoot))
            throw new InvalidDataException("The Backbeat store and ruleset cache must be in separate locations.");

        RequirePlainPath(this.root);
        Directory.CreateDirectory(this.root);
        var lockPath = Path.Combine(this.root, ".lock");
        RequirePlainPath(lockPath);
        writeLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        staging = Path.Combine(this.root, STAGING_DIRECTORY);
        try
        {
            clearStaging();
        }
        catch
        {
            writeLock.Dispose();
            throw;
        }
    }

    public CacheUsage Usage { get; private set; }

    public string PrepareGroup(BackbeatStoreReader store, string assetSet, CancellationToken cancellationToken)
    {
        var assets = store.ReadAssets(assetSet, cancellationToken);
        var paths = new Dictionary<string, (string Spelling, bool Directory)>(StringComparer.OrdinalIgnoreCase);
        foreach (var asset in assets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            validateAssetPath(asset.Path, paths);
        }

        var group = Path.Combine(root, assetSet);
        var files = Path.Combine(group, "files");
        RequirePlainPath(files);
        var stageFiles = Path.Combine(staging, "files");
        var existing = Directory.Exists(files);
        var usage = new CacheUsage();
        try
        {
            if (!existing)
                Directory.CreateDirectory(stageFiles);

            foreach (var asset in assets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var target = Path.Combine(existing ? files : stageFiles, asset.Path);

                if (existing)
                {
                    RequirePlainPath(target);
                    if (!matches(target, asset, cancellationToken))
                    {
                        // Replace the directory entry so a damaged file is never opened for writing in place.
                        Directory.CreateDirectory(staging);
                        var replacement = Path.Combine(staging, "replacement");
                        copyAsset(store, asset, replacement, cancellationToken);
                        cancellationToken.ThrowIfCancellationRequested();
                        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                        File.Move(replacement, target, overwrite: true);
                    }
                    continue;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                requireCopySpace(asset.Size, usage);
                copyAsset(store, asset, target, cancellationToken);
                if (asset.Inline)
                    usage.InlineBytes += asset.Size;
                else
                {
                    usage.CopiedFiles++;
                    usage.CopiedBytes += asset.Size;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!existing)
            {
                var materialised = usage.CopiedBytes + usage.InlineBytes;
                File.WriteAllText(Path.Combine(staging, copy_ledger_name), materialised.ToString(CultureInfo.InvariantCulture));
                Directory.Move(staging, group);
                previouslyMaterialisedBytes += materialised;
                var total = Usage;
                total.InlineBytes += usage.InlineBytes;
                total.CopiedBytes += usage.CopiedBytes;
                total.CopiedFiles += usage.CopiedFiles;
                Usage = total;
            }

            return files;
        }
        finally
        {
            clearStaging();
        }
    }

    public string PublishChart(string files, BackbeatStoreReader.Bundle bundle, BackbeatStoreReader.Chart chart, CancellationToken cancellationToken)
    {
        ValidateChartName(bundle.Filename);
        var existing = Directory.EnumerateFileSystemEntries(files)
            .ToLookup(path => Path.GetFileName(path).Normalize(), StringComparer.OrdinalIgnoreCase);
        var filename = bundle.Filename;

        // The same asset map can be referenced by differently byte-encoded charts with identical filenames.
        // A SHA-based filename lets both charts use the same files without obscuring the original file by overwriting it.
        for (var suffix = 0; ; suffix++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var matches = existing[filename.Normalize()].ToArray();
            if (matches.Length == 0)
                break;

            if (matches.Length == 1 && File.Exists(matches[0]))
            {
                RequirePlainPath(matches[0]);
                using var file = openRead(matches[0]);
                if (file.Length == chart.Bytes.Length && bundle.Sha256.Equals(Convert.ToHexStringLower(SHA256.HashData(file)), StringComparison.Ordinal))
                    return matches[0];
            }

            var extension = Path.GetExtension(bundle.Filename);
            filename = suffix == 0 ? $"{bundle.Sha256}{extension}" : $"{bundle.Sha256}-{suffix.ToString(CultureInfo.InvariantCulture)}{extension}";
        }

        var target = Path.Combine(files, filename);
        Directory.CreateDirectory(staging);
        try
        {
            var temporary = Path.Combine(staging, "chart");
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.Write(chart.Bytes);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, target);
            var usage = Usage;
            usage.ChartBytes += chart.Bytes.Length;
            Usage = usage;
            return target;
        }
        finally
        {
            clearStaging();
        }
    }

    internal static void ValidateChartName(string name)
    {
        validateSegment(name);
        if (!Constant.IsChartFile(name))
            throw new InvalidDataException("The Backbeat chart filename has an unsupported extension.");
    }

    internal static void RequirePlainPath(string path)
    {
        for (string? part = path; part != null; part = Path.GetDirectoryName(part))
        {
            try
            {
                if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Symbolic links and junctions are unsupported in Backbeat store or cache paths.");
            }
            catch (FileNotFoundException)
            {
            }
            catch (DirectoryNotFoundException)
            {
            }
        }
    }

    private static bool contains(string parent, string child)
    {
        var relative = Path.GetRelativePath(parent, child);
        return !Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal);
    }

    private static void validateAssetPath(string path, Dictionary<string, (string Spelling, bool Directory)> paths)
    {
        var segments = path.Split('/');
        var prefix = string.Empty;
        for (var i = 0; i < segments.Length; i++)
        {
            var segment = segments[i];
            validateSegment(segment);
            prefix = i == 0 ? segment : $"{prefix}/{segment}";
            var entry = (prefix, i < segments.Length - 1);
            var key = prefix.Normalize();
            if (!paths.TryAdd(key, entry) && (paths[key] != entry || !entry.Item2))
                throw new InvalidDataException("Backbeat resource paths collide on a case-insensitive or normalising filesystem.");
        }
    }

    private static void validateSegment(string name)
    {
        if (name.Length is 0 or > 255 || char.IsWhiteSpace(name[0]) || char.IsWhiteSpace(name[^1]) || name[^1] == '.'
            || name.Any(c => c < ' ' || "<>:\"|?*\\/".Contains(c)))
            throw new InvalidDataException("Backbeat contains an unsafe or unsupported path (including parent-directory references).");

        var stem = name.Split('.', 2)[0].TrimEnd();
        if (reserved_names.Contains(stem) || (stem.Length == 4 && "0123456789¹²³".Contains(stem[3])
            && (stem.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("LPT", StringComparison.OrdinalIgnoreCase))))
            throw new InvalidDataException("Backbeat contains a reserved filename.");
    }

    private long readCopyLedger()
    {
        long total = 0;
        foreach (var group in Directory.EnumerateDirectories(root, "a-*"))
        {
            var count = Path.Combine(group, copy_ledger_name);
            RequirePlainPath(count);
            if (!long.TryParse(File.ReadAllText(count), NumberStyles.None, CultureInfo.InvariantCulture, out var bytes))
                throw new InvalidDataException("Invalid Backbeat cache copy ledger.");
            total = checked(total + bytes);
        }

        return total;
    }

    private void requireCopySpace(long size, CacheUsage usage)
    {
        previouslyMaterialisedBytes ??= readCopyLedger();
        if (size > copyLimit - previouslyMaterialisedBytes - usage.CopiedBytes - usage.InlineBytes)
            throw new CopyLimitException();
    }

    private void clearStaging()
    {
        RequirePlainPath(staging);
        if (Directory.Exists(staging))
            Directory.Delete(staging, recursive: true);
    }

    private static FileStream openRead(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

    private static bool matches(string path, BackbeatStoreReader.Asset asset, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
            return false;

        using var input = openRead(path);
        return verifyOrCopy(input, null, asset, cancellationToken);
    }

    private static void copyAsset(BackbeatStoreReader store, BackbeatStoreReader.Asset asset, string target, CancellationToken cancellationToken)
    {
        if (asset.Inline)
            store.ReadInlineAsset(asset, data => copy(data, target, asset, cancellationToken));
        else
        {
            using var data = openRead(store.GetExternalPath(asset));
            copy(data, target, asset, cancellationToken);
        }
    }

    private static void copy(Stream input, string target, BackbeatStoreReader.Asset asset, CancellationToken cancellationToken)
    {
        using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        if (!verifyOrCopy(input, output, asset, cancellationToken))
            throw new IOException($"Backbeat asset {asset.Sha256} does not match its size or SHA-256.");
    }

    private static bool verifyOrCopy(Stream input, Stream? output, BackbeatStoreReader.Asset asset, CancellationToken cancellationToken)
    {
        if (input.Length != asset.Size)
            return false;

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            long remaining = asset.Size;
            while (remaining > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var count = input.Read(buffer, 0, (int)Math.Min(buffer.Length, remaining));
                if (count == 0)
                    return false;
                hash.AppendData(buffer, 0, count);
                output?.Write(buffer, 0, count);
                remaining -= count;
            }

            return input.ReadByte() == -1 && asset.Sha256.Equals(Convert.ToHexStringLower(hash.GetHashAndReset()), StringComparison.Ordinal);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public void Dispose() => writeLock.Dispose();

    internal sealed class CopyLimitException() : IOException("The Backbeat cache has reached its limit for materialised assets.");

    internal struct CacheUsage
    {
        public long InlineBytes;
        public long ChartBytes;
        public long CopiedBytes;
        public int CopiedFiles;
    }
}
