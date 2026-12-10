using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Rulesets.BmsRuleset.BmsParser;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Configuration;

namespace osu.Game.Rulesets.BmsRuleset.IO.Input;

internal readonly record struct BmsControllerDeviceIdentity(string Model, string? Serial = null, string? Path = null,
                                                            int? Axes = null, int? Buttons = null)
{
    internal bool CanIdentify(BmsControllerDevice device) => (this with { Path = null }).MatchPriority(device) >= 0;

    internal int MatchPriority(BmsControllerDevice device)
    {
        if (Model != device.Model || (Axes.HasValue && Axes != device.Axes) || (Buttons.HasValue && Buttons != device.Buttons))
            return -1;

        var samePath = !string.IsNullOrWhiteSpace(Path) && Path == device.Path;
        var knownShape = Axes.HasValue || Buttons.HasValue ? 1 : 0;
        // A known serial survives a port change. The port distinguishes devices with duplicate serials.
        if (!string.IsNullOrWhiteSpace(Serial))
            return Serial == device.Serial ? (samePath ? 6 : 4) + knownShape : -1;

        return string.IsNullOrWhiteSpace(Path) ? knownShape : samePath ? 2 + knownShape : -1;
    }
}

internal readonly record struct BmsControllerButtonBinding(int DeviceSlot, byte Button, BmsAction Action);

internal sealed record BmsControllerProfile(BmsControllerDeviceIdentity[] Devices, BmsControllerButtonBinding[] Buttons)
{
    internal bool IsValidFor(BmsLayoutVariant variant) =>
        BmsKeyBindingConfiguration.AvailableVariants.Contains((int)variant)
        && Devices != null && Buttons != null
        && Devices.All(device => !string.IsNullOrWhiteSpace(device.Model))
        && Buttons.All(binding => binding.DeviceSlot >= 0 && binding.DeviceSlot < Devices.Length && AllowsAction(variant, binding.Action))
        && Buttons.DistinctBy(binding => (binding.DeviceSlot, binding.Button)).Count() == Buttons.Length;

    internal static bool AllowsAction(BmsLayoutVariant variant, BmsAction action) =>
        BmsKeyBindingConfiguration.ActionToColumn(action, variant).HasValue
        || (action is BmsAction.IncreaseScrollSpeed or BmsAction.DecreaseScrollSpeed
            && BmsKeyBindingConfiguration.AvailableVariants.Contains((int)variant));
}

internal sealed class BmsControllerBindings
{
    private readonly BmsLayoutVariant variant;
    private readonly BmsControllerDeviceIdentity[] devices;
    private readonly Dictionary<(int Slot, byte Button), BmsAction> buttons = [];
    private readonly uint?[] assignments;
    private BmsControllerDevice[] inventory = [];

    internal BmsControllerBindings(BmsControllerDeviceIdentity[] devices)
    {
        this.devices = devices;
        assignments = new uint?[devices.Length];
    }

    internal BmsControllerBindings(BmsLayoutVariant variant, BmsControllerProfile profile)
        : this(profile.IsValidFor(variant) ? [.. profile.Devices]
            : throw new ArgumentException("The controller profile does not match the layout.", nameof(profile)))
    {
        this.variant = variant;
        buttons = profile.Buttons.ToDictionary(binding => (binding.DeviceSlot, binding.Button), binding => binding.Action);
    }

    internal BmsControllerProfile GetProfile() => new([.. devices],
        buttons.Select(binding => new BmsControllerButtonBinding(binding.Key.Slot, binding.Key.Button, binding.Value)).ToArray());

    internal uint? GetDevice(int slot) => assignments[slot];

    internal void SetDevices(uint?[] assigned) => assigned.CopyTo(assignments, 0);

    internal void UpdateDevices(BmsControllerDevice[] connected, BmsControllerSlot[] slots, IReadOnlyDictionary<BmsControllerSlot, uint> identified) =>
        UpdateDevices(connected, Enumerable.Range(0, slots.Length).Where(index => identified.ContainsKey(slots[index]))
            .ToDictionary(index => index, index => identified[slots[index]]));

    internal void UpdateDevices(BmsControllerDevice[] connected, IReadOnlyDictionary<int, uint>? identified = null)
    {
        inventory = [.. connected];
        for (var slot = 0; slot < assignments.Length; slot++)
        {
            if (identified?.TryGetValue(slot, out var known) == true && inventory.Any(device => device.Id == known))
                assignments[slot] = known;
            else if (assignments[slot] is { } id && (!inventory.Any(device => device.Id == id) || identified?.Values.Contains(id) == true))
                assignments[slot] = null;
        }

        resolveDevices();
    }

    internal bool NeedsIdentification(int slot) => assignments[slot] == null && getCandidates(slot).Length > 0;

    internal bool TryIdentify(int slot, in BmsControllerEvent press)
    {
        if (assignments[slot] != null || !isPress(press) || press.DeviceId is not { } id || !getCandidates(slot).Contains(id))
            return false;

        var selected = inventory.First(device => device.Id == id);
        if (!string.IsNullOrWhiteSpace(selected.Serial) && inventory.Count(device => device.Model == selected.Model && device.Serial == selected.Serial) == 1)
            devices[slot] = devices[slot] with { Serial = selected.Serial };

        assignments[slot] = id;
        resolveDevices();
        return true;
    }

    internal bool TryRegisterButton(BmsAction action, in BmsControllerEvent press)
    {
        if (!isPress(press) || !BmsControllerProfile.AllowsAction(variant, action))
            return false;

        var slot = getSlot(press.DeviceId);
        if (slot < 0)
            return false;

        buttons[(slot, press.Channel)] = action;
        return true;
    }

    internal (BmsAction Action, bool Pressed)? TranslateButton(in BmsControllerEvent input)
    {
        if (input.Kind != BmsControllerEventKind.Button || input.Value is not (0 or 1))
            return null;

        var slot = getSlot(input.DeviceId);
        return slot >= 0 && buttons.TryGetValue((slot, input.Channel), out var action) ? (action, input.Value == 1) : null;
    }

    private int getSlot(uint? id) => id.HasValue ? Array.IndexOf(assignments, id) : -1;

    private static bool isPress(in BmsControllerEvent input) => input.Kind == BmsControllerEventKind.Button && input.Value == 1;

    private IEnumerable<int> unassignedSlots() => Enumerable.Range(0, assignments.Length).Where(slot => assignments[slot] == null);

    private uint[] getCandidates(int slot)
    {
        var matches = inventory.Select(device => (Device: device, Score: devices[slot].MatchPriority(device)))
            .Where(match => match.Score >= 0 && getSlot(match.Device.Id) < 0
                && !unassignedSlots().Any(other => devices[other].MatchPriority(match.Device) > match.Score))
            .ToArray();

        if (matches.Length == 0)
            return [];

        var best = matches.Max(match => match.Score);
        return matches.Where(match => match.Score == best).Select(match => match.Device.Id).ToArray();
    }

    private void resolveDevices()
    {
        while (true)
        {
            // A candidate must be unique on both sides before it can replace a disconnected instance.
            var pending = unassignedSlots().Select(slot => (Slot: slot, Candidates: getCandidates(slot))).ToArray();
            var certain = pending.Where(match => match.Candidates.Length == 1
                && pending.Count(other => other.Candidates.Contains(match.Candidates[0])) == 1).ToArray();
            if (certain.Length == 0)
                return;

            foreach (var match in certain)
                assignments[match.Slot] = match.Candidates[0];
        }
    }
}
