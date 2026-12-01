using System;
using System.Linq;
using System.Collections.Generic;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Input.Bindings;
using osu.Game.Database;
using osu.Game.Input.Bindings;
using osu.Framework.Localisation;
using osu.Game.Overlays;
using osu.Game.Overlays.Settings;
using osu.Game.Overlays.Settings.Sections.Input;
using osu.Game.Rulesets.BmsRuleset.BmsParser;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Configuration;
using osu.Game.Rulesets.BmsRuleset.IO.Input;
using osu.Game.Rulesets.BmsRuleset.Localisation;

namespace osu.Game.Rulesets.BmsRuleset.UI.Settings;

internal sealed partial class BmsControllerVariantSettings(
    BmsLayoutVariant variant, BmsControllerSettingsIntegration.BindingGroup group) : BmsControllerSettingsSection
{
    [Resolved(CanBeNull = true)]
    private RealmAccess? realm { get; set; }

    protected override LocalisableString Header => new BmsRuleset().GetVariantName((int)variant);
    private static readonly BmsControllerSlot automatic = new(Guid.Empty, new Guid("00000000-0000-0000-0000-000000000001"));
    private bool doublePlay => BmsControllerSetup.IsDoublePlay(variant);

    protected override void LoadComplete()
    {
        base.LoadComplete();
        group.Collapsed += Stop;
    }

    protected override void Dispose(bool isDisposing)
    {
        if (isDisposing)
            group.Collapsed -= Stop;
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
        var choices = profiles.GetSlots().Prepend(default);
        var initial = profiles.Selected.ContainsKey(variant) ? default : automatic;
        if (initial == automatic)
            choices = choices.Prepend(automatic);
        AddChoices(doublePlay ? BmsStrings.ControllerPlayer(1) : BmsStrings.ControllerProfile, choices,
            chosen?.DeviceForPlayer(1) ?? initial, profileName, slot => select(slot, 1));
        if (doublePlay)
            AddChoices(BmsStrings.ControllerPlayer(2), choices, chosen?.DeviceForPlayer(2) ?? initial, profileName, slot => select(slot, 2));

        LocalisableString profileName(BmsControllerSlot slot) => slot == automatic ? BmsStrings.ControllerAutomatic
            : slot == default ? BmsStrings.ControllerUnassigned : ProfileName(profiles, slot);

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
                var bind = new SettingsButtonV2
                {
                    Text = BmsStrings.ControllerActionBinding(ActionName(action), label),
                    TooltipText = disk is { Kind: BmsControllerScratchKind.Analog, Axis: not null } ? BmsStrings.ControllerAnalogSharedBinding : default,
                    Action = () => assign(profiles, chosen, action),
                    Width = assigned ? 0.78f : 1,
                    Height = 34,
                    Padding = default,
                };
                var row = new FillFlowContainer
                {
                    RelativeSizeAxes = Axes.X,
                    AutoSizeAxes = Axes.Y,
                    Direction = FillDirection.Horizontal,
                    Padding = SettingsPanel.CONTENT_PADDING,
                    Child = bind,
                };
                if (assigned)
                    row.Add(new SettingsButtonV2
                    {
                        Text = BmsStrings.ControllerClear,
                        TooltipText = mappedAxis.HasValue ? BmsStrings.ControllerAnalogSharedBinding : BmsStrings.ControllerClearAction(ActionName(action)),
                        Width = 0.22f,
                        Height = bind.Height,
                        Padding = new MarginPadding { Left = 4 },
                        Action = () =>
                        {
                            Stop();
                            update(chosen.Id, setup => setup with
                            {
                                Buttons = setup.Buttons.Where(binding => binding.Action != action).ToArray(),
                                Scratch = setup.Scratch.Where(binding => binding.Action != forward(action)).ToArray(),
                            });
                        },
                    });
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

    private void select(BmsControllerSlot slot, int player)
    {
        Stop();
        SaveProfiles(profiles =>
        {
            var previous = selectedSetup(profiles);
            var first = player == 1 ? slot : previous?.DeviceForPlayer(1) ?? default;
            var second = !doublePlay ? default : player == 2 ? slot : previous?.DeviceForPlayer(2) ?? default;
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
            if (disk.IsCalibrated && Start(static _ => { }))
            {
                if (Connected(profiles, setup.Devices[slot]) is { } device)
                    conflict = hasConventionalConflict(Capture!.InspectAxisKeys(device, axis));
                Stop();
            }

            if (update(setup.Id, current => current with { Scratch = [.. current.Scratch.Where(binding => binding.Action != forward(action)
                 && (binding.DeviceSlot != slot || binding.Disk != scratch.Index)), new(slot, scratch.Index, forward(action))] }))
                Status.Text = !disk.IsCalibrated ? BmsStrings.ControllerScratchNeedsCalibration
                    : conflict ? BmsStrings.ControllerConventionalConflict : BmsStrings.ControllerAssigned;
            return;
        }

        if (!Start(input =>
        {
            if (!input.Isolated || input.Value == 0)
                return;
            var keys = Capture!.GetAssignmentKeys(input.Channel);
            var conventionalConflict = hasConventionalConflict(keys);
            Stop();
            var saved = conventionalConflict ? BmsStrings.ControllerConventionalConflict : BmsStrings.ControllerAssigned;
            if (setup.Buttons.Any(binding => binding.DeviceSlot == slot && binding.Button == input.Channel && binding.Action != action))
            {
                Status.Text = BmsStrings.ControllerConflict;
                return;
            }

            if (update(setup.Id, current => current with { Buttons = [.. current.Buttons.Where(binding =>
                binding.DeviceSlot != slot || binding.Button != input.Channel), new(slot, input.Channel, action)] }))
                Status.Text = saved;
        }))
            return;

        if (Connected(profiles, setup.Devices[slot]) is not { } id || !Capture!.TryBeginAssignment(id))
        {
            Stop();
            Status.Text = BmsStrings.ControllerUnavailable;
        }
        else
        {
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
