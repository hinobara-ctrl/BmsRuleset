using System;
using System.Collections.Generic;
using System.Linq;
using osu.Framework.Bindables;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Localisation;
using osu.Game.Graphics.UserInterfaceV2;
using osu.Game.Overlays;
using osu.Game.Overlays.Settings;
using osu.Game.Rulesets.BmsRuleset.BmsParser;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Configuration;
using osu.Game.Rulesets.BmsRuleset.IO.Input;
using osu.Game.Rulesets.BmsRuleset.Localisation;

namespace osu.Game.Rulesets.BmsRuleset.UI.Settings;

internal sealed partial class BmsControllerDeviceSettings(BindableBool enabled) : BmsControllerSettingsSection
{
    protected override LocalisableString Header => default;
    protected override Drawable CreateHeader() => new Container();

    private BmsControllerSlot selected;
    private uint? device;
    private int diskIndex;
    private bool identify;
    private List<short>? calibration;
    private (byte Channel, short Position)? previousAxis;
    private BmsControllerDisk[] monitoredDisks = [];

    protected override void LoadComplete()
    {
        base.LoadComplete();
        // The enclosing native subsection already provides the gap below the header.
        FlowContent.Parent!.Margin = default;
        if (Config == null)
            return;

        Config.BindWith(BmsRulesetSetting.ControllerSupportEnabled, enabled);
        enabled.ValueChanged += change =>
        {
            if (!change.NewValue)
                Stop();
        };
    }

    protected override void Dispose(bool isDisposing)
    {
        if (isDisposing)
            enabled.UnbindAll();
        base.Dispose(isDisposing);
    }

    protected override void Render()
    {
        ClearControls();
        if (Capture == null)
        {
            calibration = null;
            identify = false;
            previousAxis = null;
            monitoredDisks = [];
        }
        if (!BmsControllerSettingsIntegration.Available)
        {
            Status.Text = BmsStrings.ControllerUnavailable;
            Add(Status);
            return;
        }

        if (Config.GetControllerProfiles() is not { } profiles)
            return;

        var slots = profiles.GetSlots();
        if (selected == default || !slots.Contains(selected))
            selected = slots.FirstOrDefault();
        if (slots.Length > 0)
            AddChoices(BmsStrings.ControllerProfile, slots, selected, slot => ProfileName(profiles, slot), slot =>
            {
                Capture?.EndAssignment();
                selected = slot;
                device = null;
                diskIndex = 0;
                identify = false;
                calibration = null;
                previousAxis = null;
                Status.Text = default;
                Render();
            });

        AddButton(Capture == null ? BmsStrings.ControllerMonitor : BmsStrings.ControllerStopMonitor, () =>
        {
            if (!enabled.Value)
                return;
            if (Capture == null)
                Start(monitor);
            else
                Stop();
            identify = false;
            calibration = null;
            Render();
        });

        if (Capture != null)
        {
            var inventory = Capture.SnapshotDevices();
            var connected = Connected(profiles, selected, inventory);
            if (device == null || inventory.All(pad => pad.Id != device))
                device = connected ?? (selected == default && inventory.Length == 1 ? inventory[0].Id : null);
            monitoredDisks = connected.HasValue && device == connected ? profiles.GetFirmware(selected).Disks : [];
            AddChoices(BmsStrings.ControllerDevice, inventory.Prepend(default), inventory.FirstOrDefault(pad => pad.Id == device),
                pad => pad.Model != null ? BmsStrings.ControllerConnectionName(pad.Name is { } name ? (LocalisableString)name : BmsStrings.ControllerUnnamed,
                    Array.IndexOf(inventory, pad) + 1) : BmsStrings.ControllerUnassigned,
                pad => { abortCalibration(); device = pad.Model != null ? pad.Id : null; Render(); });
            if (device is { } instance && inventory.FirstOrDefault(pad => pad.Id == instance) is { Model: not null } current)
            {
                AddButton(BmsStrings.ControllerCreateBms, () => addProfile(current, withDisks: true, newMode: false));
                AddButton(BmsStrings.ControllerCreatePms, () => addProfile(current, withDisks: false, newMode: false));
                if (selected != default)
                    AddButton(BmsStrings.ControllerAddFirmware, () => addProfile(current, profiles.GetFirmware(selected).Disks.Length > 0, newMode: true));
            }

            if (selected != default)
            {
                if (connected != null)
                {
                    if (Status.Text == default)
                        Status.Text = BmsStrings.ControllerConnected;
                }
                else if (inventory.Any(pad => profiles.GetFirmware(selected).Identity.MatchPriority(pad) >= 0))
                {
                    AddButton(BmsStrings.ControllerIdentify, () =>
                    {
                        identify = true;
                        Status.Text = BmsStrings.ControllerPressButton;
                    });
                }
                else
                    Status.Text = BmsStrings.ControllerDisconnected;
            }
        }

        if (selected != default && profiles.Controllers[selected.ControllerId].Pms != true && profiles.GetFirmware(selected) is { } mode
            && (mode.Disks.Length > 0 || profiles.Setups.Any(setup => setup.Devices.Contains(selected)
                && setup.Variant is not (BmsLayoutVariant.Pms9K or BmsLayoutVariant.Pms9KDouble))))
            renderDisk(profiles, mode);

        Add(Status);
    }

    private void renderDisk(BmsControllerProfiles profiles, BmsControllerFirmware mode)
    {
        AddChoices(BmsStrings.ControllerDisk, new[] { 0, 1 }, diskIndex, index => BmsStrings.ControllerPlayer(index + 1),
            index => { abortCalibration(); diskIndex = index; Render(); });
        var disk = mode.Disks.ElementAtOrDefault(diskIndex) ?? new BmsControllerDisk(BmsControllerScratchKind.None);
        AddChoices(BmsStrings.ControllerScratchType, Enum.GetValues<BmsControllerScratchKind>(), disk.Kind, nameOf,
            kind =>
            {
                abortCalibration();
                editDisk(current => current with { Kind = kind }, render: true);
            });
        if (disk.Kind != BmsControllerScratchKind.Analog)
            return;

        if (mode.Identity.Axes is > 0 and <= 256)
            AddChoices(BmsStrings.ControllerAxisLabel, Enumerable.Range(0, mode.Identity.Axes.Value).Prepend(-1), (int?)disk.Axis ?? -1,
                axis => axis < 0 ? BmsStrings.ControllerUnassigned : BmsStrings.ControllerAxis(axis + 1),
                axis =>
                {
                    abortCalibration();
                    editDisk(current => current with { Axis = axis < 0 ? null : (byte)axis, Period = null, UnitsPerTurn = null }, render: true);
                });

        var period = new SettingsNumberBox { LabelText = BmsStrings.ControllerPeriod };
        period.Current.Value = disk.Period;
        period.Current.ValueChanged += change =>
        {
            abortCalibration();
            editDisk(current => current with { Period = change.NewValue, UnitsPerTurn = null }, render: true);
        };
        Add(period);
        if (disk.Period.HasValue)
        {
            var units = new SettingsNumberBox { LabelText = BmsStrings.ControllerUnitsPerTurn, TooltipText = BmsStrings.ControllerUnitsPerTurnHint };
            units.Current.Value = disk.UnitsPerTurn;
            units.Current.ValueChanged += change =>
            {
                abortCalibration();
                editDisk(current => current with { UnitsPerTurn = change.NewValue }, render: true);
            };
            Add(units);
        }
        var deadzone = new BindableDouble((double)disk.Deadzone / 100) { MinValue = 0, MaxValue = 1, Precision = 0.01, Default = 0.5 };
        deadzone.ValueChanged += change => editDisk(current => current with { Deadzone = decimal.Round((decimal)change.NewValue * 100, 2) });
        Add(new SettingsItemV2(new FormSliderBar<double>
        {
            Current = deadzone, Caption = BmsStrings.ControllerDeadzone, HintText = BmsStrings.ControllerDeadzoneHint, DisplayAsPercentage = true,
        }));
        var inversion = new SettingsCheckbox { LabelText = BmsStrings.ControllerInvert };
        inversion.Current.Value = disk.Inverted;
        inversion.Current.ValueChanged += change => editDisk(current => current with { Inverted = change.NewValue });
        Add(inversion);

        if (Capture != null && disk.Axis is { } axis)
            AddButton(calibration == null ? BmsStrings.ControllerCalibrate : BmsStrings.ControllerFinishCalibration, () =>
            {
                if (calibration != null)
                {
                    finishCalibration(disk);
                    return;
                }
                if (Connected(profiles, selected) is not { } connected || connected != device
                    || !Capture.TryBeginAssignment(connected, axis: true, channel: axis))
                {
                    Status.Text = BmsStrings.ControllerCalibrationUnavailable;
                    return;
                }
                calibration = [0];
                Status.Text = BmsStrings.ControllerRotateOnce;
                Render();
            });
        if (disk.IsCalibrated)
            Add(new osu.Game.Graphics.Sprites.OsuSpriteText { Text = BmsStrings.ControllerCalibration(disk.UnitsPerTurn!.Value, disk.Period!.Value), Margin = SettingsPanel.CONTENT_PADDING });
    }

    private void finishCalibration(BmsControllerDisk disk)
    {
        var samples = calibration!;
        abortCalibration();
        if (MeasureCalibration(samples, disk.Period) is not { } result)
        {
            Status.Text = BmsStrings.ControllerCalibrationUnavailable;
            Render();
            return;
        }
        if (editDisk(current => current with { Period = result.Period, UnitsPerTurn = result.Units }, render: true))
            Status.Text = BmsStrings.ControllerAssigned;
    }

    private void abortCalibration()
    {
        if (calibration != null)
            Capture?.EndAssignment();
        calibration = null;
        previousAxis = null;
    }

    internal static (int Period, int Units)? MeasureCalibration(IReadOnlyList<short> samples, int? knownPeriod)
    {
        var period = knownPeriod;
        for (var i = 1; period == null && i < samples.Count; i++)
            if (Math.Abs(samples[i] - samples[i - 1]) == ushort.MaxValue)
                period = 65536;
        if (period == null)
            return null;

        // Samples measure net travel. The player supplies the physical reference of exactly one turn.
        var travel = 0;
        for (var i = 1; i < samples.Count; i++)
        {
            if (BmsAnalogScratchProcessor.CircularStep(samples[i - 1], samples[i], period.Value) is not { } delta)
                return null;
            travel += delta;
        }
        return travel != 0 ? (period.Value, Math.Abs(travel)) : null;
    }

    private bool editDisk(Func<BmsControllerDisk, BmsControllerDisk> edit, bool render = false)
    {
        bool saved;
        IgnoreProfileUpdates = true;
        try
        {
            saved = SaveProfiles(profiles =>
            {
                if (!profiles.Controllers.TryGetValue(selected.ControllerId, out var controller)
                    || !controller.Firmware.TryGetValue(selected.FirmwareId, out var firmware))
                    return null;

                var disks = firmware.Disks.Concat(Enumerable.Repeat(new BmsControllerDisk(BmsControllerScratchKind.None), 2)).Take(2).ToArray();
                var disk = disks[diskIndex] = edit(disks[diskIndex]);
                controller.Firmware[selected.FirmwareId] = firmware with { Disks = disks };
                return disk.Kind == BmsControllerScratchKind.Analog ? profiles : profiles with
                {
                    Setups = profiles.Setups.Select(setup => setup with
                    {
                        Scratch = setup.Scratch.Where(binding => setup.Devices[binding.DeviceSlot] != selected || binding.Disk != diskIndex).ToArray(),
                    }).ToArray(),
                };
            });
        }
        finally { IgnoreProfileUpdates = false; }
        if (saved && render)
            Scheduler.AddOnce(Render);
        return saved;
    }

    private void monitor(BmsControllerEvent input)
    {
        if (input.Kind is BmsControllerEventKind.Connected or BmsControllerEventKind.Disconnected)
        {
            Status.Text = default;
            if (input.Kind == BmsControllerEventKind.Disconnected && input.DeviceId == device)
            {
                calibration = null;
                previousAxis = null;
            }
            Render();
            return;
        }
        if (identify && input.Kind == BmsControllerEventKind.Button && input.Value == 1 && input.DeviceId is { } id
            && Config.GetControllerProfiles() is { } profiles && Capture!.SnapshotDevices().FirstOrDefault(pad => pad.Id == id) is { Model: not null } candidate
            && profiles.GetFirmware(selected).Identity.MatchPriority(candidate) >= 0)
        {
            remember(id);
            identify = false;
            device = id;
            Status.Text = BmsStrings.ControllerConnected;
            Render();
            return;
        }
        if (input.Isolated && input.Kind == BmsControllerEventKind.Axis && calibration != null)
        {
            if (calibration.Count < 65536)
                calibration.Add(input.Value);
            else
            {
                Capture?.EndAssignment();
                calibration = null;
                Status.Text = BmsStrings.ControllerCalibrationUnavailable;
                Render();
            }
            return;
        }
        if (input.DeviceId != device || calibration != null)
            return;
        if (input.Kind == BmsControllerEventKind.Axis)
        {
            Status.Text = BmsStrings.ControllerAxisRawReading(input.Channel + 1, input.Value);
            if (previousAxis is { } prior && prior.Channel == input.Channel)
            {
                foreach (var disk in monitoredDisks)
                    if (disk.Axis == input.Channel && disk.IsCalibrated && disk.Period is { } period)
                    {
                        if (BmsAnalogScratchProcessor.CircularStep(prior.Position, input.Value, period) is { } delta)
                            Status.Text = BmsStrings.ControllerAxisReading(input.Channel + 1, input.Value, Math.Sign(disk.Inverted ? -delta : delta));
                        break;
                    }
            }
            previousAxis = (input.Channel, input.Value);
        }
        else if (input.Kind == BmsControllerEventKind.Button)
            Status.Text = BmsStrings.ControllerButtonReading(input.Channel + 1, input.Value != 0 ? BmsStrings.ControllerPressed : BmsStrings.ControllerReleased);
    }

    private void remember(uint id)
    {
        foreach (var old in Config.IdentifiedControllers.Where(entry => entry.Value == id).Select(entry => entry.Key).ToArray())
            Config.IdentifiedControllers.Remove(old);
        Config.IdentifiedControllers[selected] = id;
    }

    private void addProfile(BmsControllerDevice source, bool withDisks, bool newMode)
    {
        var slot = new BmsControllerSlot(newMode ? selected.ControllerId : Guid.NewGuid(), Guid.NewGuid());
        var identity = new BmsControllerDeviceIdentity(source.Model, source.Serial, source.Path, source.Axes, source.Buttons);
        if (SaveProfiles(profiles =>
        {
            if (!newMode)
                profiles.Controllers[slot.ControllerId] = new(source.Name, [], Pms: !withDisks);
            if (!profiles.Controllers.TryGetValue(slot.ControllerId, out var controller))
                return null;
            controller.Firmware[slot.FirmwareId] = new(identity, withDisks ? [new(BmsControllerScratchKind.None)] : []);
            return profiles;
        }))
        {
            selected = slot;
            remember(source.Id);
            Status.Text = BmsStrings.ControllerConnected;
        }
    }

    private static LocalisableString nameOf(BmsControllerScratchKind kind) => kind switch
    {
        BmsControllerScratchKind.Analog => BmsStrings.ControllerAnalog,
        BmsControllerScratchKind.Digital => BmsStrings.ControllerDigital,
        _ => BmsStrings.ControllerNoScratch,
    };
}
