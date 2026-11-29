using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Rulesets.BmsRuleset.BmsParser;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Configuration;

namespace osu.Game.Rulesets.BmsRuleset.IO.Input;

internal sealed class BmsControllerGameplay(BmsControllerCapture capture, BmsControllerProfiles profiles,
                                           BmsLayoutVariant variant, BmsInputManager input) : IDisposable
{
    private readonly BmsControllerSetup[] setups = profiles.Setups.Where(setup => setup.Variant == variant).ToArray();
    private readonly BmsControllerSlot[] modes = profiles.Controllers
        .SelectMany(controller => controller.Value.Firmware.Keys.Select(mode => new BmsControllerSlot(controller.Key, mode))).ToArray();
    private BmsControllerBindings? registry;
    private BmsControllerSetup? setup;
    private BmsControllerBindings? bindings;

    private readonly Dictionary<(uint Device, int Source), BmsAction> held = [];
    private readonly List<Axis> axes = [];
    private readonly List<BmsControllerEvent> batch = [];
    private readonly List<BmsScratchTransition> scratch = [];
    private readonly List<(Axis Axis, BmsScratchTransition Edge)> deadlines = [];
    private long dropped;
    private ulong lastTimestamp;
    private double frameTime;
    private double rate;
    private ulong frameTicks;

    internal bool Holds(BmsAction action) => held.ContainsValue(action);

    internal bool Update(double time, double clockRate, Dictionary<BmsControllerSlot, uint> identified)
    {
        frameTime = time;
        rate = clockRate;
        var dispatch = capture.ReadDispatch(batch, out var losses);
        frameTicks = capture.GetMonotonicTimeNanoseconds();
        if (capture.IsFaulted)
            return false;

        if (registry == null || losses != dropped)
        {
            if (registry != null)
            {
                release(null);
                axes.Clear();
                batch.Clear();
            }

            dropped = losses;
            refreshDevices(identified);
        }

        foreach (var raw in batch)
        {
            if (!capture.TryGetTimestamp(raw, dispatch, out var timestamp))
            {
                release(raw.DeviceId);
                axes.RemoveAll(axis => raw.DeviceId == null || axis.Device == raw.DeviceId);
                refreshDevices(identified);
                continue;
            }

            if (timestamp < lastTimestamp && raw.Kind == BmsControllerEventKind.Axis && raw.DeviceId is { } lateDevice)
            {
                // A late sample cannot undo a deadline already emitted by this axis.
                edge(lateDevice, raw.Channel + 256, lastTimestamp, default, false);
                axes.RemoveAll(axis => axis.Device == lateDevice && axis.Channel == raw.Channel);
                refreshDevices(identified);
                continue;
            }

            if (timestamp > lastTimestamp)
            {
                expire(timestamp - 1);
                lastTimestamp = timestamp;
            }

            if (raw.Kind is BmsControllerEventKind.Disconnected or BmsControllerEventKind.Connected)
            {
                if (raw.Kind == BmsControllerEventKind.Disconnected)
                {
                    release(raw.DeviceId, timestamp);
                    axes.RemoveAll(axis => axis.Device == raw.DeviceId);
                }

                refreshDevices(identified);
            }
            else if (raw.DeviceId is { } device)
            {
                if (bindings?.TranslateButton(raw) is { } button)
                    edge(device, raw.Channel, timestamp, button.Action, button.Pressed);
                else
                    processAxis(device, raw, timestamp);
            }
        }

        batch.Clear();
        var through = capture.ClosedThrough(dispatch);
        if (through >= lastTimestamp)
        {
            expire(through);
            lastTimestamp = through;
        }

        return true;
    }

    private void refreshDevices(Dictionary<BmsControllerSlot, uint> identified)
    {
        registry ??= new BmsControllerBindings(variant, new(modes.Select(mode => profiles.GetFirmware(mode).Identity).ToArray(), []));
        var devices = capture.SnapshotDevices();
        foreach (var mode in identified.Keys.Where(mode => devices.All(device => device.Id != identified[mode])).ToArray())
            identified.Remove(mode);
        registry.UpdateDevices(devices, Enumerable.Range(0, modes.Length).Where(index => identified.ContainsKey(modes[index]))
            .ToDictionary(index => index, index => identified[modes[index]]));

        uint? deviceFor(BmsControllerSlot slot) => registry.GetDevice(Array.IndexOf(modes, slot));
        bool complete(BmsControllerSetup candidate) => candidate.Devices.Length > 0 && candidate.Devices.All(slot => deviceFor(slot).HasValue);

        var preferred = setups.FirstOrDefault(candidate => candidate.Id == profiles.Selected.GetValueOrDefault(variant));
        var available = setups.Where(complete).Take(2).ToArray();
        var selected = preferred != null && complete(preferred) ? preferred
            : available.Length == 1 ? available[0] : setup ?? preferred;
        if (selected != setup)
        {
            release(null);
            axes.Clear();
            setup = selected;
            bindings = setup != null ? new BmsControllerBindings(variant, profiles.GetBindings(setup)) : null;
        }
        if (setup == null)
            return;

        var assigned = setup.Devices.Select(deviceFor).ToArray();
        foreach (var device in held.Keys.Select(key => key.Device).Distinct().Where(id => !assigned.Contains(id)).ToArray())
            release(device);
        bindings!.SetDevices(assigned);
        axes.RemoveAll(axis => !assigned.Contains(axis.Device));

        foreach (var entry in setup.Scratch)
        {
            var disk = profiles.GetFirmware(setup.Devices[entry.DeviceSlot]).Disks[entry.Disk];
            if (assigned[entry.DeviceSlot] is not { } device || !disk.IsCalibrated || disk.Axis is not { } channel
                || axes.Any(axis => axis.Device == device && axis.Channel == channel))
                continue;

            if (capture.TryRequestAxisBaseline(device, channel))
                axes.Add(new Axis(device, channel, new BmsAnalogScratchProcessor(disk.Period!.Value, disk.UnitsPerTurn!.Value,
                    disk.Deadzone, entry.Action, disk.Inverted)));
        }
    }

    private void processAxis(uint device, in BmsControllerEvent raw, ulong timestamp)
    {
        foreach (var axis in axes)
        {
            if (axis.Device != device || axis.Channel != raw.Channel)
                continue;
            if (raw.Kind is BmsControllerEventKind.AxisBaseline or BmsControllerEventKind.AxisBaselineMissing)
            {
                axis.Processor.Reset(timestamp, raw.Kind == BmsControllerEventKind.AxisBaseline ? raw.Value : null, scratch);
                axis.Armed = true;
            }
            else if (raw.Kind == BmsControllerEventKind.Axis && axis.Armed)
                axis.Processor.Sample(timestamp, raw.Value, scratch);

            foreach (var motion in scratch)
                edge(device, axis.Channel + 256, motion.TimestampNanoseconds, motion.Action, motion.Pressed);
            scratch.Clear();
        }
    }

    private void expire(ulong through)
    {
        foreach (var axis in axes)
        {
            if (!axis.Armed)
                continue;
            axis.Processor.Advance(through, scratch);
            foreach (var motion in scratch)
                deadlines.Add((axis, motion));
            scratch.Clear();
        }

        // Each disk emits at most one expiry. Keep equal deadlines in disk assignment order.
        if (deadlines.Count == 2 && deadlines[0].Edge.TimestampNanoseconds > deadlines[1].Edge.TimestampNanoseconds)
            (deadlines[0], deadlines[1]) = (deadlines[1], deadlines[0]);
        foreach (var (axis, motion) in deadlines)
            edge(axis.Device, axis.Channel + 256, motion.TimestampNanoseconds, motion.Action, motion.Pressed);
        deadlines.Clear();
    }

    private void edge(uint device, int source, ulong timestamp, BmsAction action, bool pressed)
    {
        if (pressed)
        {
            if (!input.AllowsControllerAction(action))
                return;

            var alreadyHeld = Holds(action);
            if (!held.TryAdd((device, source), action) || alreadyHeld)
                return;
        }
        else if (!held.Remove((device, source), out action) || Holds(action))
            return;

        var converted = frameTime - (double)(frameTicks - Math.Min(frameTicks, timestamp)) / 1_000_000 * rate;
        input.DispatchControllerAction(timestamp, converted, action, pressed);
    }

    private void release(uint? device, ulong? timestamp = null)
    {
        foreach (var source in held.Keys.Where(source => device == null || source.Device == device).ToArray())
            edge(source.Device, source.Source, timestamp ?? frameTicks, default, false);
    }

    public void Dispose()
    {
        try { release(null); }
        finally { capture.Dispose(); }
    }

    private sealed record Axis(uint Device, byte Channel, BmsAnalogScratchProcessor Processor)
    {
        internal bool Armed { get; set; }
    }
}
