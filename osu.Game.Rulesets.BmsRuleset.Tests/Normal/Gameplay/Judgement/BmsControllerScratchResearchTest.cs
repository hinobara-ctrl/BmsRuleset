using System.Collections.Generic;
using NUnit.Framework;
using osu.Game.Rulesets.BmsRuleset.Beatmaps;
using osu.Game.Rulesets.BmsRuleset.Beatmaps.Objects;
using osu.Game.Rulesets.BmsRuleset.BmsParser;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Judgement;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Judgement.State;
using osu.Game.Rulesets.BmsRuleset.IO.Input;
using osu.Game.Rulesets.Scoring;

namespace osu.Game.Rulesets.BmsRuleset.Tests.Normal.Gameplay.Judgement;

public class BmsControllerScratchResearchTest
{
    [TestCase(BmsLongNoteMode.LongNote)]
    [TestCase(BmsLongNoteMode.ChargeNote)]
    [TestCase(BmsLongNoteMode.HellChargeNote)]
    public void ReleaseAndBothSameTimeReversalOrdersAtTail(BmsLongNoteMode mode)
    {
        var release = play(mode, null);
        var releaseFirst = play(mode, false);
        var pressFirst = play(mode, true);

        Assert.That(release, Is.EqualTo(mode == BmsLongNoteMode.LongNote ? (true, HitResult.Perfect) : (false, HitResult.None)));
        Assert.That(releaseFirst, Is.EqualTo((true, HitResult.Perfect)));
        Assert.That(pressFirst, Is.EqualTo((true, HitResult.Perfect)));
    }

    [TestCase(BmsLongNoteMode.LongNote, false)]
    [TestCase(BmsLongNoteMode.ChargeNote, false)]
    [TestCase(BmsLongNoteMode.HellChargeNote, false)]
    [TestCase(BmsLongNoteMode.ChargeNote, true)]
    [TestCase(BmsLongNoteMode.HellChargeNote, true)]
    public void ScratchProcessorPreservesTheExistingTailRequirement(BmsLongNoteMode mode, bool invertAtTail)
    {
        const int start = 1000;
        const int end = 1600;
        var beatmap = new BmsBeatmap { LayoutVariant = BmsLayoutVariant.Bme7K, Rank = 2, LockedLongNoteMode = mode };
        var note = new BmsLongNote { Beatmap = beatmap, Column = 0, StartTime = start, Duration = end - start };
        var output = new BmsRecordingJudgementOutput();
        var engine = new BmsJudgementEngine([note], beatmap.LayoutVariant, 0, output);
        var processor = new BmsAnalogScratchProcessor(256, 144, 50, BmsAction.Scratch);
        var transitions = new List<BmsScratchTransition>();
        var position = (short)83;

        processor.Reset(0, 80, transitions);
        processor.Sample(ns(start), position, transitions);
        for (var time = start + 40; time < end - 60; time += 40)
            processor.Sample(ns(time), ++position, transitions);
        processor.Sample(ns(end - 60), ++position, transitions);
        if (invertAtTail)
            processor.Sample(ns(end), (short)(position - 2), transitions);
        processor.Advance(ns(end), transitions);

        Assert.That(transitions, Is.EqualTo(invertAtTail
            ? new[] { new BmsScratchTransition(ns(start), BmsAction.Scratch, true), new(ns(end), BmsAction.Scratch, false), new(ns(end), BmsAction.ScratchReverse, true) }
            : new[] { new BmsScratchTransition(ns(start), BmsAction.Scratch, true), new(ns(end), BmsAction.Scratch, false) }));

        foreach (var edge in transitions)
            engine.QueueInput(edge.TimestampNanoseconds / 1_000_000d, 0, edge.Pressed, edge.Action == BmsAction.ScratchReverse);
        engine.ProcessFrame(new BmsFrameContext(end, 1), end);

        var state = engine.GetColumn(0).GetLongNoteState(note);
        var expectsTail = mode == BmsLongNoteMode.LongNote || invertAtTail;
        Assert.That((state.TailJudged, state.TailResult), Is.EqualTo(expectsTail ? (true, HitResult.Perfect) : (false, HitResult.None)));

        static ulong ns(int milliseconds) => (ulong)milliseconds * 1_000_000;
    }

    private static (bool Judged, HitResult Result) play(BmsLongNoteMode mode, bool? reversePressFirst)
    {
        const double start = 1000;
        const double end = 1600;
        var beatmap = new BmsBeatmap { LayoutVariant = BmsLayoutVariant.Bme7K, Rank = 2, LockedLongNoteMode = mode };
        var note = new BmsLongNote { Beatmap = beatmap, Column = 0, StartTime = start, Duration = end - start };
        var output = new BmsRecordingJudgementOutput();
        var engine = new BmsJudgementEngine([note], beatmap.LayoutVariant, 0, output);

        engine.QueueInput(start, 0, true, false);
        engine.ProcessFrame(new BmsFrameContext(start, 1), 0);
        if (reversePressFirst == true)
            engine.QueueInput(end, 0, true, true);
        engine.QueueInput(end, 0, false, false);
        if (reversePressFirst == false)
            engine.QueueInput(end, 0, true, true);
        engine.ProcessFrame(new BmsFrameContext(end, 1), end - start);

        var state = engine.GetColumn(0).GetLongNoteState(note);
        return (state.TailJudged, state.TailResult);
    }
}
