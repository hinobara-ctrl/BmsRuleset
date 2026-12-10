using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Data.Sqlite;

namespace osu.Game.Rulesets.BmsRuleset.IO.Backbeat;

internal sealed class BackbeatStoreReader(string root)
{
    private const int application_id = 0x72700727;
    private const int schema_version = 2;
    internal const int MAX_CHART_SIZE = 16 * 1024 * 1024;

    public string Root { get; } = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
    internal string DatabasePath => Path.Combine(Root, "backbeat.db");

    public StoreRevision ReadRevision()
    {
        var db = new FileInfo(DatabasePath);
        if (!db.Exists)
            throw new FileNotFoundException("The selected directory does not contain backbeat.db.", db.FullName);

        using var connection = OpenReadOnly();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT revision, (SELECT application_id FROM pragma_application_id), (SELECT user_version FROM pragma_user_version)
            FROM refresh WHERE id = 1
            """;
        using var reader = command.ExecuteReader();
        if (!reader.Read() || reader.GetInt32(1) != application_id || reader.GetInt32(2) != schema_version
            || reader.GetFieldValue<long>(0) < 0)
            throw new InvalidDataException("The SQLite file is not a compatible Backbeat store.");

        return new StoreRevision(reader.GetInt64(0), db.CreationTimeUtc);
    }

    public List<Bundle> ReadReadyBundles(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var connection = OpenReadOnly();
        using var command = connection.CreateCommand();
        var extensions = Constant.BMS_EXTENSIONS.Select((extension, i) => command.Parameters.AddWithValue($"$ext{i}", extension[1..]).ParameterName);
        command.CommandText = $"""
            WITH compatible AS MATERIALIZED (
                SELECT id, filename, chart_sha256, combined_assets_id
                FROM bundle b WHERE extension COLLATE NOCASE IN ({string.Join(", ", extensions)})
                AND EXISTS (SELECT 1 FROM chart_data c WHERE c.sha256 = b.chart_sha256)
            ), groups AS MATERIALIZED (
                SELECT DISTINCT combined_assets_id FROM compatible
            ), complete AS MATERIALIZED (
                SELECT c.combined_assets_id FROM groups c
                WHERE NOT EXISTS (
                    SELECT 1 FROM asset_map a WHERE a.combined_assets_id = c.combined_assets_id
                    AND NOT EXISTS (SELECT 1 FROM downloaded_asset d WHERE d.sha256 = a.sha256)
                )
            )
            SELECT c.id, c.filename, c.chart_sha256, c.combined_assets_id
            FROM compatible c JOIN complete USING (combined_assets_id)
            ORDER BY c.combined_assets_id, c.id
            """;

        using var reader = command.ExecuteReader();
        var result = new List<Bundle>();
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            result.Add(new Bundle(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)));
        }

        return result;
    }

    public List<Asset> ReadAssets(string assetSet, CancellationToken cancellationToken)
    {
        if (!assetSet.StartsWith("a-", StringComparison.Ordinal) || !isHash(assetSet.AsSpan(2)))
            throw new InvalidDataException("Invalid Backbeat asset set ID.");

        using var connection = OpenReadOnly();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT a.path, a.sha256, d.size, d.inline_data IS NOT NULL
            FROM asset_map a LEFT JOIN downloaded_asset d ON d.sha256 = a.sha256
            WHERE a.combined_assets_id = $id ORDER BY CAST(a.path AS BLOB)
            """;
        command.Parameters.AddWithValue("$id", assetSet);
        using var reader = command.ExecuteReader();
        var assets = new List<Asset>();
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (reader.IsDBNull(2))
                throw new IOException("A Backbeat download changed during synchronisation.");

            var asset = new Asset(reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.GetBoolean(3));
            if (!isHash(asset.Sha256) || asset.Size < 0)
                throw new InvalidDataException("Invalid Backbeat asset hash or size.");
            assets.Add(asset);
        }

        // Verify that the map still describes the complete set, including legitimately empty sets.
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(length, assets.Count);
        hash.AppendData(length);
        foreach (var asset in assets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Encoding.UTF8.GetBytes(asset.Path);
            BinaryPrimitives.WriteInt32LittleEndian(length, path.Length);
            hash.AppendData(length);
            hash.AppendData(path);
            hash.AppendData(Convert.FromHexString(asset.Sha256));
        }

        if (!assetSet.AsSpan(2).Equals(Convert.ToHexString(hash.GetHashAndReset()), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The Backbeat asset map does not match its ID.");
        return assets;
    }

    public Chart ReadChart(Bundle bundle, CancellationToken cancellationToken)
    {
        if (!isHash(bundle.Sha256))
            throw new InvalidDataException("Invalid Backbeat chart SHA-256.");

        using var connection = OpenReadOnly();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT uncompressed_size, gzip_data,
                   (SELECT id FROM chart_id WHERE chart_sha256 = $sha AND id GLOB 'md5/*' ORDER BY id LIMIT 1)
            FROM chart_data WHERE sha256 = $sha AND length(gzip_data) BETWEEN 18 AND $limit
            """;
        command.Parameters.AddWithValue("$sha", bundle.Sha256);
        command.Parameters.AddWithValue("$limit", MAX_CHART_SIZE + 1024 * 1024);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            throw new InvalidDataException("The Backbeat chart is missing or has an invalid compressed size.");
        if (reader.GetInt64(0) is <= 0 or > MAX_CHART_SIZE)
            throw new InvalidDataException("The Backbeat chart exceeds the supported chart size range.");

        var bytes = new byte[reader.GetInt32(0)];
        using var compressed = reader.GetStream(1);
        Span<byte> originalSize = stackalloc byte[4];
        compressed.Seek(-originalSize.Length, SeekOrigin.End);
        compressed.ReadExactly(originalSize);
        if (BinaryPrimitives.ReadUInt32LittleEndian(originalSize) != bytes.Length)
            throw new InvalidDataException("The Backbeat chart has a missing or incorrect GZIP size trailer.");

        compressed.Position = 0;
        using var gzip = new GZipStream(compressed, CompressionMode.Decompress);
        for (var offset = 0; offset < bytes.Length;)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var length = Math.Min(64 * 1024, bytes.Length - offset);
            if (gzip.ReadAtLeast(bytes.AsSpan(offset, length), length, throwOnEndOfStream: false) != length)
                throw new InvalidDataException("The Backbeat chart ended before its declared size.");
            offset += length;
        }

        if (gzip.ReadByte() != -1 || !bundle.Sha256.Equals(Convert.ToHexString(SHA256.HashData(bytes)), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The Backbeat chart does not match its size or SHA-256.");

        var md5 = Convert.ToHexStringLower(MD5.HashData(bytes));
        if (!reader.IsDBNull(2) && !reader.GetString(2).Equals($"md5/{md5}", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The Backbeat chart does not match its MD5.");
        return new Chart(bytes, md5);
    }

    public string GetExternalPath(Asset asset)
    {
        var sha = asset.Sha256;
        if (!isHash(sha))
            throw new InvalidDataException("Invalid Backbeat asset SHA-256.");

        var path = Path.Combine(Root, ".assets", sha[..2], sha[2..4], sha[4..]);
        BackbeatCache.RequirePlainPath(path);
        var file = new FileInfo(path);
        if (!file.Exists || file.Length != asset.Size)
            throw new IOException($"The Backbeat asset {sha} is absent or has an unexpected size.");
        return path;
    }

    public void ReadInlineAsset(Asset asset, Action<Stream> read)
    {
        using var connection = OpenReadOnly();
        // Keep the row lookup and incremental BLOB open on the same snapshot.
        using var transaction = connection.BeginTransaction(deferred: true);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT rowid FROM downloaded_asset WHERE sha256 = $sha AND length(inline_data) = $size";
        command.Parameters.AddWithValue("$sha", asset.Sha256);
        command.Parameters.AddWithValue("$size", asset.Size);
        if (command.ExecuteScalar() is not long rowId)
            throw new IOException($"The Backbeat inline asset {asset.Sha256} is no longer available.");

        using var blob = new SqliteBlob(connection, "downloaded_asset", "inline_data", rowId, readOnly: true);
        read(blob);
    }

    internal SqliteConnection OpenReadOnly()
    {
        var path = DatabasePath;
        BackbeatCache.RequirePlainPath(path);
        BackbeatCache.RequirePlainPath(path + "-wal");
        BackbeatCache.RequirePlainPath(path + "-shm");
        BackbeatCache.RequirePlainPath(path + "-journal");

        // Pooling would retain file handles after the user switches or replaces the store.
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false,
            DefaultTimeout = 1,
        }.ToString());

        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private static bool isHash(ReadOnlySpan<char> hash) => hash.Length == 64 && hash.IndexOfAnyExcept("0123456789abcdef") == -1;

    internal readonly record struct StoreRevision(long Value, DateTime CreationTime);
    internal sealed record Bundle(string Id, string Filename, string Sha256, string AssetSet);
    internal sealed record Asset(string Path, string Sha256, long Size, bool Inline);
    internal sealed record Chart(byte[] Bytes, string Md5);
}
