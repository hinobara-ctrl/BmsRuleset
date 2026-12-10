using System;
using System.Linq;
using System.Collections.Generic;
using osu.Framework.Allocation;
using osu.Framework.Bindables;
using osu.Framework.Input.Bindings;
using osu.Game.Database;
using osu.Game.Input.Bindings;
using osu.Framework.Localisation;
using osu.Game.Overlays.Settings;
using osu.Game.Overlays.Settings.Sections.Input;
using osu.Game.Rulesets.BmsRuleset.BmsParser;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Configuration;
using osu.Game.Rulesets.BmsRuleset.IO.Input;
using osu.Game.Rulesets.BmsRuleset.Localisation;
using osuTK;

namespace osu.Game.Rulesets.BmsRuleset.UI.Settings;

internal sealed partial class BmsControllerVariantSettings(
    BmsLayoutVariant variant, BmsControllerSettingsIntegration.BindingGroup group) : BmsControllerSettingsSection
{
    [Resolved(CanBeNull = true)]
    private RealmAccess? realm { get; set; }

    protected override LocalisableString Header => new BmsRuleset().GetVariantName((int)variant);
    private static readonly BmsControllerSlot automatic = new(Guid.Empty, new Guid("00000000-0000-0000-0000-000000000001"));
    private bool doublePlay => BmsControllerSetup.IsDoublePlay(variant);
    private readonly BindableBool enabled = new();
    private BmsAction? assigning;

    protected override void LoadComplete()
    {
        FlowContent.Spacing = new Vector2(0, 3);
        base.LoadComplete();
        group.Collapsed += Stop;
        group.Expanded += Render;
        Config?.BindWith(BmsRulesetSetting.ControllerSupportEnabled, enabled);
        enabled.ValueChanged += change =>
        {
            if (!change.NewValue)
                Stop();
            Scheduler.AddOnce(Render);
        };
    }

    protected override void Dispose(bool isDisposing)
    {
        if (isDisposing)
        {
            group.Collapsed -= Stop;
            group.Expanded -= Render;
            enabled.UnbindAll();
        }
        base.Dispose(isDisposing);
    }

    protected override void Render()
    {
        ClearControls();
        var profiles = Config.GetControllerProfiles();
        if (profiles == null)
        {
            Status.Text = BmsStrings.ControllerUnavailable;
            Add(Status);
            return;
        }

        var chosen = selectedSetup(profiles);
        var inventory = Config.Get<bool>(BmsRulesetSetting.ControllerSupportEnabled) ? BmsControllerCapture.ConnectedDevices(Host.Window) : [];
        var slots = profiles.GetSlots();
        var registry = profiles.CreateRegistry(slots);
        registry.UpdateDevices(inventory, slots, Config.IdentifiedControllers);
        var unknown = inventory.Where(pad => !Enumerable.Range(0, slots.Length).Any(i => registry.GetDevice(i) == pad.Id))
                               .ToDictionary(pad => new BmsControllerSlot(Guid.Empty, Guid.NewGuid()));
        var choices = slots.Concat(unknown.Keys).Prepend(default);
        var initial = profiles.Selected.ContainsKey(variant) ? default : automatic;
        if (initial == automatic)
            choices = choices.Prepend(automatic);
        AddChoices(doublePlay ? BmsStrings.ControllerPlayer(1) : BmsStrings.ControllerProfile, choices,
            chosen?.DeviceForPlayer(1) ?? initial, profileName, slot => select(slot, 1, unknown));
        if (doublePlay)
            AddChoices(BmsStrings.ControllerPlayer(2), choices, chosen?.DeviceForPlayer(2) ?? initial, profileName, slot => select(slot, 2, unknown));

        LocalisableString profileName(BmsControllerSlot slot) => slot == automatic ? BmsStrings.ControllerAutomatic
            : slot == default ? BmsStrings.ControllerUnassigned
            : unknown.TryGetValue(slot, out var pad) ? BmsStrings.ControllerConnectionName(pad.Name is { } name ? (LocalisableString)name : BmsStrings.ControllerUnnamed,
                Array.IndexOf(inventory, pad) + 1) : ProfileName(profiles, slot);

        if (chosen != null && chosen.Devices.Length > 0)
        {
            var actions = BmsKeyBindingConfiguration.GetDefaultKeyBindings((int)variant).Select(binding => (BmsAction)binding.Action).Distinct();
            foreach (var action in actions.Where(chosen.AllowsAction))
            {
                var disk = scratchFor(profiles, chosen, action)?.Disk;
                var buttons = chosen.Buttons.Where(binding => binding.Action == action).Select(binding => BmsStrings.ControllerButton(binding.Button + 1)).ToArray();
                var mappedAxis = disk is { Kind: BmsControllerScratchKind.Analog } && chosen.Scratch.Any(binding => binding.Action == forward(action))
                    ? disk.Axis : null;
                var label = mappedAxis is { } axis ? BmsStrings.ControllerAxis(axis + 1)
                    : buttons.Length > 0 ? buttons.Aggregate(BmsStrings.ControllerButtonJoin) : BmsStrings.ControllerUnassigned;
                var assigned = buttons.Length > 0 || mappedAxis.HasValue;
                var pending = Capture != null && assigning == action;
                var row = new BmsControllerBindingRow(action, label, pending, mappedAxis.HasValue,
                    disk is { Kind: BmsControllerScratchKind.Analog, Axis: not null } ? BmsStrings.ControllerAnalogSharedBinding : default,
                    pending ? Stop : () => assign(profiles, chosen, action), assigned ? () =>
                    {
                        Stop();
                        update(chosen.Id, setup => setup with
                        {
                            Buttons = setup.Buttons.Where(binding => binding.Action != action).ToArray(),
                            Scratch = setup.Scratch.Where(binding => binding.Action != forward(action)).ToArray(),
                        });
                    } : null);
                row.Assign.Enabled.BindTo(enabled);
                Add(row);
            }
            Add(new ResetButton
            {
                Action = () =>
                {
                    Stop();
                    SaveProfiles(current => current.Setups.Any(setup => setup.Id == chosen.Id) ? current.ResetBindings(chosen.Id) : null);
                },
            });
        }

        if (Capture != null)
            AddButton(BmsStrings.ControllerCancel, Stop);
        Add(Status);
    }

    private BmsControllerSetup? selectedSetup(BmsControllerProfiles profiles) =>
        profiles.Setups.FirstOrDefault(setup => setup.Id == profiles.Selected.GetValueOrDefault(variant));

    private void select(BmsControllerSlot slot, int player, Dictionary<BmsControllerSlot, BmsControllerDevice> unknown, bool confirmed = false)
    {
        Stop();
        if (!confirmed && unknown.TryGetValue(slot, out var duplicate)
            && unknown.Values.Count(pad => BmsControllerProfiles.Indistinguishable(duplicate, pad)) > 1)
        {
            if (Start(input =>
                {
                    if (input.Kind == BmsControllerEventKind.Button && input.Value != 0 && input.DeviceId == duplicate.Id)
                        select(slot, player, unknown, confirmed: true);
                    else if (input.Kind == BmsControllerEventKind.Disconnected && input.DeviceId == duplicate.Id)
                        Stop();
                }))
            {
                Status.Text = BmsStrings.ControllerPressButton;
                Scheduler.AddOnce(Render);
            }
            return;
        }

        var ambiguous = false;
        var registered = default(BmsControllerSlot);
        var saved = SaveProfiles(profiles =>
        {
            if (unknown.TryGetValue(slot, out var pad))
            {
                var inventory = BmsControllerCapture.ConnectedDevices(Host.Window);
                if (!inventory.Contains(pad))
                    return null;
                registered = profiles.Register(pad, inventory, Config.IdentifiedControllers, confirmed);
                if (registered == default)
                {
                    ambiguous = true;
                    return null;
                }
            }
            var choice = registered == default ? slot : registered;
            var previous = selectedSetup(profiles);
            var first = player == 1 ? choice : previous?.DeviceForPlayer(1) ?? default;
            var second = !doublePlay ? default : player == 2 ? choice : previous?.DeviceForPlayer(2) ?? default;
            var slots = new[] { first, second }.Where(device => device != default).Distinct().ToArray();
            if (slots.Length == 0)
            {
                profiles.Selected[variant] = Guid.Empty;
                return profiles;
            }

            if (slots.Select(device => device.ControllerId).Distinct().Count() != slots.Length)
                return null;

            int? singlePlayer = doublePlay && (first == default || second == default) ? first == default ? 2 : 1 : null;
            var setup = profiles.Setups.FirstOrDefault(candidate => candidate.Variant == variant && candidate.Player == singlePlayer
                && candidate.Devices.SequenceEqual(slots));
            if (setup == null)
            {
                setup = new(Guid.NewGuid(), variant, slots, [], [], singlePlayer);
                if (previous != null)
                    setup = retainBindings(previous, setup);
                profiles = profiles with { Setups = [.. profiles.Setups, setup] };
            }
            profiles.Selected[variant] = setup.Id;
            return profiles;
        });
        if (saved && registered != default && unknown.TryGetValue(slot, out var source))
            Config.IdentifiedControllers[registered] = source.Id;
        if (ambiguous)
            Status.Text = BmsStrings.ControllerNeedsIdentification;
    }

    private static BmsControllerSetup retainBindings(BmsControllerSetup previous, BmsControllerSetup next)
    {
        int deviceSlot(int originalSlot, BmsAction action)
        {
            var device = previous.Devices[originalSlot];
            return next.PlayerFor(action) is { } side && next.DeviceForPlayer(side) != device
                ? -1 : Array.IndexOf(next.Devices, device);
        }

        return next with
        {
            Buttons = previous.Buttons.Select(binding => binding with { DeviceSlot = deviceSlot(binding.DeviceSlot, binding.Action) })
                              .Where(binding => binding.DeviceSlot >= 0).ToArray(),
            Scratch = previous.Scratch.Select(binding => binding with { DeviceSlot = deviceSlot(binding.DeviceSlot, binding.Action) })
                              .Where(binding => binding.DeviceSlot >= 0).ToArray(),
        };
    }

    private int slotFor(BmsControllerSetup setup, BmsAction action) =>
        setup.Devices.Length == 2 && setup.PlayerFor(action) == 2 ? 1 : 0;

    private static BmsAction forward(BmsAction action) => action switch
    {
        BmsAction.ScratchReverse => BmsAction.Scratch,
        BmsAction.P2ScratchReverse => BmsAction.P2Scratch,
        _ => action,
    };

    private (int Index, BmsControllerDisk? Disk)? scratchFor(BmsControllerProfiles profiles, BmsControllerSetup setup, BmsAction action)
    {
        if (BmsKeyBindingConfiguration.ReverseScratchAction(forward(action)) == null)
            return null;
        var disks = profiles.GetFirmware(setup.Devices[slotFor(setup, action)]).Disks;
        var existing = Array.FindIndex(setup.Scratch, binding => binding.Action == forward(action));
        var index = existing >= 0 ? setup.Scratch[existing].Disk
            : setup.Devices.Length == 1 && forward(action) == BmsAction.P2Scratch
                && (setup.Player == null || (disks.Length > 1 && disks[1].Kind != BmsControllerScratchKind.None)) ? 1 : 0;
        return (index, disks.ElementAtOrDefault(index));
    }

    private void assign(BmsControllerProfiles profiles, BmsControllerSetup setup, BmsAction action)
    {
        Stop();
        if (!Config.Get<bool>(BmsRulesetSetting.ControllerSupportEnabled))
        {
            Status.Text = BmsStrings.ControllerUnavailable;
            return;
        }

        var slot = slotFor(setup, action);
        if (scratchFor(profiles, setup, action) is { } scratch && scratch.Disk?.Kind != BmsControllerScratchKind.Digital)
        {
            if (scratch.Disk is not { Kind: BmsControllerScratchKind.Analog } disk)
            {
                Status.Text = BmsStrings.ControllerChooseScratchType;
                return;
            }
            if (disk.Axis is not { } axis)
            {
                Status.Text = BmsStrings.ControllerChooseScratchAxis;
                return;
            }

            var conflict = false;
            if (disk.CanPlay && Start(static _ => { }))
            {
                if (Connected(profiles, setup.Devices[slot]) is { } device)
                    conflict = hasConventionalConflict(Capture!.InspectAxisKeys(device, axis));
                Stop();
            }

            if (update(setup.Id, current => current with { Scratch = [.. current.Scratch.Where(binding => binding.Action != forward(action)
                 && (binding.DeviceSlot != slot || binding.Disk != scratch.Index)), new(slot, scratch.Index, forward(action))] }))
            {
                Config.ControllerTrace?.Record($"scratch assignment action={action} axis={axis} ready={disk.CanPlay} conflict={conflict}");
                Status.Text = !disk.CanPlay ? BmsStrings.ControllerScratchNeedsCalibration
                    : conflict ? BmsStrings.ControllerConventionalConflict : BmsStrings.ControllerAssigned;
            }
            return;
        }

        uint? targetDevice = null;
        if (!Start(input =>
        {
            if (input.Kind == BmsControllerEventKind.Disconnected && targetDevice.HasValue && input.DeviceId == targetDevice)
            {
                Stop();
                Status.Text = BmsStrings.ControllerDisconnected;
                return;
            }
            if (!input.Isolated || input.Value == 0)
                return;
            var keys = Capture!.GetAssignmentKeys(input.Channel);
            var conventionalConflict = hasConventionalConflict(keys);
            Stop();
            var saved = conventionalConflict ? BmsStrings.ControllerConventionalConflict : BmsStrings.ControllerAssigned;
            if (setup.Buttons.Any(binding => binding.DeviceSlot == slot && binding.Button == input.Channel && binding.Action != action))
            {
                Config.ControllerTrace?.Record($"button assignment rejected: conflict action={action} instance={input.DeviceId} control={input.Channel}");
                Status.Text = BmsStrings.ControllerConflict;
                return;
            }

            if (update(setup.Id, current => current with { Buttons = [.. current.Buttons.Where(binding =>
                binding.DeviceSlot != slot || binding.Button != input.Channel), new(slot, input.Channel, action)] }))
            {
                Config.ControllerTrace?.Record($"button assigned action={action} instance={input.DeviceId} control={input.Channel} conventional-conflict={conventionalConflict}");
                Status.Text = saved;
            }
        }))
            return;

        targetDevice = Connected(profiles, setup.Devices[slot]);
        Config.ControllerTrace?.Record($"button assignment requested action={action} instance={targetDevice}");
        if (targetDevice is not { } id || !Capture!.TryBeginAssignment(id))
        {
            Stop();
            Status.Text = BmsStrings.ControllerUnavailable;
        }
        else
        {
            assigning = action;
            Status.Text = BmsStrings.ControllerPressButton;
            Scheduler.AddOnce(Render);
        }
    }

    private bool hasConventionalConflict(InputKey[] keys) => keys.Length > 0 && realm?.Run(store => store.All<RealmKeyBinding>()
        .Where(binding => binding.RulesetName == null || (binding.RulesetName == Constant.SHORT_NAME && binding.Variant == (int)variant))
        .AsEnumerable().Any(binding => binding.KeyCombination.Keys.Any(keys.Contains))) == true;

    private bool update(Guid id, Func<BmsControllerSetup, BmsControllerSetup> edit) => SaveProfiles(profiles =>
        profiles.Setups.Any(setup => setup.Id == id)
            ? profiles with { Setups = profiles.Setups.Select(setup => setup.Id == id ? edit(setup) : setup).ToArray() }
            : null);
}
