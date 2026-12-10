using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Microsoft.Data.Sqlite;
using NUnit.Framework;
using osu.Game.Rulesets.BmsRuleset.IO.Backbeat;
using SQLitePCL;

namespace osu.Game.Rulesets.BmsRuleset.Tests.Normal.IO;

[TestFixture]
public class BackbeatStoreTest
{
    [Test]
    public void TestSupportedExtensionsIncompleteAndOriginalChartBytes()
    {
        using var fixture = new BackbeatStoreFixture();
        var reader = new BackbeatStoreReader(fixture.Store);
        Assert.That(reader.ReadRevision().Value, Is.Zero);
        Assert.That(reader.ReadReadyBundles(default), Is.Empty);

        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var original = Encoding.GetEncoding(932).GetBytes("#TITLE 音楽\r\n#BPM 150\r\n#00111:01\r\n");
        var wave = new BackbeatStoreFixture.Asset("音声/kick.wav", [1, 2, 3], true);
        var first = fixture.AddBundle("通常.BMS", original, [wave]);
        var second = fixture.AddBundle("難しい.PmS", original, [wave], includeMd5: false);
        fixture.AddBundle("ignored.bmson", original, []);

        Assert.That(reader.ReadReadyBundles(default), Is.Empty);
        fixture.Download(wave);
        fixture.SetRevision(1);
        Assert.That(reader.ReadRevision().Value, Is.EqualTo(1));
        Assert.That(reader.ReadReadyBundles(default).Select(bundle => bundle.Id), Is.EqualTo(new[] { first.Id, second.Id }));
        var chart = reader.ReadChart(first, default);
        Assert.That(chart.Bytes, Is.EqualTo(original));
        Assert.That(chart.Md5, Is.EqualTo(Convert.ToHexStringLower(MD5.HashData(original))));
        Assert.That(first.Sha256, Is.EqualTo(Convert.ToHexStringLower(SHA256.HashData(chart.Bytes))));
    }

    [TestCase("invalid gzip")]
    [TestCase("short size")]
    [TestCase("oversized")]
    [TestCase("wrong SHA-256")]
    [TestCase("wrong MD5")]
    public void TestRejectsCorruptChart(string kind)
    {
        using var fixture = new BackbeatStoreFixture();
        var bundle = fixture.AddBundle("chart.bme", [1, 2, 3], []);
        switch (kind)
        {
            case "invalid gzip":
                fixture.Execute("UPDATE chart_data SET gzip_data = zeroblob(30)");
                break;

            case "short size":
                fixture.Execute("UPDATE chart_data SET uncompressed_size = 2");
                break;

            case "oversized":
                fixture.Execute("UPDATE chart_data SET uncompressed_size = $size", ("$size", BackbeatStoreReader.MAX_CHART_SIZE + 1));
                break;

            case "wrong SHA-256":
                fixture.Execute("UPDATE chart_data SET gzip_data = $blob", ("$blob", BackbeatStoreFixture.Gzip([4, 5, 6])));
                break;

            case "wrong MD5":
                fixture.Execute("UPDATE chart_id SET id = 'md5/00000000000000000000000000000000'");
                break;
        }

        var reader = new BackbeatStoreReader(fixture.Store);
        Assert.That(() => reader.ReadChart(bundle, default), Throws.TypeOf<InvalidDataException>());
    }

    [Test]
    public void TestMaterialisesSharedAssetsAndChartNameCollisions()
    {
        using var fixture = new BackbeatStoreFixture();
        var inline = new BackbeatStoreFixture.Asset("音声/keysound.wav", [1, 2, 3], true);
        var external = new BackbeatStoreFixture.Asset("video.mpg", [4, 5, 6, 7], false);
        fixture.Download(inline);
        fixture.Download(external);
        var first = fixture.AddBundle("通常.bme", [8], [inline, external]);
        var second = fixture.AddBundle("通常.BME", [9], [inline, external]);
        var reader = new BackbeatStoreReader(fixture.Store);
        var externalPath = reader.GetExternalPath(reader.ReadAssets(first.AssetSet, default).Single(asset => !asset.Inline));
        var originalDatabase = File.ReadAllBytes(fixture.Database);
        string firstPath;
        string secondPath;
        string files;
        using (var cache = new BackbeatCache(fixture.Cache, fixture.Store))
        {
            files = cache.PrepareGroup(reader, first.AssetSet, default);
            firstPath = cache.PublishChart(files, first, reader.ReadChart(first, default), default);
            secondPath = cache.PublishChart(files, second, reader.ReadChart(second, default), default);
            Assert.That(Path.GetFileName(firstPath), Is.EqualTo(first.Filename));
            Assert.That(Path.GetFileName(secondPath), Is.EqualTo(second.Sha256 + ".BME"));
            Assert.That(File.ReadAllBytes(firstPath), Is.EqualTo(new byte[] { 8 }));
            Assert.That(File.ReadAllBytes(secondPath), Is.EqualTo(new byte[] { 9 }));
            Assert.That(File.ReadAllBytes(Path.Combine(files, inline.Path)), Is.EqualTo(inline.Bytes));
            Assert.That(cache.Usage.InlineBytes, Is.EqualTo(inline.Bytes.Length));
            Assert.That(cache.Usage.ChartBytes, Is.EqualTo(2));
            Assert.That(cache.Usage.CopiedBytes, Is.EqualTo(external.Bytes.Length));
            Assert.That(cache.Usage.CopiedFiles, Is.EqualTo(1));
        }

        using (var restarted = new BackbeatCache(fixture.Cache, fixture.Store))
        {
            Assert.That(restarted.PrepareGroup(reader, first.AssetSet, default), Is.EqualTo(files));
            Assert.That(restarted.PublishChart(files, second, reader.ReadChart(second, default), default), Is.EqualTo(secondPath));
            Assert.That(restarted.Usage.ChartBytes + restarted.Usage.InlineBytes, Is.Zero);
        }

        Assert.That(File.ReadAllBytes(fixture.Database), Is.EqualTo(originalDatabase));
        Assert.That(File.ReadAllBytes(externalPath), Is.EqualTo(external.Bytes));
        File.WriteAllBytes(Path.Combine(files, external.Path), [9, 9, 9, 9]);
        Assert.That(File.ReadAllBytes(externalPath), Is.EqualTo(external.Bytes));
        using (var repaired = new BackbeatCache(fixture.Cache, fixture.Store))
            Assert.That(repaired.PrepareGroup(reader, first.AssetSet, default), Is.EqualTo(files));

        Assert.That(File.ReadAllBytes(Path.Combine(files, external.Path)), Is.EqualTo(external.Bytes));
        Assert.That(File.ReadAllBytes(firstPath), Is.EqualTo(new byte[] { 8 }));
        File.Delete(externalPath);
        Assert.That(File.ReadAllBytes(Path.Combine(files, external.Path)), Is.EqualTo(external.Bytes));
        Assert.That(Directory.EnumerateDirectories(fixture.Cache).Count(), Is.EqualTo(1));
    }

    [TestCase("../escape.wav")]
    [TestCase("sub/../escape.wav")]
    [TestCase("/absolute.wav")]
    [TestCase("C:/absolute.wav")]
    [TestCase(@"sub\escape.wav")]
    [TestCase("sub/CON.txt")]
    [TestCase("sub//file.wav")]
    [TestCase("sub/trailing.wav ")]
    [TestCase("sub/file.wav:alternative")]
    public void TestRejectsUnsafeAssetPaths(string assetPath)
    {
        using var fixture = new BackbeatStoreFixture();
        var asset = new BackbeatStoreFixture.Asset(assetPath, [5], true);
        fixture.Download(asset);
        var bundle = fixture.AddBundle("a.bms", [6], [asset]);
        using var cache = new BackbeatCache(fixture.Cache, fixture.Store);
        Assert.That(() => cache.PrepareGroup(new BackbeatStoreReader(fixture.Store), bundle.AssetSet, default),
            Throws.TypeOf<InvalidDataException>());
        Assert.That(Directory.EnumerateDirectories(fixture.Cache), Is.Empty);
    }

    [TestCase("keys/Kick.wav", "keys/kick.wav")]
    [TestCase("Keys/tone.wav", "keys/kick.wav")]
    [TestCase("keys", "keys/kick.wav")]
    [TestCase("é.wav", "e\u0301.wav")]
    public void TestRejectsCaseHierarchyAndUnicodeCollisions(string left, string right)
    {
        using var fixture = new BackbeatStoreFixture();
        var first = new BackbeatStoreFixture.Asset(left, [5], true);
        var second = new BackbeatStoreFixture.Asset(right, [6], true);
        fixture.Download(first);
        fixture.Download(second);
        var bundle = fixture.AddBundle("a.bms", [7], [first, second]);
        using var cache = new BackbeatCache(fixture.Cache, fixture.Store);
        Assert.That(() => cache.PrepareGroup(new BackbeatStoreReader(fixture.Store), bundle.AssetSet, default), Throws.TypeOf<InvalidDataException>());
        Assert.That(Directory.EnumerateDirectories(fixture.Cache), Is.Empty);
    }

    [Test]
    public void TestMissingAndWrongSizedExternalAssetsCanRecover()
    {
        using var fixture = new BackbeatStoreFixture();
        var asset = new BackbeatStoreFixture.Asset("sample.ogg", [5, 6], false);
        fixture.Download(asset);
        var bundle = fixture.AddBundle("a.bml", [7], [asset]);
        File.Delete(fixture.ExternalPath(asset));
        var reader = new BackbeatStoreReader(fixture.Store);
        Assert.That(reader.ReadReadyBundles(default).Count, Is.EqualTo(1));
        using var cache = new BackbeatCache(fixture.Cache, fixture.Store);
        Assert.That(() => cache.PrepareGroup(reader, bundle.AssetSet, default), Throws.TypeOf<IOException>());
        File.WriteAllBytes(fixture.ExternalPath(asset), [5]);
        Assert.That(() => cache.PrepareGroup(reader, bundle.AssetSet, default), Throws.TypeOf<IOException>());
        File.WriteAllBytes(fixture.ExternalPath(asset), [7, 8]);
        Assert.That(() => cache.PrepareGroup(reader, bundle.AssetSet, default), Throws.TypeOf<IOException>());
        Assert.That(Directory.EnumerateDirectories(fixture.Cache), Is.Empty);
        File.WriteAllBytes(fixture.ExternalPath(asset), asset.Bytes);
        Assert.That(File.Exists(Path.Combine(cache.PrepareGroup(reader, bundle.AssetSet, default), asset.Path)), Is.True);
    }

    [Test]
    public void TestCopiesAreLimitedAcrossRestartsAndFailedGroupsAreUnpublished()
    {
        using var fixture = new BackbeatStoreFixture();
        var one = new BackbeatStoreFixture.Asset("video.mpg", [1, 2], false);
        var two = new BackbeatStoreFixture.Asset("sample.ogg", [3, 4], true);
        fixture.Download(one);
        fixture.Download(two);
        var first = fixture.AddBundle("a.bml", [7], [one]);
        var second = fixture.AddBundle("b.bml", [8], [two]);
        var reader = new BackbeatStoreReader(fixture.Store);
        using (var cache = new BackbeatCache(fixture.Cache, fixture.Store, copyLimit: 3))
        {
            cache.PrepareGroup(reader, first.AssetSet, default);
            Assert.That(cache.Usage.CopiedBytes, Is.EqualTo(2));
            Assert.That(cache.Usage.CopiedFiles, Is.EqualTo(1));
        }

        using var restarted = new BackbeatCache(fixture.Cache, fixture.Store, copyLimit: 3);
        Assert.That(() => restarted.PrepareGroup(reader, second.AssetSet, default), Throws.TypeOf<BackbeatCache.CopyLimitException>());
        Assert.That(Directory.EnumerateDirectories(fixture.Cache).Select(Path.GetFileName), Is.EqualTo(new[] { first.AssetSet }));
    }

    [Test]
    public void TestCancelledMaterialisationAndExclusiveCacheWriter()
    {
        using var fixture = new BackbeatStoreFixture();
        var inline = new BackbeatStoreFixture.Asset("a.wav", [1], true);
        var external = new BackbeatStoreFixture.Asset("b.ogg", [2, 3], false);
        fixture.Download(inline);
        fixture.Download(external);
        var bundle = fixture.AddBundle("a.bms", [7], [inline, external]);
        var reader = new BackbeatStoreReader(fixture.Store);
        using var cancellation = new CancellationTokenSource();
        using (var cache = new BackbeatCache(fixture.Cache, fixture.Store))
        {
            Assert.That(() => new BackbeatCache(fixture.Cache, fixture.Store), Throws.TypeOf<IOException>());
            cancellation.Cancel();
            Assert.That(() => cache.PrepareGroup(reader, bundle.AssetSet, cancellation.Token), Throws.TypeOf<OperationCanceledException>());
            Assert.That(Directory.EnumerateDirectories(fixture.Cache), Is.Empty);
        }

        var interrupted = Directory.CreateDirectory(Path.Combine(fixture.Cache, ".staging", "files"));
        File.WriteAllBytes(Path.Combine(interrupted.FullName, "partial.wav"), [9]);
        using var recovered = new BackbeatCache(fixture.Cache, fixture.Store);
        Assert.That(Directory.Exists(interrupted.FullName), Is.False);
        Assert.That(File.ReadAllBytes(Path.Combine(recovered.PrepareGroup(reader, bundle.AssetSet, default), inline.Path)), Is.EqualTo(inline.Bytes));
    }

    [Test]
    public void TestWalReaderSeesOnlyCommittedContentAndReleasesHandles()
    {
        using var fixture = new BackbeatStoreFixture();
        var reader = new BackbeatStoreReader(fixture.Store);
        using (var writer = fixture.OpenWriter())
        {
            using var transaction = writer.BeginTransaction();
            using var command = writer.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "UPDATE refresh SET revision = 3";
            command.ExecuteNonQuery();
            Assert.That(reader.ReadRevision().Value, Is.Zero);
            transaction.Commit();
            Assert.That(reader.ReadRevision().Value, Is.EqualTo(3));
            command.Transaction = null;
            command.CommandText = "PRAGMA wal_checkpoint(TRUNCATE)";
            Assert.That(command.ExecuteScalar(), Is.EqualTo(0));
        }

        var original = reader.ReadRevision();
        var replacement = fixture.Database + ".replacement";
        File.Copy(fixture.Database, replacement);
        File.Move(replacement, fixture.Database, overwrite: true);
        File.SetCreationTimeUtc(fixture.Database, original.CreationTime.AddHours(-1));
        Assert.That(reader.ReadRevision(), Is.Not.EqualTo(original));
        File.Move(fixture.Database, fixture.Database + ".moved");
        Assert.That(() => reader.ReadRevision(), Throws.TypeOf<FileNotFoundException>());
    }

    [Test]
    public void TestBackbeatDatabaseRejectsWritesAndIncompatibleSchema()
    {
        using var fixture = new BackbeatStoreFixture();
        var reader = new BackbeatStoreReader(fixture.Store);
        using (var connection = reader.OpenReadOnly())
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "UPDATE refresh SET revision = 123";
            Assert.That(() => command.ExecuteNonQuery(), Throws.TypeOf<SqliteException>().With.Property("SqliteErrorCode").EqualTo(8));
        }

        Assert.That(reader.ReadRevision().Value, Is.Zero);
        fixture.Execute("PRAGMA user_version = 99");
        Assert.That(() => reader.ReadRevision(), Throws.TypeOf<InvalidDataException>());
        fixture.Execute("PRAGMA user_version = 2");
        fixture.Execute("PRAGMA application_id = 0");
        Assert.That(() => reader.ReadRevision(), Throws.TypeOf<InvalidDataException>());
    }

    [Test]
    public void TestMissingInvalidAndLockedDatabase()
    {
        using var fixture = new BackbeatStoreFixture(wal: false);
        var reader = new BackbeatStoreReader(fixture.Store);
        using (var writer = fixture.OpenWriter())
        {
            using var command = writer.CreateCommand();
            command.CommandText = "BEGIN EXCLUSIVE";
            command.ExecuteNonQuery();
            Assert.That(() => reader.ReadRevision(), Throws.TypeOf<SqliteException>().With.Property("SqliteErrorCode").EqualTo(5));
            command.CommandText = "ROLLBACK";
            command.ExecuteNonQuery();
        }

        Assert.That(reader.ReadRevision().Value, Is.Zero);
        File.Delete(fixture.Database);
        Assert.That(() => reader.ReadRevision(), Throws.TypeOf<FileNotFoundException>());
        File.WriteAllBytes(fixture.Database, new byte[4096]);
        Assert.That(() => reader.ReadRevision(), Throws.TypeOf<SqliteException>());
    }
}

internal sealed class BackbeatStoreFixture : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("bms-backbeat-").FullName;
    private int nextBundleId;

    public string Store => Path.Combine(root, "store");
    public string Database => Path.Combine(Store, "backbeat.db");
    public string Cache => Path.Combine(root, "cache");

    public BackbeatStoreFixture(bool wal = true)
    {
        Batteries_V2.Init();
        Directory.CreateDirectory(Path.Combine(Store, ".assets"));
        Directory.CreateDirectory(Path.Combine(Store, ".downloading"));
        File.WriteAllBytes(Path.Combine(Store, ".metadata_never_index"), []);
        using var writer = OpenWriter();
        using var command = writer.CreateCommand();
        command.CommandText = wal ? "PRAGMA journal_mode=WAL" : "PRAGMA journal_mode=DELETE";
        command.ExecuteScalar();
        command.CommandText = """
            PRAGMA application_id = 0x72700727;
            PRAGMA user_version = 2;
            CREATE TABLE refresh (id INTEGER PRIMARY KEY CHECK (id = 1), revision INTEGER NOT NULL CHECK (revision >= 0)) STRICT;
            INSERT INTO refresh VALUES (1, 0);
            CREATE TABLE chart_data (sha256 TEXT PRIMARY KEY NOT NULL, gzip_data BLOB NOT NULL, uncompressed_size INTEGER NOT NULL) STRICT;
            CREATE TABLE chart_id (chart_sha256 TEXT NOT NULL REFERENCES chart_data(sha256) ON DELETE CASCADE,
                id TEXT NOT NULL, PRIMARY KEY (chart_sha256, id)) STRICT;
            CREATE TABLE asset_map (combined_assets_id TEXT NOT NULL, path TEXT NOT NULL, sha256 TEXT NOT NULL,
                PRIMARY KEY (combined_assets_id, path)) STRICT;
            CREATE TABLE bundle (id TEXT PRIMARY KEY NOT NULL, chart_sha256 TEXT NOT NULL REFERENCES chart_data(sha256),
                filename TEXT NOT NULL, extension TEXT COLLATE NOCASE, combined_assets_id TEXT NOT NULL, description TEXT NOT NULL) STRICT;
            CREATE INDEX bundle_extension_idx ON bundle(extension);
            CREATE TABLE downloaded_asset (sha256 TEXT PRIMARY KEY NOT NULL, size INTEGER NOT NULL, inline_data BLOB) STRICT;
            """;
        command.ExecuteNonQuery();
    }

    public SqliteConnection OpenWriter()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }

    public BackbeatStoreReader.Bundle AddBundle(string filename, byte[] chart, Asset[] assets, bool includeMd5 = true)
    {
        var hash = Convert.ToHexStringLower(SHA256.HashData(chart));
        var id = $"b-{++nextBundleId:x64}";
        using var frame = new MemoryStream();
        using (var binary = new BinaryWriter(frame, Encoding.UTF8, leaveOpen: true))
        {
            binary.Write(assets.Length);
            foreach (var asset in assets.OrderBy(asset => Convert.ToHexString(Encoding.UTF8.GetBytes(asset.Path)), StringComparer.Ordinal))
            {
                var bytes = Encoding.UTF8.GetBytes(asset.Path);
                binary.Write(bytes.Length);
                binary.Write(bytes);
                binary.Write(Convert.FromHexString(asset.Hash));
            }
        }

        var group = $"a-{Convert.ToHexStringLower(SHA256.HashData(frame.ToArray()))}";
        Execute("INSERT OR IGNORE INTO chart_data VALUES ($sha, $gzip, $size)", ("$sha", hash), ("$gzip", Gzip(chart)), ("$size", chart.Length));
        if (includeMd5)
            Execute("INSERT OR IGNORE INTO chart_id VALUES ($sha, $md5)", ("$sha", hash), ("$md5", $"md5/{Convert.ToHexStringLower(MD5.HashData(chart))}"));
        foreach (var asset in assets)
            Execute("INSERT OR IGNORE INTO asset_map VALUES ($set, $path, $sha)", ("$set", group), ("$path", asset.Path), ("$sha", asset.Hash));
        Execute("INSERT INTO bundle VALUES ($id, $sha, $name, $ext, $set, 'Test')",
            ("$id", id), ("$sha", hash), ("$name", filename), ("$ext", Path.GetExtension(filename)[1..]), ("$set", group));
        return new BackbeatStoreReader.Bundle(id, filename, hash, group);
    }

    public void Download(Asset asset)
    {
        if (!asset.Inline)
        {
            var path = ExternalPath(asset);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, asset.Bytes);
        }

        Execute("INSERT OR REPLACE INTO downloaded_asset VALUES ($sha, $size, $bytes)",
            ("$sha", asset.Hash), ("$size", asset.Bytes.Length), ("$bytes", asset.Inline ? asset.Bytes : DBNull.Value));
    }

    public void SetRevision(long value) => Execute("UPDATE refresh SET revision = $value", ("$value", value));

    public string ExternalPath(Asset asset) => Path.Combine(Store, ".assets", asset.Hash[..2], asset.Hash[2..4], asset.Hash[4..]);

    public void Execute(string sql, params (string Name, object Value)[] parameters)
    {
        using var writer = OpenWriter();
        using var command = writer.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        command.ExecuteNonQuery();
    }

    public static byte[] Gzip(byte[] bytes)
    {
        using var stream = new MemoryStream();
        using (var gzip = new GZipStream(stream, CompressionLevel.SmallestSize, leaveOpen: true))
            gzip.Write(bytes);
        return stream.ToArray();
    }

    public void Dispose() => Directory.Delete(root, recursive: true);

    internal sealed record Asset(string Path, byte[] Bytes, bool Inline)
    {
        public string Hash { get; } = Convert.ToHexStringLower(SHA256.HashData(Bytes));
    }
}
