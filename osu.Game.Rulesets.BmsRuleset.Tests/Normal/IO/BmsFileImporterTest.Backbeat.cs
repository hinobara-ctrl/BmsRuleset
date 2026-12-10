using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using osu.Game.Beatmaps;
using osu.Game.Configuration;
using osu.Game.Database;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Configuration;
using osu.Game.Rulesets.BmsRuleset.Gameplay.DifficultyTable;
using osu.Game.Rulesets.BmsRuleset.IO.Backbeat;
using osu.Game.Rulesets.BmsRuleset.IO.Import;
using osu.Game.Screens.Menu;
using osu.Game.Screens.Select;
using Realms;

namespace osu.Game.Rulesets.BmsRuleset.Tests.Normal.IO;

public partial class BmsFileImporterTest
{
    [Test]
    public void TestBackbeatDefaultsToOptInAndUsesSongSelectionScreens()
    {
        using var config = new BmsRulesetConfigManager(null, new BmsRuleset().RulesetInfo);
        Assert.That(config.Get<bool>(BmsRulesetSetting.BackbeatEnabled), Is.False);
        using var menu = new MainMenu();
        using var solo = new SoloSongSelect();
        using var importScreen = new BmsFileImportScreen();
        Assert.That(BackbeatSynchronizer.IsSafeScreen(menu), Is.True);
        Assert.That(BackbeatSynchronizer.IsSafeScreen(solo), Is.True);
        Assert.That(BackbeatSynchronizer.IsSafeScreen(importScreen), Is.False);
        Assert.That(BackbeatSynchronizer.IsSafeScreen(null), Is.False);
    }

    [Test]
    public void TestBackbeatConfigurationPersistsInRealm()
    {
        runImportTest((_, storage) =>
        {
            var ruleset = new BmsRuleset().RulesetInfo;
            var path = Path.Combine(storage.GetFullPath(string.Empty), "backbeat-store");
            using (var realm = new RealmAccess(storage, "backbeat-settings.realm"))
            using (var config = new BmsRulesetConfigManager(new SettingsStore(realm), ruleset))
            {
                config.SetValue(BmsRulesetSetting.BackbeatDirectory, path);
                config.SetValue(BmsRulesetSetting.BackbeatEnabled, true);
                Assert.That(config.Save(), Is.True);
            }

            using var reopened = new RealmAccess(storage, "backbeat-settings.realm");
            using var loaded = new BmsRulesetConfigManager(new SettingsStore(reopened), ruleset);
            Assert.That(loaded.Get<bool>(BmsRulesetSetting.BackbeatEnabled), Is.True);
            Assert.That(loaded.Get<string>(BmsRulesetSetting.BackbeatDirectory), Is.EqualTo(path));
            return Task.CompletedTask;
        });
    }

    [Test]
    public void TestBackbeatUsesAnAvailableVariantForDuplicateCharts()
    {
        using var fixture = new BackbeatStoreFixture();
        runImportTest(async (realm, storage) =>
        {
            addBmsRuleset(realm);
            var importer = new BmsFileImporter(realm, storage);
            var sample = new BackbeatStoreFixture.Asset("preview.ogg", [1, 2], false);
            var alternate = new BackbeatStoreFixture.Asset("preview.ogg", [3, 4], false);
            var bytes = createChart("Variant sample");
            fixture.AddBundle("Chart.bme", bytes, [sample]);
            fixture.AddBundle("Chart.bme", bytes, [alternate]);
            var reader = new BackbeatStoreReader(fixture.Store);
            fixture.Download(sample);
            fixture.Download(alternate);
            var sorted = reader.ReadReadyBundles(default);
            var missing = reader.GetExternalPath(reader.ReadAssets(sorted[0].AssetSet, default).Single());
            File.Delete(missing);

            var result = await BackbeatSynchronizer.Reconcile(fixture.Store, fixture.Cache, importer, null, false, default).ConfigureAwait(false);
            Assert.That(result!.Imported, Is.EqualTo(1));
            Assert.That(result.Skipped, Is.EqualTo(1));
            Assert.That(result.Retry, Is.True);
            Assert.That(Directory.EnumerateDirectories(fixture.Cache).Select(Path.GetFileName), Is.EqualTo(new[] { sorted[1].AssetSet }));
            Assert.That(importer.GetImportedChartHashes().Md5Sources.Keys, Is.EquivalentTo(new[] { md5(bytes) }));
        });
    }

    [Test]
    public void TestBackbeatAndManualImportsCanOverlapWithoutDuplicates()
    {
        using var fixture = new BackbeatStoreFixture();
        runImportTest(async (realm, storage) =>
        {
            addBmsRuleset(realm);
            var importer = new BmsFileImporter(realm, storage);
            var bytes = createChart("Concurrent imports");
            fixture.AddBundle("Shared.bme", bytes, []);
            var manual = Path.Combine(Directory.CreateDirectory(storage.GetFullPath("manual")).FullName, "Shared.bme");
            File.WriteAllBytes(manual, bytes);

            var backbeat = BackbeatSynchronizer.Reconcile(fixture.Store, fixture.Cache, importer, null, false, default);
            await Task.WhenAll(backbeat, importer.Import(manual)).ConfigureAwait(false);

            var expected = md5(bytes);
            Assert.That(realm.Run(r => r.All<BeatmapInfo>().Count(b => b.MD5Hash == expected)), Is.EqualTo(1));
            var sources = importer.GetImportedChartHashes().Md5Sources;
            Assert.That(backbeat.Result!.Imported, Is.EqualTo(sources[expected] == Path.GetDirectoryName(manual) ? 0 : 1));
        });
    }

    [Test]
    public void TestBackbeatSkipsInvalidChartsAndRetriesTransientAssetsAtTheSameRevision()
    {
        using var fixture = new BackbeatStoreFixture();
        runImportTest(async (realm, storage) =>
        {
            addBmsRuleset(realm);
            var importer = new BmsFileImporter(realm, storage);
            var valid = fixture.AddBundle("valid.bme", createChart("Valid sibling"), []);
            var invalid = fixture.AddBundle("invalid.bme", "#TITLE No objects"u8.ToArray(), []);
            var external = new BackbeatStoreFixture.Asset("preview.ogg", [1, 2, 3], false);
            var delayed = fixture.AddBundle("retry.bme", createChart("Delayed asset"), [external]);
            fixture.Download(external);
            File.WriteAllBytes(fixture.ExternalPath(external), [3, 2, 1]);

            var first = await BackbeatSynchronizer.Reconcile(fixture.Store, fixture.Cache, importer, null, false, default).ConfigureAwait(false);
            Assert.That(first!.Imported, Is.EqualTo(1));
            Assert.That(first.Skipped, Is.EqualTo(2));
            Assert.That(first.Retry, Is.True);
            Assert.That(importer.GetImportedChartHashes().Sha256, Is.EquivalentTo(new[] { valid.Sha256 }));

            File.WriteAllBytes(fixture.ExternalPath(external), external.Bytes);
            var retry = await BackbeatSynchronizer.Reconcile(fixture.Store, fixture.Cache, importer, first.Revision, true, default).ConfigureAwait(false);
            Assert.That(retry!.Revision, Is.EqualTo(first.Revision));
            Assert.That(retry.Imported, Is.EqualTo(1));
            Assert.That(retry.Skipped, Is.EqualTo(1));
            Assert.That(retry.Retry, Is.False);
            Assert.That(importer.GetImportedChartHashes().Sha256, Does.Contain(delayed.Sha256).And.Not.Contain(invalid.Sha256));
        });
    }

    [Test]
    public void TestBackbeatMatchesTraditionalImportAndDifficultyTableIdentity()
    {
        using var fixture = new BackbeatStoreFixture();
        runImportTest(async (realm, storage) =>
        {
            addBmsRuleset(realm);
            var importer = new BmsFileImporter(realm, storage);
            var bytes = createChart("Comparison");
            var hash = md5(bytes);
            var chart = fixture.AddBundle("Comparison.bme", bytes, []);
            var manual = Path.Combine(Directory.CreateDirectory(storage.GetFullPath("manual")).FullName, chart.Filename);
            File.WriteAllBytes(manual, bytes);

            var tableStore = new DifficultyTableStore(null, storage.GetFullPath("backbeat-table"));
            tableStore.AddTable(new global::osu.Game.Rulesets.BmsRuleset.Gameplay.DifficultyTable.DifficultyTable
            {
                Name = "Backbeat comparison",
                Symbol = "BB",
                SourcePath = "backbeat-comparison",
                LevelOrder = ["1"],
                Entries = [new TableEntry { Level = "1", Md5Hash = hash }],
            });

            await importer.Import(manual).ConfigureAwait(false);
            var baseline = snapshot();
            Assert.That(baseline.DifficultyName, Does.Contain("BB1"));
            Assert.That(baseline.MD5Hash, Is.EqualTo(hash));
            Assert.That(baseline.TotalObjectCount, Is.GreaterThan(0));
            realm.Write(r => r.All<BeatmapSetInfo>().Single().DeletePending = true);

            var result = await BackbeatSynchronizer.Reconcile(fixture.Store, fixture.Cache, importer, null, false, default).ConfigureAwait(false);
            Assert.That(result!.Imported, Is.EqualTo(1));
            Assert.That(snapshot(), Is.EqualTo(baseline));

            (string Hash, string MD5Hash, string Title, string Artist, string DifficultyName, double BPM,
                double Length, double StarRating, int TotalObjectCount, int EndTimeObjectCount) snapshot()
            {
                new DifficultyNameUpdater(realm, tableStore).RefreshAllMarkers();
                return realm.Run(r =>
                {
                    var map = r.All<BeatmapInfo>().AsEnumerable().Single(b => !b.BeatmapSet!.DeletePending);
                    return (map.Hash, map.MD5Hash, map.Metadata.Title, map.Metadata.Artist, map.DifficultyName, map.BPM,
                        map.Length, map.StarRating, map.TotalObjectCount, map.EndTimeObjectCount);
                });
            }
        });
    }

    [Test]
    public void TestBackbeatReconcilesCompleteChartsAndCooperatesWithManualImports()
    {
        using var fixture = new BackbeatStoreFixture();
        runImportTest(async (realm, storage) =>
        {
            addBmsRuleset(realm);
            var importer = new BmsFileImporter(realm, storage);
            var localDirectory = Directory.CreateDirectory(storage.GetFullPath("traditional", true));
            var manual = Path.Combine(localDirectory.FullName, "manual.bms");
            var manualBytes = createChart("Manual");
            File.WriteAllBytes(manual, manualBytes);
            await importer.Import(manual).ConfigureAwait(false);

            var inline = new BackbeatStoreFixture.Asset("keys/snare.wav", [1, 2, 3], true);
            var external = new BackbeatStoreFixture.Asset("preview.ogg", [4, 5, 6], false);
            fixture.Download(inline);
            var normal = fixture.AddBundle("Normal.BMS", createChart("Backbeat Sample [Normal]"), [inline, external]);
            var hard = fixture.AddBundle("Hard.bme", createChart("Backbeat Sample [Hard]"), [inline, external], includeMd5: false);
            fixture.AddBundle("Duplicated.bms", manualBytes, [inline, external]);
            fixture.SetRevision(1);
            var incomplete = await BackbeatSynchronizer.Reconcile(fixture.Store, fixture.Cache, importer, null, false, default).ConfigureAwait(false);
            Assert.That(incomplete!.Imported, Is.Zero);
            Assert.That(Directory.Exists(fixture.Cache), Is.False);

            fixture.Download(external);
            fixture.SetRevision(2);
            var complete = await BackbeatSynchronizer.Reconcile(fixture.Store, fixture.Cache, importer, incomplete.Revision, false, default).ConfigureAwait(false);
            Assert.That(complete, Is.Not.Null);
            Assert.That(complete!.Imported, Is.EqualTo(2));
            Assert.That(complete.Skipped, Is.Zero);
            Assert.That(importer.GetImportedChartHashes().Sha256, Does.Contain(normal.Sha256).And.Contain(hard.Sha256));

            var cacheSource = Path.Combine(fixture.Cache, normal.AssetSet, "files");
            var maps = realm.Run(r => r.All<BeatmapInfo>().AsEnumerable().Where(b => b.Metadata.Source == cacheSource)
                .Select(b => (b.MD5Hash, SetId: b.BeatmapSet!.ID, Name: b.Path)).ToArray());
            Assert.That(maps.Select(b => b.Name), Is.EquivalentTo(new[] { normal.Filename, hard.Filename }));
            Assert.That(maps.Select(b => b.SetId).Distinct().Count(), Is.EqualTo(1));
            Assert.That(maps.Select(b => b.MD5Hash), Is.EquivalentTo(new[] { md5(createChart("Backbeat Sample [Normal]")), md5(createChart("Backbeat Sample [Hard]")) }));
            Assert.That(File.ReadAllBytes(Path.Combine(cacheSource, external.Path)), Is.EqualTo(external.Bytes));
            Assert.That(importer.CleanupOrphanedSets(), Is.Zero);
            Assert.That(await BackbeatSynchronizer.Reconcile(fixture.Store, fixture.Cache, importer, complete.Revision, false, default).ConfigureAwait(false), Is.Null);
            var restart = await BackbeatSynchronizer.Reconcile(fixture.Store, fixture.Cache, importer, null, false, default).ConfigureAwait(false);
            Assert.That(restart!.Imported, Is.Zero);
            Assert.That(restart.CacheUsage.InlineBytes + restart.CacheUsage.ChartBytes, Is.Zero);

            var later = fixture.AddBundle("Another.bme", createChart("Backbeat Sample [Another]"), [inline, external]);
            fixture.SetRevision(3);
            var appended = await BackbeatSynchronizer.Reconcile(fixture.Store, fixture.Cache, importer, restart.Revision, false, default).ConfigureAwait(false);
            Assert.That(appended!.Imported, Is.EqualTo(1));
            Assert.That(appended.CacheUsage.InlineBytes + appended.CacheUsage.CopiedBytes, Is.Zero);
            Assert.That(Directory.EnumerateDirectories(fixture.Cache).Count(), Is.EqualTo(1));
            Assert.That(realm.Run(r => r.All<BeatmapSetInfo>().Count()), Is.EqualTo(3));

            fixture.Execute("DELETE FROM bundle WHERE id = $id", ("$id", later.Id));
            fixture.SetRevision(4);
            await BackbeatSynchronizer.Reconcile(fixture.Store, fixture.Cache, importer, appended.Revision, false, default).ConfigureAwait(false);
            Assert.That(importer.GetImportedChartHashes().Sha256, Does.Contain(later.Sha256));

            realm.Write(r => r.All<BeatmapSetInfo>().AsEnumerable().Single(s => s.Beatmaps.Any(b => b.Hash == normal.Sha256)).DeletePending = true);
            var reimport = await BackbeatSynchronizer.Reconcile(fixture.Store, fixture.Cache, importer, null, true, default).ConfigureAwait(false);
            Assert.That(reimport!.Imported, Is.EqualTo(2));
            Assert.That(reimport.CacheUsage.ChartBytes, Is.Zero);

            using var other = new BackbeatStoreFixture();
            var differentStore = other.AddBundle("Other.pms", createChart("Switched store"), []);
            var switched = await BackbeatSynchronizer.Reconcile(other.Store, fixture.Cache, importer, null, false, default).ConfigureAwait(false);
            Assert.That(switched!.Imported, Is.EqualTo(1));
            Assert.That(importer.GetImportedChartHashes().Sha256, Does.Contain(later.Sha256).And.Contain(differentStore.Sha256));
        });
    }

    private static string md5(byte[] data) => Convert.ToHexStringLower(MD5.HashData(data));

    private static byte[] createChart(string title) => Encoding.UTF8.GetBytes($"""
        #PLAYER 1
        #TITLE {title}
        #ARTIST Backbeat Test
        #BPM 130
        #PLAYLEVEL 5
        #RANK 2
        #WAV01 keys/snare.wav
        #PREVIEW preview.ogg
        #00111:01000100
        #00116:00010001
        #00119:01000000
        #00252:01000100
        """);
}
