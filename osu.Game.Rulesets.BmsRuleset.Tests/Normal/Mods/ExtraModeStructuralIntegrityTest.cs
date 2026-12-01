using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;
using NUnit.Framework;
using osu.Game.Online.API;
using osu.Game.Rulesets.BmsRuleset.Beatmaps;
using osu.Game.Rulesets.BmsRuleset.Beatmaps.Objects;
using osu.Game.Rulesets.BmsRuleset.BmsParser;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Mods;
using osu.Game.Rulesets.BmsRuleset.UI.Gameplay;
using osu.Game.Scoring;
using osu.Game.Tests.Beatmaps;

namespace osu.Game.Rulesets.BmsRuleset.Tests.Normal.Mods;

[TestFixture]
public class ExtraModeStructuralIntegrityTest
{
    [Test]
    public void TestMineSurvivesAndBlocksItsLaneWithoutSeedingSamplePreferences()
    {
        var anchor = note(2000, 1);
        var mine = new BmsLandmine { Column = 1, StartTime = 500, Tick = 500, SampleKey = 3, SampleVolume = 42, LandmineDamagePercent = 30 };
        var beatmap = chart(BmsLayoutVariant.Bms5K, anchor, mine);
        var promoted = new BmsSampleEvent(500, 500, 1, 73);
        var retained = new BmsSampleEvent(1000, 1000, 3, 64);
        beatmap.BackgroundSampleEvents = [promoted, retained];

        new BmsModExtraMode().ApplyToBeatmap(beatmap);

        Assert.Multiple(() =>
        {
            Assert.That(beatmap.HitObjects, Does.Contain(anchor).And.Contain(mine));
            Assert.That((mine.Column, mine.SampleKey, mine.SampleVolume, mine.LandmineDamagePercent), Is.EqualTo((1, (ushort?)3, 42, 30d)));
            var added = beatmap.HitObjects.OfType<BmsNote>().Single(n => n != anchor);
            Assert.That(added.Column, Is.EqualTo(2));
            Assert.That((added.StartTime, added.Tick, added.SampleKey, added.SampleVolume),
                Is.EqualTo((promoted.Time, promoted.Tick, (ushort?)promoted.SampleKey, promoted.Volume)));
            Assert.That(beatmap.BackgroundSampleEvents, Is.EqualTo(new[] { retained }));
        });
    }

    [TestCase(500, 2)]
    [TestCase(1000, 2)]
    [TestCase(1500, 2)]
    [TestCase(1501, 1)]
    public void TestLongNoteBlocksItsClosedInterval(int time, int expectedColumn)
    {
        var hold = new BmsLongNote { Column = 1, StartTime = 500, Tick = 500, Duration = 1000, SampleKey = 1, TailSampleKey = 3, TailSampleVolume = 61 };
        var beatmap = chart(BmsLayoutVariant.Bms5K, hold, note(2000, 1));
        beatmap.BackgroundSampleEvents = [new BmsSampleEvent(time, time, 1, 100)];

        new BmsModExtraMode { KeepLongNotes = { Value = true } }.ApplyToBeatmap(beatmap);

        Assert.That(beatmap.HitObjects.OfType<BmsNote>().Single(n => n.StartTime == time).Column, Is.EqualTo(expectedColumn));
        Assert.That(beatmap.HitObjects.OfType<BmsLongNote>().Single(), Is.SameAs(hold));
        Assert.That((hold.EndTime, hold.TailSampleKey, hold.TailSampleVolume), Is.EqualTo((1500d, (ushort?)3, 61)));
    }

    [Test]
    public void TestEarlierLongNoteStillBlocksAfterAnInterveningStart()
    {
        var beatmap = chart(BmsLayoutVariant.Bms5K,
            new BmsLongNote { Column = 1, StartTime = 100, Tick = 100, Duration = 1400, SampleKey = 1 },
            new BmsLongNote { Column = 1, StartTime = 300, Tick = 300, Duration = 200, SampleKey = 1 },
            note(2000, 1));
        beatmap.BackgroundSampleEvents = [new BmsSampleEvent(1000, 1000, 1, 100)];

        new BmsModExtraMode { KeepLongNotes = { Value = true } }.ApplyToBeatmap(beatmap);

        Assert.That(beatmap.HitObjects.OfType<BmsNote>().Single(n => n.StartTime == 1000).Column, Is.EqualTo(2));
    }

    [TestCase(999, BmsExtraModeLevel.Auto, 2, 3)]
    [TestCase(1000, BmsExtraModeLevel.Auto, 2, 4)]
    [TestCase(1199, BmsExtraModeLevel.Auto, 2, 4)]
    [TestCase(1200, BmsExtraModeLevel.Auto, 1, 4)]
    [TestCase(999, BmsExtraModeLevel.Level1, 2, 4)]
    [TestCase(1000, BmsExtraModeLevel.Level1, 1, 4)]
    [TestCase(999, BmsExtraModeLevel.Level2, 1, 4)]
    public void TestDensityCountsEachHoldOnce(int playableCount, BmsExtraModeLevel level, int firstColumn, int secondColumn)
    {
        var hold = new BmsLongNote { StartTime = 1000, Tick = 96, Column = 5, Duration = 500, SampleKey = 3 };
        var mine = new BmsLandmine { StartTime = 2000, Tick = 192, Column = 5 };
        var beatmap = chart(BmsLayoutVariant.Bms5K, note(0, 1), note(0, 4, 2), hold, mine);
        beatmap.TimingMap = new BmsTimingMap(192, [], [new BmsBpmEvent(0, 120, 0)], [], [], []);
        beatmap.LockedLongNoteMode = BmsLongNoteMode.HellChargeNote;
        for (var i = 0; i < playableCount - 3; i++)
            beatmap.HitObjects.Add(new BmsNote { StartTime = 2500 + i * 125, Tick = 240 + i * 12, Column = 5 });

        beatmap.BackgroundSampleEvents = [new BmsSampleEvent(300, 29, 1, 100), new BmsSampleEvent(400, 38, 2, 100)];
        new BmsModExtraMode { Level = { Value = level }, KeepLongNotes = { Value = true } }.ApplyToBeatmap(beatmap);

        Assert.That(beatmap.HitObjects.Where(n => n.StartTime is 300 or 400).Select(n => n.Column), Is.EqualTo(new[] { firstColumn, secondColumn }));
        Assert.That(beatmap.BackgroundSampleEvents, Is.Empty);
    }

    [TestCase(0, 2)]
    [TestCase(23, 2)]
    [TestCase(24, 1)]
    public void TestMinimumGapAllowsTheExactMusicalBoundary(int gapTicks, int expectedColumn)
    {
        var timing = new BmsTimingMap(192, [], [new BmsBpmEvent(0, 154, 0)], [], [], []);
        var start = timing.ProjectTickToTime(192);
        var tick = 192 + gapTicks;
        var time = timing.ProjectTickToTime(tick);
        var beatmap = chart(BmsLayoutVariant.Bme7K,
            new BmsNote { Column = 1, Tick = 192, StartTime = start, SampleKey = 1 },
            new BmsNote { Column = 7, Tick = 384, StartTime = timing.ProjectTickToTime(384), SampleKey = 2 });
        beatmap.TimingMap = timing;
        beatmap.BackgroundSampleEvents = [new BmsSampleEvent(time, tick, 1, 100)];
        var original = beatmap.HitObjects[0];

        new BmsModExtraMode { Level = { Value = BmsExtraModeLevel.Level2 } }.ApplyToBeatmap(beatmap);

        Assert.That(beatmap.HitObjects.Single(n => n != original && n.Tick == tick).Column, Is.EqualTo(expectedColumn));
    }

    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void TestPromotionStopsAtEffectiveEndOfLastPlayableObject(bool hold, bool laterTap)
    {
        var source = BmsBeatmapDecoder.DecodeBytes(Encoding.UTF8.GetBytes($"""
            #TITLE Final playable time
            #BPM 120
            #BPM01 240
            #STOP01 48
            #LNTYPE 1
            #VOLWAV 73
            #WAV01 key.wav
            #WAV02 tail.wav
            #WAV03 other.wav
            #00011:01
            {(hold ? "#00151:01\n#00351:02" : string.Empty)}
            {(laterTap ? "#00215:03" : string.Empty)}
            #00101:0001
            #00208:01
            #00209:01
            #00201:0101
            #00301:01010000
            #004D1:0A
            """));
        var beatmap = (BmsBeatmap)new BmsBeatmapConverter(source, new BmsRuleset()).Convert();
        var originals = beatmap.HitObjects.ToArray();
        var bgm = beatmap.BackgroundSampleEvents;
        Assert.That(bgm.Select(e => (e.Tick, e.Time)), Is.EqualTo(new[] { (288L, 3000d), (384L, 4000d), (480L, 4750d), (576L, 5250d), (624L, 5500d) }));
        if (hold)
            Assert.That(originals.OfType<BmsLongNote>().Single().EndTime, Is.EqualTo(5250));

        new BmsModExtraMode { KeepLongNotes = { Value = true } }.ApplyToBeatmap(beatmap);

        var added = beatmap.HitObjects.Except(originals).ToArray();
        var promotedCount = hold ? 4 : 2;
        TestContext.Out.WriteLine($"Promoted ticks: {string.Join(", ", added.Select(n => n.Tick))}");
        Assert.Multiple(() =>
        {
            Assert.That(beatmap.HitObjects, Is.SupersetOf(originals));
            Assert.That(added.Select(n => n.Column), Is.EqualTo(Enumerable.Repeat(hold ? 2 : 1, promotedCount)));
            Assert.That(added.Select(n => (n.Tick, n.StartTime, n.SampleKey, n.SampleVolume)),
                Is.EqualTo(bgm.Take(promotedCount).Select(e => (e.Tick, e.Time, (ushort?)e.SampleKey, e.Volume))));
            Assert.That(beatmap.BackgroundSampleEvents, Is.EqualTo(bgm.Skip(promotedCount)));
        });
    }

    [Test]
    public void TestPromotionAtFractionalHoldTailRespectsItsLane()
    {
        var source = BmsBeatmapDecoder.DecodeBytes(Encoding.UTF8.GetBytes("""
            #TITLE Fractional release time
            #BPM 147
            #LNTYPE 1
            #WAV01 key.wav
            #WAV02 tail.wav
            #WAV03 other.wav
            #00015:03
            #00051:0000010000020000
            #00001:0000000000010100
            """));
        var beatmap = (BmsBeatmap)new BmsBeatmapConverter(source, new BmsRuleset()).Convert();
        var hold = beatmap.HitObjects.OfType<BmsLongNote>().Single();
        var tail = beatmap.BackgroundSampleEvents[0];
        var afterTail = beatmap.BackgroundSampleEvents[1];
        Assert.That(tail.Tick, Is.EqualTo(120));
        Assert.That(tail.Time, Is.EqualTo(Math.BitIncrement(hold.EndTime)));

        new BmsModExtraMode { KeepLongNotes = { Value = true } }.ApplyToBeatmap(beatmap);

        var added = beatmap.HitObjects.OfType<BmsNote>().SingleOrDefault(n => n.Tick == tail.Tick);
        Assert.That(added?.Column, Is.EqualTo(2));
        Assert.That(beatmap.BackgroundSampleEvents, Is.EqualTo(new[] { afterTail }));
    }

    [TestCase(BmsLayoutVariant.Bms5KDouble, 5, 10, 5)]
    [TestCase(BmsLayoutVariant.Bme7KDouble, 7, 14, 7)]
    [TestCase(BmsLayoutVariant.Pms9KDouble, 8, 8, 8)]
    [TestCase(BmsLayoutVariant.Pms9KDouble, 17, 17, 17)]
    public void TestAvailablePreferredDoubleLaneAndAlternation(BmsLayoutVariant layout, int source, int first, int second)
    {
        var beatmap = chart(layout, note(2000, source));
        beatmap.BackgroundSampleEvents = [new BmsSampleEvent(500, 500, 1, 100), new BmsSampleEvent(1000, 1000, 1, 100)];

        new BmsModExtraMode().ApplyToBeatmap(beatmap);

        Assert.That(beatmap.HitObjects.Where(n => n.StartTime < 2000).Select(n => n.Column), Is.EqualTo(new[] { first, second }));
    }

    [TestCase(2, false)]
    [TestCase(0, true)]
    public void TestDoubleFallbackReachesSameKeyOnOtherSide(int openColumn, bool scratch)
    {
        var beatmap = chart(BmsLayoutVariant.Bms5KDouble, note(2000, openColumn));
        for (var column = 0; column < beatmap.TotalColumns; column++)
        {
            if (column != openColumn)
                beatmap.HitObjects.Add(note(1000, column, 2));
        }

        beatmap.BackgroundSampleEvents = [new BmsSampleEvent(1000, 1000, 1, 100)];
        apply(beatmap, scratch);

        Assert.That(beatmap.BackgroundSampleEvents, Is.Empty);
        Assert.That(beatmap.HitObjects.Single(n => n.SampleKey == 1 && n.StartTime == 1000).Column, Is.EqualTo(openColumn));
    }

    [Test]
    public void TestDoubleFallbackDoesNotWrapAcrossTheSideBoundary()
    {
        var beatmap = chart(BmsLayoutVariant.Pms9KDouble, note(2000, 17), note(1000, 17, 2), note(1000, 16, 2), note(1000, 7, 2));
        beatmap.BackgroundSampleEvents = [new BmsSampleEvent(1000, 1000, 1, 100)];

        new BmsModExtraMode().ApplyToBeatmap(beatmap);

        Assert.That(beatmap.HitObjects.Single(n => n.SampleKey == 1 && n.StartTime == 1000).Column, Is.EqualTo(6));
    }

    [TestCase(false, 1)]
    [TestCase(true, 0)]
    public void TestScratchEligibilityInSinglePlay(bool scratch, int expectedColumn)
    {
        var beatmap = chart(BmsLayoutVariant.Bme7K2P, note(2000, 0));
        beatmap.BackgroundSampleEvents = [new BmsSampleEvent(500, 500, 1, 100)];

        apply(beatmap, scratch);

        Assert.That(beatmap.HitObjects.Single(n => n.StartTime == 500).Column, Is.EqualTo(expectedColumn));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void TestDisabledAndRepeatedConversions(bool removeMines)
    {
        var beatmap = chart(BmsLayoutVariant.Bms5K, note(2000, 1), new BmsLandmine { Column = 1, StartTime = 500, Tick = 500 });
        beatmap.BackgroundSampleEvents = [new BmsSampleEvent(500, 500, 1, 81), new BmsSampleEvent(500, 500, 1, 81)];
        var working = new TestWorkingBeatmap(beatmap);
        var ruleset = new BmsRuleset().RulesetInfo;

        BmsBeatmap convert(bool enabled) => (BmsBeatmap)working.GetPlayableBeatmap(ruleset,
            !enabled ? [] : removeMines ? [new BmsModExtraMode(), new BmsModNoMine()] : [new BmsModExtraMode()]);

        var first = convert(true);
        var disabled = convert(false);
        var repeated = convert(true);

        Assert.Multiple(() =>
        {
            Assert.That(first.HitObjects.OfType<BmsLandmine>().Count(), Is.EqualTo(removeMines ? 0 : 1));
            Assert.That(first.HitObjects.OfType<BmsNote>().Where(n => n.StartTime == 500).Select(n => n.Column), Is.EqualTo(new[] { 2, 3 }));
            Assert.That(first.BackgroundSampleEvents, Is.Empty);
            Assert.That(repeated.HitObjects.Select(n => (n.StartTime, n.Column, n.SampleKey)),
                Is.EqualTo(first.HitObjects.Select(n => (n.StartTime, n.Column, n.SampleKey))));
            Assert.That(disabled.HitObjects.Count, Is.EqualTo(2));
            Assert.That(disabled.BackgroundSampleEvents.Count, Is.EqualTo(2));
            Assert.That(beatmap.HitObjects.Count, Is.EqualTo(2));
            Assert.That(beatmap.BackgroundSampleEvents.Count, Is.EqualTo(2));
        });
    }

    [Test]
    public void TestRemoveLongNotesFreesTheBodyAndPreservesReleaseOccurrences()
    {
        var source = decodeResource("remove-long-notes.bms");
        var working = new TestWorkingBeatmap(source);
        var ruleset = new BmsRuleset().RulesetInfo;
        var mod = new BmsModExtraMode();
        BmsBeatmap convert() => (BmsBeatmap)working.GetPlayableBeatmap(ruleset, [mod]);

        var removed = convert();
        mod.KeepLongNotes.Value = true;
        var kept = convert();
        mod.KeepLongNotes.Value = false;
        var removedAgain = convert();
        mod.KeepLongNotes.Value = true;
        var keptAgain = convert();
        var heads = kept.HitObjects.OfType<BmsLongNote>().ToArray();
        var releases = source.LongNoteTailSampleEvents;
        var bodySound = source.BackgroundSampleEvents[0];
        var coincidentBgm = source.BackgroundSampleEvents[1];

        Assert.Multiple(() =>
        {
            Assert.That(heads, Has.Length.EqualTo(3));
            Assert.That(heads.Single(n => n.Column == 0).TailSampleKey, Is.Null);
            Assert.That(releases, Is.EqualTo(new[] { coincidentBgm, coincidentBgm }));
            Assert.That(kept.LongNoteTailSampleEvents, Is.EqualTo(releases));
            Assert.That(kept.BackgroundSampleEvents, Is.Empty);
            Assert.That(kept.HitObjects.Single(n => n.Tick == bodySound.Tick).Column, Is.EqualTo(3));
            Assert.That(removed.HitObjects.OfType<BmsLongNote>(), Is.Empty);
            Assert.That(removed.HitObjects.Single(n => n.Tick == bodySound.Tick).Column, Is.EqualTo(1));
            Assert.That(removed.HitObjects.Where(n => n.Tick == coincidentBgm.Tick).Select(n => (n.Column, n.SampleKey, n.SampleVolume)),
                Is.EqualTo(new[] { (3, (ushort?)coincidentBgm.SampleKey, coincidentBgm.Volume) }));
            Assert.That(removed.BackgroundSampleEvents, Is.EqualTo(releases));
            Assert.That(removed.LongNoteTailSampleEvents, Is.Empty);
            Assert.That(BmsGameplayAudioController.GetSampleUsages(removed).Count(u =>
                u.SampleKey == coincidentBgm.SampleKey && u.Time == coincidentBgm.Time && u.ResumeAfterSeek), Is.EqualTo(2));
            foreach (var head in heads)
            {
                var tap = removed.HitObjects.Single(n => n.Tick == head.Tick && n.Column == head.Column);
                Assert.That(tap, Is.TypeOf<BmsNote>());
                Assert.That((tap.StartTime, tap.SampleKey, tap.SampleVolume, tap.ScrollPositionAtStartTime, tap.JudgementRate),
                    Is.EqualTo((head.StartTime, head.SampleKey, head.SampleVolume, head.ScrollPositionAtStartTime, head.JudgementRate)));
                Assert.That(tap.SourceChannel, Is.EqualTo(BmsLayout.NormaliseChannel(head.SourceChannel)));
            }

            Assert.That(ExtraModeDifferentialParityTest.rows(removedAgain), Is.EqualTo(ExtraModeDifferentialParityTest.rows(removed)));
            Assert.That(ExtraModeDifferentialParityTest.rows(keptAgain), Is.EqualTo(ExtraModeDifferentialParityTest.rows(kept)));
            Assert.That(keptAgain.LongNoteTailSampleEvents, Is.EqualTo(releases));
            Assert.That(source.HitObjects.OfType<BmsLongNote>().Count(), Is.EqualTo(3));
            Assert.That(source.LongNoteTailSampleEvents, Is.SameAs(releases));
            Assert.That(source.BackgroundSampleEvents, Is.EqualTo(new[] { bodySound, coincidentBgm }));
        });
    }

    [Test]
    public void TestRemoveLongNotesDoesNotRepeatReleasesMovedByBackgroundKeysound()
    {
        var source = decodeResource("remove-long-notes.bms");
        var beatmap = (BmsBeatmap)new BmsBeatmapConverter(source, new BmsRuleset()).Convert();
        new BmsModBackgroundKeysound().ApplyToBeatmap(beatmap);
        var audio = beatmap.BackgroundSampleEvents;
        Assert.That(beatmap.LongNoteTailSampleEvents, Is.Not.Empty);

        new BmsModExtraMode().ApplyToBeatmap(beatmap);

        Assert.That(beatmap.HitObjects.OfType<BmsLongNote>(), Is.Empty);
        Assert.That(beatmap.LongNoteTailSampleEvents, Is.Empty);
        Assert.That(beatmap.BackgroundSampleEvents, Is.EqualTo(audio));
    }

    [TestCase(BmsLongNoteMode.LongNote)]
    [TestCase(BmsLongNoteMode.ChargeNote)]
    [TestCase(BmsLongNoteMode.HellChargeNote)]
    public void TestRemoveLongNotesWithoutBackgroundCandidates(BmsLongNoteMode mode)
    {
        var source = BmsBeatmapDecoder.DecodeBytes(Encoding.UTF8.GetBytes("""
            #TITLE Final scratch hold
            #BPM 147
            #LNTYPE 1
            #WAV01 key.wav
            #WAV02 release.wav
            #00011:01
            #00156:01000002
            #001D1:000A
            """));
        var beatmap = (BmsBeatmap)new BmsBeatmapConverter(source, new BmsRuleset()).Convert();
        beatmap.LockedLongNoteMode = mode;
        var hold = beatmap.HitObjects.OfType<BmsLongNote>().Single();
        var mine = beatmap.HitObjects.OfType<BmsLandmine>().Single();
        var release = beatmap.LongNoteTailSampleEvents.Single();
        var insideFormerBody = new BmsSampleEvent(mine.StartTime, mine.Tick, 1, 81);
        var mod = new BmsModExtraMode();
        Assert.That(beatmap.BackgroundSampleEvents, Is.Empty);
        mod.ApplyToBeatmap(beatmap);

        var withCandidate = (BmsBeatmap)new BmsBeatmapConverter(source, new BmsRuleset()).Convert();
        withCandidate.BackgroundSampleEvents = [insideFormerBody];
        mod.ApplyToBeatmap(withCandidate);

        Assert.Multiple(() =>
        {
            Assert.That(beatmap.LockedLongNoteMode, Is.EqualTo(mode));
            Assert.That(beatmap.HitObjects, Has.Count.EqualTo(3).And.Contain(mine));
            Assert.That(beatmap.HitObjects.Single(n => n.Column == hold.Column), Is.TypeOf<BmsNote>());
            Assert.That(beatmap.HitObjects.Select(n => (n.StartTime, n.Column)).Distinct().Count(), Is.EqualTo(3));
            Assert.That(beatmap.BackgroundSampleEvents, Is.EqualTo(new[] { release }));
            Assert.That(withCandidate.HitObjects, Has.Count.EqualTo(3));
            Assert.That(withCandidate.BackgroundSampleEvents, Is.EqualTo(new[] { insideFormerBody, release }));
        });
    }

    [TestCase("""{"acronym":"EXT"}""", false)]
    [TestCase("""{"acronym":"EXT","settings":{"keep_long_notes":true}}""", true)]
    public void TestKeepLongNotesModSettingsRoundTrip(string json, bool enabled)
    {
        var ruleset = new BmsRuleset();
        var restored = (BmsModExtraMode)JsonConvert.DeserializeObject<APIMod>(json)!.ToMod(ruleset);
        var saved = JsonConvert.SerializeObject(new APIMod(restored));

        Assert.That(restored.KeepLongNotes.Value, Is.EqualTo(enabled));
        Assert.That(saved, Is.EqualTo(json));
    }

    [TestCase("_14FUSEI.bms")]
    [TestCase("99_outlaw_rat.bms")]
    public void TestRemoveLongNotesOnRealCharts(string file)
    {
        var source = decodeResource(file);
        var ruleset = new BmsRuleset();
        BmsBeatmap convert() => (BmsBeatmap)new BmsBeatmapConverter(source, ruleset) { BranchRandomValueSelector = _ => 1 }.Convert();

        var original = convert();
        var holds = original.HitObjects.OfType<BmsLongNote>().ToLookup(n => n.Column);
        var originalPositions = original.HitObjects.Select(n => (n.StartTime, n.Column)).ToHashSet();
        var holdCount = holds.Sum(group => group.Count());
        Assert.That(holdCount, Is.GreaterThan(20));

        foreach (var keepLongNotes in new[] { false, true })
        {
            var mod = new BmsModExtraMode { IncludeScratch = { Value = true }, KeepLongNotes = { Value = keepLongNotes } };
            mod.ApplyToBeatmap(convert());
            var times = new double[7];
            var result = convert();
            for (var i = 0; i < times.Length; i++)
            {
                var converted = i == 0 ? result : convert();
                var start = Stopwatch.GetTimestamp();
                mod.ApplyToBeatmap(converted);
                times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            }

            var added = result.HitObjects.Where(n => !originalPositions.Contains((n.StartTime, n.Column))).ToArray();
            var promoted = added.Select(n => new BmsSampleEvent(n.StartTime, n.Tick, n.SampleKey!.Value, n.SampleVolume));
            var inFormerBodies = added.Count(n => holds[n.Column].Any(h => h.StartTime < n.StartTime && n.StartTime <= h.EndTime));
            var tailAudio = keepLongNotes ? [] : original.LongNoteTailSampleEvents;
            TestContext.Out.WriteLine($"{file}, keep={keepLongNotes}: {holdCount} holds, {original.BackgroundSampleEvents.Count} BGM, {original.LongNoteTailSampleEvents.Count} releases, {added.Length} promotions ({inFormerBodies} in former bodies), median {times.Order().ElementAt(3):F3} ms");

            Assert.Multiple(() =>
            {
                Assert.That(result.HitObjects.OfType<BmsLongNote>().Count(), Is.EqualTo(keepLongNotes ? holdCount : 0));
                Assert.That(result.LongNoteTailSampleEvents, Is.EqualTo(keepLongNotes ? original.LongNoteTailSampleEvents : []));
                Assert.That(result.BackgroundSampleEvents.Concat(promoted), Is.EquivalentTo(original.BackgroundSampleEvents.Concat(tailAudio)));
                Assert.That(result.HitObjects.Where(n => originalPositions.Contains((n.StartTime, n.Column)))
                    .Select(n => (n.Tick, n.StartTime, n.Column, n.SampleKey, n.SampleVolume)),
                    Is.EquivalentTo(original.HitObjects.Select(n => (n.Tick, n.StartTime, n.Column, n.SampleKey, n.SampleVolume))));
                Assert.That(added.All(n => n is BmsNote && n.Column >= 0 && n.Column < result.TotalColumns), Is.True);
                Assert.That(added.Select(n => (n.StartTime, n.Column)).Distinct().Count(), Is.EqualTo(added.Length));
                Assert.That(inFormerBodies, keepLongNotes ? Is.Zero : Is.Positive);
            });
        }
    }

    [TestCase("03_outlaw_spa.bms")]
    [TestCase("_14ANOTHER.bms")]
    [TestCase("7HYPER.bml")]
    public void TestRealChartIntegrityAndDeterminism(string file)
    {
        var source = decodeResource(file);
        var ruleset = new BmsRuleset();
        BmsBeatmap convert() => (BmsBeatmap)new BmsBeatmapConverter(source, ruleset) { BranchRandomValueSelector = _ => 1 }.Convert();

        var unmodified = ExtraModeDifferentialParityTest.rows(convert()).ToArray();
        var beatmap = convert();
        var originals = beatmap.HitObjects.ToArray();
        var originalBgm = beatmap.BackgroundSampleEvents;
        var originalTails = beatmap.LongNoteTailSampleEvents;
        var mod = new BmsModExtraMode { IncludeScratch = { Value = true }, KeepLongNotes = { Value = true } };
        mod.ApplyToBeatmap(convert());
        var times = new double[7];
        for (var i = 0; i < times.Length; i++)
        {
            var converted = i == 0 ? beatmap : convert();
            var start = Stopwatch.GetTimestamp();
            mod.ApplyToBeatmap(converted);
            times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        }

        var added = beatmap.HitObjects.Except(originals).ToArray();
        var promoted = added.Select(n => new BmsSampleEvent(n.StartTime, n.Tick, n.SampleKey!.Value, n.SampleVolume));
        var chartObjectsByLane = originals.ToLookup(n => n.Column);
        TestContext.Out.WriteLine($"{file}: {originals.Length} originals, {originalBgm.Count} BGM, {added.Length} promotions, median {times.Order().ElementAt(3):F3} ms");
        var actualRows = ExtraModeDifferentialParityTest.rows(beatmap).ToArray();
        TestContext.Out.WriteLine($"{file}: SHA-256 {Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', actualRows))))}");

        var repeated = convert();
        mod.ApplyToBeatmap(repeated);
        Assert.Multiple(() =>
        {
            Assert.That(beatmap.HitObjects.Intersect(originals).Count(), Is.EqualTo(originals.Length));
            Assert.That(beatmap.LongNoteTailSampleEvents, Is.SameAs(originalTails));
            Assert.That(beatmap.BackgroundSampleEvents.Concat(promoted), Is.EquivalentTo(originalBgm));
            Assert.That(added, Is.Not.Empty);
            Assert.That(added.All(n => n.Column >= 0 && n.Column < beatmap.TotalColumns), Is.True);
            Assert.That(added.Select(n => (n.Column, n.StartTime)).Distinct().Count(), Is.EqualTo(added.Length));
            Assert.That(added.Any(n => chartObjectsByLane[n.Column].Any(original =>
                original.StartTime == n.StartTime || original is BmsLongNote hold && hold.StartTime <= n.StartTime && n.StartTime <= hold.EndTime)), Is.False);
            Assert.That(ExtraModeDifferentialParityTest.rows(repeated), Is.EqualTo(actualRows));
            Assert.That(ExtraModeDifferentialParityTest.rows(convert()), Is.EqualTo(unmodified));
        });
    }

    private static BmsDecodedBeatmap decodeResource(string file)
    {
        var assembly = typeof(ExtraModeStructuralIntegrityTest).Assembly;
        var resource = assembly.GetManifestResourceNames().Single(name => name.EndsWith("." + file, StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(resource)!;
        using var data = new MemoryStream();
        stream.CopyTo(data);
        return (BmsDecodedBeatmap)BmsBeatmapDecoder.DecodeBytes(data.ToArray(), randomValueSelector: _ => 1);
    }

    private static BmsNote note(int time, int column, ushort sample = 1) => new() { StartTime = time, Tick = time, Column = column, SampleKey = sample };

    private static BmsBeatmap chart(BmsLayoutVariant layout, params BmsHitObject[] originals) => new()
    {
        LayoutVariant = layout,
        TotalColumns = BmsLayout.GetTotalColumns(layout),
        HitObjects = [.. originals],
        SampleDefinitions = new Dictionary<ushort, string> { [1] = "key.wav", [2] = "block.wav", [3] = "other.wav" },
    };

    private static void apply(BmsBeatmap beatmap, bool scratch)
    {
        var mod = new BmsModExtraMode { IncludeScratch = { Value = scratch } };
        mod.ApplyToBeatmap(beatmap);
    }
}
