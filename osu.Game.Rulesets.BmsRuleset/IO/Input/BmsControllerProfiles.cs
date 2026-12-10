using System;
using System.Collections.Generic;
using System.Linq;
using osu.Game.Rulesets.BmsRuleset.BmsParser;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Configuration;

namespace osu.Game.Rulesets.BmsRuleset.IO.Input;

internal enum BmsControllerScratchKind
{
    None,
    Digital,
    Analog,
}

internal sealed record BmsControllerDisk(BmsControllerScratchKind Kind, byte? Axis = null, int? Period = null,
                                        int? UnitsPerTurn = null, decimal Deadzone = 50, bool Inverted = false, bool AssumeNominalPeriod = false)
{
    internal const int NominalSdlPeriod = 65536;
    internal int? EffectivePeriod => Period ?? (AssumeNominalPeriod ? NominalSdlPeriod : null);
    internal bool CanPlay => Kind == BmsControllerScratchKind.Analog && Axis.HasValue && EffectivePeriod >= 2;
    internal bool IsCalibrated => Kind == BmsControllerScratchKind.Analog && Axis.HasValue && Period >= 2 && UnitsPerTurn > 0;

    internal bool IsValid => Enum.IsDefined(Kind) && Deadzone is >= 0 and <= 100
                             && (Period == null || Period is >= 2 and <= NominalSdlPeriod) && (UnitsPerTurn == null || UnitsPerTurn > 0);
}

internal sealed record BmsControllerFirmware(BmsControllerDeviceIdentity Identity, BmsControllerDisk[] Disks);
internal sealed record BmsPhysicalController(string? Name, Dictionary<Guid, BmsControllerFirmware> Firmware, bool? Pms = null);
internal readonly record struct BmsControllerSlot(Guid ControllerId, Guid FirmwareId);
internal readonly record struct BmsControllerScratchBinding(int DeviceSlot, int Disk, BmsAction Action);
internal sealed record BmsControllerSetup(Guid Id, BmsLayoutVariant Variant, BmsControllerSlot[] Devices,
                                         BmsControllerButtonBinding[] Buttons, BmsControllerScratchBinding[] Scratch, int? Player = null)
{
    internal static bool IsDoublePlay(BmsLayoutVariant variant) =>
        variant is BmsLayoutVariant.Bms5KDouble or BmsLayoutVariant.Bme7KDouble or BmsLayoutVariant.Pms9KDouble;

    internal BmsControllerSlot DeviceForPlayer(int player) => Devices.Length == 0 || (Player.HasValue && Player != player)
        ? default : Devices[player == 2 ? Devices.Length - 1 : 0];

    internal int? PlayerFor(BmsAction action) =>
        IsDoublePlay(Variant) && BmsKeyBindingConfiguration.ActionToColumn(action, Variant) is { } column
            ? column < BmsLayout.GetTotalColumns(Variant) / 2 ? 1 : 2
            : null;

    internal bool AllowsAction(BmsAction action) => !Player.HasValue || PlayerFor(action) is not { } side || side == Player;
}

internal sealed record BmsControllerProfiles(Dictionary<Guid, BmsPhysicalController> Controllers, BmsControllerSetup[] Setups,
                                             Dictionary<BmsLayoutVariant, Guid> Selected)
{
    internal BmsControllerFirmware GetFirmware(BmsControllerSlot slot) => Controllers[slot.ControllerId].Firmware[slot.FirmwareId];

    internal BmsControllerSlot[] GetSlots() => Controllers
        .SelectMany(controller => controller.Value.Firmware.Keys.Select(mode => new BmsControllerSlot(controller.Key, mode))).ToArray();

    internal BmsControllerBindings CreateRegistry(BmsControllerSlot[] slots) => new(slots.Select(slot => GetFirmware(slot).Identity).ToArray());

    internal BmsControllerProfile GetBindings(BmsControllerSetup setup) =>
        new(setup.Devices.Select(slot => GetFirmware(slot).Identity).ToArray(), setup.Buttons);

    // The absent key keeps automatic recovery for legacy profiles.
    internal bool IsExplicitlyUnassigned(BmsLayoutVariant variant) =>
        Selected.TryGetValue(variant, out var selected) && selected == Guid.Empty;

    internal BmsControllerProfiles ResetBindings(Guid setupId) =>
        this with { Setups = Setups.Select(setup => setup.Id == setupId ? setup with { Buttons = [], Scratch = [] } : setup).ToArray() };

    internal BmsControllerSlot Register(BmsControllerDevice device, BmsControllerDevice[] inventory,
                                        IReadOnlyDictionary<BmsControllerSlot, uint> identified, bool confirmed = false)
    {
        var slots = GetSlots();
        var registry = CreateRegistry(slots);
        registry.UpdateDevices(inventory, slots, identified);
        for (var i = 0; i < slots.Length; i++)
            if (registry.GetDevice(i) == device.Id)
                return slots[i];

        if (Enumerable.Range(0, slots.Length).Any(i => registry.GetDevice(i) == null && GetFirmware(slots[i]).Identity.CanIdentify(device))
            || (!confirmed && inventory.Count(other => Indistinguishable(device, other)) > 1))
            return default;

        var result = new BmsControllerSlot(Guid.NewGuid(), Guid.NewGuid());
        Controllers.Add(result.ControllerId, new(device.Name, new() { [result.FirmwareId] = new(
            new(device.Model, device.Serial, device.Path, device.Axes, device.Buttons), []) }));
        return result;
    }

    internal static bool Indistinguishable(BmsControllerDevice first, BmsControllerDevice second) =>
        first.Model == second.Model && first.Serial == second.Serial && first.Path == second.Path
        && first.Axes == second.Axes && first.Buttons == second.Buttons;

    internal BmsControllerProfiles Forget(Guid controller)
    {
        Controllers.Remove(controller);
        var removed = Setups.Where(setup => setup.Devices.Any(slot => slot.ControllerId == controller)).Select(setup => setup.Id).ToHashSet();
        foreach (var variant in Selected.Where(selection => removed.Contains(selection.Value)).Select(selection => selection.Key).ToArray())
            Selected[variant] = Guid.Empty;
        return this with { Setups = Setups.Where(setup => !removed.Contains(setup.Id)).ToArray() };
    }

    internal bool IsValid() => Controllers != null && Setups != null && Selected != null
        && Controllers.All(entry => entry.Key != Guid.Empty && entry.Value?.Firmware is { Count: > 0 } firmware
            && firmware.All(mode => mode.Key != Guid.Empty && mode.Value?.Disks is { } disks && !string.IsNullOrWhiteSpace(mode.Value.Identity.Model)
                && disks.All(disk => disk?.IsValid == true)
                && disks.Where(disk => disk.Kind == BmsControllerScratchKind.Analog && disk.Axis.HasValue).Select(disk => disk.Axis).Distinct().Count()
                    == disks.Count(disk => disk.Kind == BmsControllerScratchKind.Analog && disk.Axis.HasValue)))
        && Setups.All(setup => setup != null && setup.Id != Guid.Empty && setup.Devices != null && setup.Scratch != null
            && (setup.Player == null || (setup.Player is 1 or 2 && BmsControllerSetup.IsDoublePlay(setup.Variant) && setup.Devices.Length == 1))
            && setup.Devices.Select(slot => slot.ControllerId).Distinct().Count() == setup.Devices.Length
            && setup.Devices.All(slot => Controllers.TryGetValue(slot.ControllerId, out var controller) && controller.Firmware.ContainsKey(slot.FirmwareId))
            && GetBindings(setup).IsValidFor(setup.Variant)
            && setup.Buttons.All(binding => setup.AllowsAction(binding.Action))
            && setup.Scratch.All(binding => isValidScratch(setup, binding))
            && setup.Scratch.DistinctBy(binding => (binding.DeviceSlot, binding.Disk)).Count() == setup.Scratch.Length
            && setup.Scratch.DistinctBy(binding => binding.Action).Count() == setup.Scratch.Length)
        && Setups.DistinctBy(setup => setup.Id).Count() == Setups.Length
        && Selected.All(selection => selection.Value == Guid.Empty
            ? BmsKeyBindingConfiguration.AvailableVariants.Contains((int)selection.Key)
            : Setups.Any(setup => setup.Variant == selection.Key && setup.Id == selection.Value));

    private bool isValidScratch(BmsControllerSetup setup, BmsControllerScratchBinding binding) =>
        binding.DeviceSlot >= 0 && binding.DeviceSlot < setup.Devices.Length && binding.Disk >= 0
        && GetFirmware(setup.Devices[binding.DeviceSlot]).Disks is { } disks && binding.Disk < disks.Length
        && disks[binding.Disk].Kind == BmsControllerScratchKind.Analog
        && setup.AllowsAction(binding.Action)
        && BmsKeyBindingConfiguration.ReverseScratchAction(binding.Action).HasValue
        && BmsKeyBindingConfiguration.ActionToColumn(binding.Action, setup.Variant).HasValue;

    internal static BmsControllerProfiles FromLegacy(Dictionary<BmsLayoutVariant, BmsControllerProfile> legacy)
    {
        var controllers = new Dictionary<Guid, BmsPhysicalController>();
        var setups = new List<BmsControllerSetup>();
        var selected = new Dictionary<BmsLayoutVariant, Guid>();
        var shared = new Dictionary<BmsControllerDeviceIdentity, BmsControllerSlot>();
        var ambiguous = legacy.Values.SelectMany(profile => profile.Devices.GroupBy(identity => identity)
                              .Where(group => group.Count() > 1).Select(group => group.Key)).ToHashSet();
        foreach (var (variant, profile) in legacy)
        {
            var devices = new BmsControllerSlot[profile.Devices.Length];
            for (var i = 0; i < devices.Length; i++)
            {
                var identity = profile.Devices[i];
                // A model-only match cannot establish that two old variant slots described the same unit.
                var canShare = !(string.IsNullOrWhiteSpace(identity.Serial) && string.IsNullOrWhiteSpace(identity.Path)) && !ambiguous.Contains(identity);
                if (canShare && shared.TryGetValue(identity, out devices[i]))
                    continue;

                var slot = devices[i] = new BmsControllerSlot(Guid.NewGuid(), Guid.NewGuid());
                controllers.Add(slot.ControllerId, new BmsPhysicalController(null, new() { [slot.FirmwareId] = new(identity, []) }));
                if (canShare)
                    shared.Add(identity, slot);
            }

            var id = Guid.NewGuid();
            setups.Add(new BmsControllerSetup(id, variant, devices, profile.Buttons, []));
            selected.Add(variant, id);
        }

        return new BmsControllerProfiles(controllers, [.. setups], selected);
    }
}
