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
    private bool doublePlay => variant is BmsLayoutVariant.Bms5KDouble or BmsLayoutVariant.Bme7KDouble or BmsLayoutVariant.Pms9KDouble;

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

        var chosen = profiles.Setups.FirstOrDefault(setup => setup.Id == profiles.Selected.GetValueOrDefault(variant));
        var available = profiles.GetSlots();
        var first = chosen?.Devices.FirstOrDefault() ?? default;
        var second = chosen?.Devices.LastOrDefault() ?? default;
        AddChoices(doublePlay ? BmsStrings.ControllerPlayer(1) : BmsStrings.ControllerProfile,
            available.Prepend(default), first, slot => slot == default ? BmsStrings.ControllerUnassigned : ProfileName(profiles, slot),
            slot => select(slot, doublePlay ? second : slot));
        if (doublePlay)
            AddChoices(BmsStrings.ControllerPlayer(2), available.Prepend(default), second,
                slot => slot == default ? BmsStrings.ControllerUnassigned : ProfileName(profiles, slot), slot => select(first, slot));

        if (chosen != null && chosen.Devices.Length > 0)
        {
            var actions = BmsKeyBindingConfiguration.GetDefaultKeyBindings((int)variant).Select(binding => (BmsAction)binding.Action).Distinct();
            foreach (var action in actions)
            {
                var disk = scratchFor(profiles, chosen, action);
                var buttons = chosen.Buttons.Where(binding => binding.Action == action).Select(binding => BmsStrings.ControllerButton(binding.Button + 1)).ToArray();
                var mappedAxis = disk is { } calibrated && chosen.Scratch.Any(binding => binding.Action == forward(action))
                    ? calibrated.Axis : (byte?)null;
                var label = mappedAxis is { } axis ? BmsStrings.ControllerAxis(axis + 1)
                    : buttons.Length > 0 ? buttons.Aggregate(BmsStrings.ControllerButtonJoin) : BmsStrings.ControllerUnassigned;
                var assigned = buttons.Length > 0 || mappedAxis.HasValue;
                var bind = new SettingsButtonV2
                {
                    Text = BmsStrings.ControllerActionBinding(ActionName(action), label),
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
                        TooltipText = BmsStrings.ControllerClearAction(ActionName(action)),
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
                    Config.TryUpdateControllerProfiles(current => current.ResetBindings(chosen.Id));
                },
            });
        }

        if (Capture != null)
            AddButton(BmsStrings.ControllerCancel, Stop);
        Add(Status);
    }

    private void select(BmsControllerSlot first, BmsControllerSlot second)
    {
        Stop();
        if (first == default && second != default)
            return;
        var slots = new[] { first, second }.Where(slot => slot != default).Distinct().ToArray();
        Config.TryUpdateControllerProfiles(profiles =>
        {
            if (slots.Length == 0)
            {
                profiles.Selected.Remove(variant);
                return profiles;
            }

            if (slots.Select(slot => slot.ControllerId).Distinct().Count() != slots.Length)
                return profiles;

            var setup = profiles.Setups.FirstOrDefault(candidate => candidate.Variant == variant && candidate.Devices.SequenceEqual(slots));
            if (setup == null)
            {
                setup = new(Guid.NewGuid(), variant, slots, [], []);
                profiles = profiles with { Setups = [.. profiles.Setups, setup] };
            }
            profiles.Selected[variant] = setup.Id;
            return profiles;
        });
    }

    private int slotFor(BmsControllerSetup setup, BmsAction action) =>
        setup.Devices.Length == 2 && BmsKeyBindingConfiguration.ActionToColumn(action, variant) >= BmsLayout.GetTotalColumns(variant) / 2 ? 1 : 0;

    private static BmsAction forward(BmsAction action) => action switch
    {
        BmsAction.ScratchReverse => BmsAction.Scratch,
        BmsAction.P2ScratchReverse => BmsAction.P2Scratch,
        _ => action,
    };

    private (int Index, byte Axis)? scratchFor(BmsControllerProfiles profiles, BmsControllerSetup setup, BmsAction action)
    {
        if (BmsKeyBindingConfiguration.ReverseScratchAction(forward(action)) == null)
            return null;
        var disks = profiles.GetFirmware(setup.Devices[slotFor(setup, action)]).Disks;
        var index = setup.Devices.Length == 1 && forward(action) == BmsAction.P2Scratch ? 1 : 0;
        return index < disks.Length && disks[index] is { IsCalibrated: true, Axis: { } axis } ? (index, axis) : null;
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
        if (scratchFor(profiles, setup, action) is { } disk)
        {
            var conflict = false;
            if (Start(static _ => { }))
            {
                if (Connected(profiles, setup.Devices[slot]) is { } device)
                    conflict = hasConventionalConflict(Capture!.InspectAxisKeys(device, disk.Axis));
                Stop();
            }

            update(setup.Id, current => current with { Scratch = [.. current.Scratch.Where(binding => binding.Action != forward(action)
                 && (binding.DeviceSlot != slot || binding.Disk != disk.Index)), new(slot, disk.Index, forward(action))] });
            Status.Text = conflict ? BmsStrings.ControllerConventionalConflict : BmsStrings.ControllerAssigned;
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

            update(setup.Id, current => current with { Buttons = [.. current.Buttons.Where(binding =>
                binding.DeviceSlot != slot || binding.Button != input.Channel), new(slot, input.Channel, action)] });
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

    private void update(Guid id, Func<BmsControllerSetup, BmsControllerSetup> edit) => Config.TryUpdateControllerProfiles(profiles =>
        profiles with { Setups = profiles.Setups.Select(setup => setup.Id == id ? edit(setup) : setup).ToArray() });
}
