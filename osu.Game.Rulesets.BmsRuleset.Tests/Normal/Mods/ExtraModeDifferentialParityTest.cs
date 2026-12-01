using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using osu.Game.Rulesets.BmsRuleset.Beatmaps;
using osu.Game.Rulesets.BmsRuleset.Beatmaps.Objects;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Mods;

namespace osu.Game.Rulesets.BmsRuleset.Tests.Normal.Mods;

[TestFixture]
public class ExtraModeDifferentialParityTest
{
    [TestCase("generation")]
    [TestCase("occupancy")]
    public void TestEquivalentInput(string fixture) => assertRows(rows(decode(fixture)), reference(fixture, 0, false));

    [TestCase(BmsExtraModeLevel.Auto, 4)]
    [TestCase(BmsExtraModeLevel.Level2, 3)]
    public void TestGenerationWithTempoChangeAndSampleAliases(BmsExtraModeLevel level, int secondColumn)
    {
        var original = reference("generation", 0, false);
        var java = reference("generation", 1, false);
        var beatmap = decode("generation");
        new BmsModExtraMode { Level = { Value = level } }.ApplyToBeatmap(beatmap);

        string[] expected =
        [
            "0,0,3,1,tap,0",
            "48,500000,3,1,tap,0",
            $"72,750000,{secondColumn},1,tap,0",
            "96,1000000,5,2,tap,0",
            "120,1250000,-1,3,bgm,0",
            "264,2750000,3,1,tap,0",
            "288,3000000,3,1,tap,0",
            "384,3500000,3,1,tap,0",
            "576,4500000,-1,3,bgm,0",
        ];

        assertRows(rows(beatmap), expected);
        Assert.That(java.Where(line => line.Contains(",bgm,", StringComparison.Ordinal)), Is.Empty);
        Assert.That(java.Except(original).Any(line => line.StartsWith("576,4500000,", StringComparison.Ordinal)), Is.True);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void TestOccupancyAndSimultaneousPromotions(bool scratch)
    {
        var fixture = "occupancy";
        var original = reference(fixture, 0, false);
        var java = reference(fixture, 1, scratch);
        var beatmap = decode(fixture);
        new BmsModExtraMode { IncludeScratch = { Value = scratch }, KeepLongNotes = { Value = true } }.ApplyToBeatmap(beatmap);

        string[] changed =
        [
            "192,2000000,2,1,tap,0",
            $"288,3000000,{(scratch ? 0 : 3)},1,tap,0",
            "336,3500000,2,1,tap,0",
        ];
        var promoted = scratch ? changed.Append("384,4000000,0,1,tap,0") : changed;
        var expected = original.Except(new[] { "192,2000000,-1,1,bgm,0", "288,3000000,-1,1,bgm,0", "336,3500000,-1,1,bgm,0" });
        if (scratch)
            expected = expected.Except(new[] { "384,4000000,-1,1,bgm,0" });

        assertRows(rows(beatmap), expected.Concat(promoted));
        Assert.That(java, Does.Contain(changed[1]).And.Contain("288,3000000,-1,2,bgm,0"));
        Assert.That(java, Does.Contain(scratch ? "384,4000000,0,1,tap,0" : "384,4000000,-1,1,bgm,0"));
    }

    [Test]
    public void TestJavaDepthTwoOverwritesTheFirstPromotion()
    {
        var one = reference("occupancy", 1, false);
        var two = reference("occupancy", 2, false);
        Assert.That(one.Where(line => line.StartsWith("288,", StringComparison.Ordinal)), Is.EquivalentTo(new[]
        {
            "288,3000000,2,0,mine,0", "288,3000000,3,1,tap,0", "288,3000000,-1,2,bgm,0",
        }));
        Assert.That(two.Where(line => line.StartsWith("288,", StringComparison.Ordinal)), Is.EquivalentTo(new[]
        {
            "288,3000000,2,0,mine,0", "288,3000000,3,2,tap,0",
        }));
    }

    [TestCase(false, "0Z", 35, 3, 5)]
    [TestCase(true, "0z", 61, 3, 5)]
    [TestCase(true, "0Z", 35, 7, 2)]
    [TestCase(false, "0Y", 34, 7, 2)]
    public void TestAliasesFollowConsecutiveSlotsInTheSelectedBase(bool base62, string seed, int seedKey, int firstColumn, int secondColumn)
    {
        var baseHeader = base62 ? "#RANDOM 2\n#IF 2\n#BASE 62\n#ENDIF\n#ENDRANDOM" : string.Empty;
        var source = BmsBeatmapDecoder.DecodeBytes(Encoding.UTF8.GetBytes($"""
            #TITLE Consecutive sample slots
            #BPM 120
            #VOLWAV 73
            {baseHeader}
            #WAV{seed} key.wav
            #WAV10 key.wav
            #WAV11 key.wav
            #WAV12 unrelated.wav
            #WAV13 key.wav
            #00011:{seed}
            #00001:0010
            #00101:11121300
            #00218:{seed}
            """), randomValueSelector: _ => 1);
        var ruleset = new BmsRuleset();
        var converted = (BmsBeatmap)new BmsBeatmapConverter(source, ruleset) { BranchRandomValueSelector = _ => 2 }.Convert();
        var beatmap = (BmsBeatmap)new BmsBeatmapConverter(converted, ruleset).Convert();
        var originals = beatmap.HitObjects.ToArray();
        var bgm = beatmap.BackgroundSampleEvents;
        Assert.That(originals.Select(n => n.SampleKey), Is.EqualTo(new[] { seedKey, seedKey }));
        Assert.That(bgm.Select(e => e.SampleKey), Is.EqualTo(new[] { 64, 65, 66, 67 }));

        new BmsModExtraMode().ApplyToBeatmap(beatmap);

        var added = beatmap.HitObjects.Except(originals).ToArray();
        TestContext.Out.WriteLine($"Added slots: {string.Join(", ", added.Select(n => n.SampleKey))}");
        Assert.Multiple(() =>
        {
            Assert.That(added.Select(n => n.Column), Is.EqualTo(new[] { firstColumn, secondColumn, 7 }));
            Assert.That(added.Select(n => (n.Tick, n.StartTime, n.SampleKey, n.SampleVolume)),
                Is.EqualTo(bgm.Where(e => e.SampleKey != 66).Select(e => (e.Tick, e.Time, (ushort?)e.SampleKey, e.Volume))));
            Assert.That(beatmap.BackgroundSampleEvents, Is.EqualTo(bgm.Where(e => e.SampleKey == 66)));
            Assert.That(converted.BackgroundSampleEvents, Is.SameAs(bgm));
        });
    }

    [TestCase("Piano_001.wav", "pIANO_002.wav", 3)]
    [TestCase("kitA/piano.wav", "kitB/drum.wav", 3)]
    [TestCase("drums/piano.wav", "keys/piano.wav", -1)]
    [TestCase("a", "A", 3)]
    [TestCase("a", "ab", -1)]
    [TestCase("霧.wav", "霞.wav", -1)]
    public void TestSoundGroupingPreservesThePromotedSample(string originalResource, string aliasResource, int column)
    {
        var beatmap = decodeChart($"""
            #BPM 120
            #VOLWAV 73
            #WAV01 {originalResource}
            #WAV02 {aliasResource}
            #00111:01
            #00201:02
            #00318:01
            """);
        var originals = beatmap.HitObjects.ToArray();
        var sample = beatmap.BackgroundSampleEvents.Single();

        new BmsModExtraMode().ApplyToBeatmap(beatmap);

        var added = beatmap.HitObjects.Except(originals).SingleOrDefault();
        Assert.That(added?.Column ?? -1, Is.EqualTo(column));
        Assert.That(beatmap.SampleDefinitions[2], Is.EqualTo(aliasResource));
        if (added != null)
        {
            Assert.That((added.SampleKey, added.Tick, added.StartTime, added.SampleVolume),
                Is.EqualTo(((ushort?)sample.SampleKey, sample.Tick, sample.Time, sample.Volume)));
            Assert.That(beatmap.BackgroundSampleEvents, Is.Empty);
        }
        else
            Assert.That(beatmap.BackgroundSampleEvents.Single(), Is.SameAs(sample));
    }

    [TestCase("18", "piano.wav", 7)]
    [TestCase("15", "piano.wav", 5)]
    [TestCase("18", "other.wav", -1)]
    public void TestFallbackRequiresAnEligibleSound(string lastChannel, string alias, int column)
    {
        var beatmap = decodeChart($"""
            #BPM 120
            #WAV01 piano.wav
            #WAV02 drum.wav
            #WAV03 {alias}
            #00111:01
            #00201:03
            #003{lastChannel}:01
            """);
        var sample = beatmap.BackgroundSampleEvents.Single();

        new BmsModExtraMode().ApplyToBeatmap(beatmap);

        Assert.That(beatmap.HitObjects.SingleOrDefault(n => n.Tick == sample.Tick)?.Column ?? -1, Is.EqualTo(column));
        Assert.That(beatmap.BackgroundSampleEvents.Count, Is.EqualTo(column == -1 ? 1 : 0));
    }

    private static BmsBeatmap decodeChart(string chart) =>
        (BmsBeatmap)new BmsBeatmapConverter(BmsBeatmapDecoder.DecodeBytes(Encoding.UTF8.GetBytes(chart)), new BmsRuleset()).Convert();

    private static BmsBeatmap decode(string fixture)
    {
        using var stream = openResource(fixture + ".bms");
        using var data = new MemoryStream();
        stream.CopyTo(data);
        return (BmsBeatmap)new BmsBeatmapConverter(BmsBeatmapDecoder.DecodeBytes(data.ToArray()), new BmsRuleset()).Convert();
    }

    private static string[] reference(string fixture, int depth, bool scratch)
    {
        using var reader = new StreamReader(openResource($"{fixture}-{depth}-{scratch.ToString().ToLowerInvariant()}.csv"));
        return reader.ReadToEnd().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    }

    private static Stream openResource(string name) => typeof(ExtraModeDifferentialParityTest).Assembly
        .GetManifestResourceStream($"osu.Game.Rulesets.BmsRuleset.Tests.reference_fixtures.extra_mode.{name}")
        ?? throw new InvalidOperationException($"Missing Extra Mode fixture {name}");

    internal static IEnumerable<string> rows(BmsBeatmap beatmap) => beatmap.HitObjects
        .Select(n => row(n.Tick, n.StartTime, n.Column, n.SampleKey,
            n is BmsLongNote ? "hold" : n is BmsLandmine ? "mine" : "tap", n is BmsLongNote hold ? hold.Duration : 0))
        .Concat(beatmap.BackgroundSampleEvents.Select(e => row(e.Tick, e.Time, -1, e.SampleKey, "bgm", 0)));

    private static string row(long tick, double time, int column, ushort? sample, string kind, double duration) =>
        string.Create(CultureInfo.InvariantCulture, $"{tick},{Math.Round(time * 1000)},{column},{sample},{kind},{Math.Round(duration * 1000)}");

    private static void assertRows(IEnumerable<string> actual, IEnumerable<string> expected)
    {
        var actualRows = actual.Order(StringComparer.Ordinal).ToArray();
        TestContext.Out.WriteLine(string.Join('\n', actualRows));
        Assert.That(actualRows, Is.EqualTo(expected.Order(StringComparer.Ordinal).ToArray()));
    }
}
