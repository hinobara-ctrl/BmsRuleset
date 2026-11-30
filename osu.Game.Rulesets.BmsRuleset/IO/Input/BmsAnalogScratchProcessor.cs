using System;
using System.Collections.Generic;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Configuration;

namespace osu.Game.Rulesets.BmsRuleset.IO.Input;

internal readonly record struct BmsScratchTransition(ulong TimestampNanoseconds, BmsAction Action, bool Pressed);

internal sealed class BmsAnalogScratchProcessor
{
    private const int reference_percentage = 50;
    private const decimal nominal_activation_degrees = 7.5m;
    private const int reversal_divisor = 2;
    private const ulong inactivity_nanoseconds = 60_000_000;

    private readonly int period;
    private readonly int activationUnits;
    private readonly int reversalUnits;
    private readonly BmsAction forward;
    private readonly BmsAction reverse;
    private readonly bool inverted;

    private short? previous;
    private int direction;
    // Signed net travel at rest. While active, this is the excursion back from the furthest point.
    private long displacement;
    private ulong? lastProgress;
    private ulong lastTimestamp;

    internal BmsAnalogScratchProcessor(int period, int unitsPerTurn, decimal deadzonePercentage, BmsAction forward, bool inverted = false)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(period, 2);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(unitsPerTurn);
        ArgumentOutOfRangeException.ThrowIfLessThan(deadzonePercentage, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(deadzonePercentage, 100);

        this.period = period;
        this.forward = forward;
        this.inverted = inverted;
        reverse = BmsKeyBindingConfiguration.ReverseScratchAction(forward)
                  ?? throw new ArgumentException("A forward scratch action is required.", nameof(forward));

        var angularUnits = unitsPerTurn * nominal_activation_degrees * deadzonePercentage / (360 * reference_percentage);
        activationUnits = Math.Max(1, (int)decimal.Ceiling(angularUnits));
        reversalUnits = Math.Max(1, (int)decimal.Ceiling(angularUnits / reversal_divisor));
    }

    internal void Reset(ulong timestamp, short? position, List<BmsScratchTransition> output)
    {
        expire(timestamp, inclusive: false, output);
        clear(timestamp, output);
        previous = position;
    }

    internal void Sample(ulong timestamp, short position, List<BmsScratchTransition> output)
    {
        // Other samples may share this timestamp. Let all of them precede an equal deadline.
        expire(timestamp, inclusive: false, output);

        var old = previous;
        previous = position;
        if (!old.HasValue)
            return;

        if (CircularStep(old.Value, position, period) is not { } delta)
        {
            clear(timestamp, output);
            return;
        }

        if (delta == 0)
            return;

        if (inverted)
            delta = -delta;

        if (direction == 0)
        {
            displacement += delta;
            lastProgress = timestamp;
            if (Math.Abs(displacement) >= activationUnits)
                press(timestamp, Math.Sign(displacement), output);
            return;
        }

        var along = delta * direction;
        displacement -= along;
        if (displacement < 0)
        {
            // Returning to the old extreme after an oscillation does not extend the hold.
            displacement = 0;
            lastProgress = timestamp;
        }
        else if (along < 0 && displacement >= reversalUnits)
        {
            var opposite = -direction;
            clear(timestamp, output);
            press(timestamp, opposite, output);
        }
    }

    internal static int? CircularStep(short previous, short current, int period)
    {
        var delta = (current - previous) % period;
        var twiceMagnitude = Math.Abs(delta) * 2;
        return twiceMagnitude == period ? null : twiceMagnitude > period ? delta - Math.Sign(delta) * period : delta;
    }

    // The caller must feed every sample through this time before advancing the idle deadline.
    internal void Advance(ulong through, List<BmsScratchTransition> output) => expire(through, inclusive: true, output);

    private void expire(ulong timestamp, bool inclusive, List<BmsScratchTransition> output)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(timestamp, lastTimestamp);
        lastTimestamp = timestamp;

        if (lastProgress is not { } progress)
            return;

        var elapsed = timestamp - progress;
        if (elapsed > inactivity_nanoseconds || (inclusive && elapsed == inactivity_nanoseconds))
            clear(progress + inactivity_nanoseconds, output);
    }

    private void press(ulong timestamp, int nextDirection, List<BmsScratchTransition> output)
    {
        direction = nextDirection;
        displacement = 0;
        lastProgress = timestamp;
        output.Add(new(timestamp, direction > 0 ? forward : reverse, true));
    }

    private void clear(ulong timestamp, List<BmsScratchTransition> output)
    {
        if (direction != 0)
            output.Add(new(timestamp, direction > 0 ? forward : reverse, false));

        direction = 0;
        displacement = 0;
        lastProgress = null;
    }
}
