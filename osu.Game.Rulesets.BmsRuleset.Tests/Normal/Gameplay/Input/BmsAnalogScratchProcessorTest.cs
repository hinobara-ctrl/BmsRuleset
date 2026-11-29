using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using osu.Game.Rulesets.BmsRuleset.IO.Input;

namespace osu.Game.Rulesets.BmsRuleset.Tests.Normal.Gameplay.Input;

public class BmsAnalogScratchProcessorTest
{
    [TestCase(256, 144, 0, 1)]
    [TestCase(256, 144, 10, 1)]
    [TestCase(256, 144, 25, 2)]
    [TestCase(256, 144, 50, 3)]
    [TestCase(256, 144, 75, 5)]
    [TestCase(256, 144, 100, 6)]
    [TestCase(288, 288, 50, 6)]
    [TestCase(4096, 220, 50, 5)]
    [TestCase(65536, 65536, 50, 1366)]
    public void ActivatesAtTheFirstRepresentableThreshold(int period, int unitsPerTurn, int percentage, int steps)
    {
        foreach (var sign in new[] { 1, -1 })
        {
            var processor = new BmsAnalogScratchProcessor(period, unitsPerTurn, percentage, BmsAction.Scratch);
            var output = new List<BmsScratchTransition>();
            processor.Reset(0, 0, output);
            processor.Sample(0, 0, output);
            for (var count = 1; count < steps; count++)
                processor.Sample(ns(count), (short)(count * sign), output);

            Assert.That(output, Is.Empty);
            processor.Sample(ns(steps), (short)(steps * sign), output);
            Assert.That(output, Is.EqualTo(new[] { edge(steps, sign > 0 ? BmsAction.Scratch : BmsAction.ScratchReverse, true) }));
        }
    }

    [Test]
    public void PreservesQuantizedSamplesWithoutRoundingEachStep()
    {
        var processor = new BmsAnalogScratchProcessor(65536, 65536, 50, BmsAction.Scratch);
        var output = new List<BmsScratchTransition>();
        // 512 raw units are 2.8125°. Two reports total 5.625°, three total 8.4375°.
        processor.Reset(0, -32768, output);
        processor.Sample(ns(1), -32256, output);
        processor.Sample(ns(2), -31744, output);
        Assert.That(output, Is.Empty);
        processor.Sample(ns(3), -31232, output);
        Assert.That(output, Is.EqualTo(new[] { edge(3, BmsAction.Scratch, true) }));
    }

    [TestCase(10, 2, 1)]
    [TestCase(25, 3, 2)]
    [TestCase(50, 6, 3)]
    [TestCase(75, 9, 5)]
    [TestCase(100, 12, 6)]
    public void ReversalScalesBeforeQuantization(int percentage, int activation, int reversal)
    {
        var processor = new BmsAnalogScratchProcessor(512, 288, percentage, BmsAction.Scratch);
        var output = new List<BmsScratchTransition>();
        processor.Reset(0, 100, output);
        var peak = 100 + activation;
        processor.Sample(ns(5), (short)peak, output);
        processor.Sample(ns(10), (short)(peak - reversal + 1), output);
        Assert.That(output, Is.EqualTo(new[] { edge(5, BmsAction.Scratch, true) }));

        processor.Sample(ns(11), (short)(peak - reversal), output);
        Assert.That(output, Is.EqualTo(new[]
        {
            edge(5, BmsAction.Scratch, true), edge(11, BmsAction.Scratch, false), edge(11, BmsAction.ScratchReverse, true),
        }));
    }

    [TestCase(2)]
    [TestCase(3)]
    public void ReversesAfterAnEffectiveOppositeExcursion(int finalExcursion)
    {
        var processor = create();
        var output = new List<BmsScratchTransition>();
        processor.Reset(0, 100, output);
        processor.Sample(ns(5), 103, output);
        processor.Sample(ns(10), 102, output);
        processor.Sample(ns(11), 103, output);
        processor.Sample(ns(12), 102, output);
        Assert.That(output, Is.EqualTo(new[] { edge(5, BmsAction.Scratch, true) }));

        processor.Sample(ns(13), (short)(103 - finalExcursion), output);
        Assert.That(output, Is.EqualTo(new[]
        {
            edge(5, BmsAction.Scratch, true), edge(13, BmsAction.Scratch, false), edge(13, BmsAction.ScratchReverse, true),
        }));
    }

    [TestCase(255, 0, 255, 256, false, BmsAction.P2Scratch)]
    [TestCase(0, 255, 0, 256, false, BmsAction.P2ScratchReverse)]
    [TestCase(255, 0, 255, 256, true, BmsAction.P2ScratchReverse)]
    [TestCase(2, 0, 2, 3, false, BmsAction.P2Scratch)]
    public void ZeroDeadzoneAcceptsBothWrapDirectionsAndImmediateReversal(
        int first, int second, int third, int period, bool inverted, BmsAction expected)
    {
        var processor = new BmsAnalogScratchProcessor(period, 144, 0, BmsAction.P2Scratch, inverted);
        var output = new List<BmsScratchTransition>();
        processor.Reset(0, (short)first, output);
        processor.Sample(ns(1), (short)first, output);
        processor.Sample(ns(2), (short)second, output);
        processor.Sample(ns(3), (short)third, output);
        var opposite = expected == BmsAction.P2Scratch ? BmsAction.P2ScratchReverse : BmsAction.P2Scratch;
        Assert.That(output, Is.EqualTo(new[] { edge(2, expected, true), edge(3, expected, false), edge(3, opposite, true) }));
    }

    [Test]
    public void SlowRotationAcrossTheWrapKeepsOnePress()
    {
        var processor = create();
        var output = new List<BmsScratchTransition>();
        processor.Reset(0, 253, output);
        for (var step = 1; step <= 10; step++)
        {
            var time = 45 * step;
            processor.Sample(ns(time), (short)((253 + step) % 256), output);
            processor.Advance(ns(time), output);
        }

        processor.Advance(ns(510), output);
        Assert.That(output, Is.EqualTo(new[] { edge(135, BmsAction.Scratch, true), edge(510, BmsAction.Scratch, false) }));
    }

    [Test]
    public void AlternatingSingleStepsNeitherActivateNorExtendAStroke()
    {
        var processor = create();
        var output = new List<BmsScratchTransition>();
        processor.Reset(0, 10, output);
        for (var time = 1; time <= 100; time++)
            processor.Sample(ns(time), (short)(10 + time % 2), output);
        Assert.That(output, Is.Empty);

        processor.Sample(ns(101), 13, output);
        for (var time = 102; time <= 240; time++)
            processor.Sample(ns(time), (short)(12 + time % 2), output);

        Assert.That(output, Is.EqualTo(new[] { edge(101, BmsAction.Scratch, true), edge(161, BmsAction.Scratch, false) }));
    }

    [TestCase(59, false)]
    [TestCase(60, true)]
    [TestCase(61, true)]
    public void IdleDeadlineIsExactEvenWhenObservedLater(int elapsed, bool released)
    {
        var processor = create();
        var output = new List<BmsScratchTransition>();
        processor.Reset(0, 10, output);
        processor.Sample(ns(5), 13, output);
        processor.Advance(ns(5 + elapsed), output);
        var press = edge(5, BmsAction.Scratch, true);
        Assert.That(output, Is.EqualTo(released ? new[] { press, edge(65, BmsAction.Scratch, false) } : new[] { press }));
    }

    [Test]
    public void AllSamplesAtTheDeadlinePrecedeTheTimer()
    {
        var processor = create();
        var output = new List<BmsScratchTransition>();
        processor.Reset(0, 10, output);
        processor.Sample(ns(5), 13, output);
        processor.Sample(ns(65), 13, output);
        processor.Sample(ns(65), 14, output);
        processor.Advance(ns(65), output);
        Assert.That(output, Is.EqualTo(new[] { edge(5, BmsAction.Scratch, true) }));
        processor.Advance(ns(125), output);
        Assert.That(output, Is.EqualTo(new[] { edge(5, BmsAction.Scratch, true), edge(125, BmsAction.Scratch, false) }));
    }

    [TestCase(1)]
    [TestCase(7)]
    [TestCase(16)]
    [TestCase(33)]
    [TestCase(200)]
    public void BatchesPreserveEqualTimestampsFastReversalsAndDeadlinesBetweenSamples(int interval)
    {
        var processor = create();
        var output = new List<BmsScratchTransition>();
        (int Time, short Position)[] samples = [(10, 103), (15, 101), (15, 103), (90, 104), (95, 105), (100, 106)];
        processor.Reset(0, 100, output);
        var next = 0;
        for (var frame = interval; frame < 160 + interval; frame += interval)
        {
            while (next < samples.Length && samples[next].Time <= frame)
            {
                var sample = samples[next++];
                processor.Sample(ns(sample.Time), sample.Position, output);
            }
            processor.Advance(ns(frame), output);
        }

        Assert.That(output, Is.EqualTo(new[]
        {
            edge(10, BmsAction.Scratch, true), edge(15, BmsAction.Scratch, false), edge(15, BmsAction.ScratchReverse, true),
            edge(15, BmsAction.ScratchReverse, false), edge(15, BmsAction.Scratch, true), edge(75, BmsAction.Scratch, false),
            edge(100, BmsAction.Scratch, true), edge(160, BmsAction.Scratch, false),
        }));
    }

    [Test]
    public void HalfPeriodAndReconnectRebaselineOnlyTheAffectedDisk()
    {
        var left = create();
        var right = new BmsAnalogScratchProcessor(256, 144, 50, BmsAction.P2Scratch);
        var output = new List<BmsScratchTransition>();
        left.Reset(0, 0, output);
        right.Reset(0, 0, output);
        left.Sample(ns(5), 3, output);
        right.Sample(ns(5), 3, output);
        left.Sample(ns(10), 131, output);
        left.Sample(ns(15), 3, output);
        left.Sample(ns(20), 4, output);
        left.Sample(ns(25), 6, output);
        Assert.That(output, Is.EqualTo(new[]
        {
            edge(5, BmsAction.Scratch, true), edge(5, BmsAction.P2Scratch, true), edge(10, BmsAction.Scratch, false),
            edge(25, BmsAction.Scratch, true),
        }));

        left.Reset(ns(30), null, output);
        left.Sample(ns(40), 230, output);
        left.Sample(ns(45), 233, output);
        right.Advance(ns(65), output);
        Assert.That(output.Skip(4), Is.EqualTo(new[]
        {
            edge(30, BmsAction.Scratch, false), edge(45, BmsAction.Scratch, true), edge(65, BmsAction.P2Scratch, false),
        }));
    }

    private static BmsAnalogScratchProcessor create() => new(256, 144, 50, BmsAction.Scratch);

    private static ulong ns(int milliseconds) => (ulong)milliseconds * 1_000_000;

    private static BmsScratchTransition edge(int milliseconds, BmsAction action, bool pressed) => new(ns(milliseconds), action, pressed);
}
