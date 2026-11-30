using System;
using System.Collections.Generic;
using System.Linq;
using osu.Framework.Bindables;
using osu.Framework.Localisation;
using osu.Game.Graphics.UserInterfaceV2;
using osu.Game.Localisation;
using osu.Game.Overlays;
using osu.Game.Overlays.Settings;
using osu.Game.Rulesets.BmsRuleset.BmsParser;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Configuration;
using osu.Game.Rulesets.BmsRuleset.IO.Input;
using osu.Game.Rulesets.BmsRuleset.Localisation;

namespace osu.Game.Rulesets.BmsRuleset.UI.Settings;

internal sealed partial class BmsControllerDeviceSettings : BmsControllerSettingsSection
{
    protected override LocalisableString Header => InputSettingsStrings.Device(BmsStrings.ControllerDevice);

    private BmsControllerSlot selected;
    private uint? device;
    private int diskIndex;
    private bool identify;
    private List<short>? calibration;
    private short? previousAxis;

    protected override void Render()
    {
        ClearControls();
        if (Capture == null)
        {
            calibration = null;
            identify = false;
        }
        if (!BmsControllerSettingsIntegration.Available)
        {
            Status.Text = BmsStrings.ControllerUnavailable;
            Add(Status);
            return;
        }

        var enabled = Config.GetBindable<bool>(BmsRulesetSetting.ControllerSupportEnabled);
        var toggle = new SettingsCheckbox { LabelText = BmsStrings.ControllerEnabled, Current = enabled };
        toggle.Current.ValueChanged += _ => Scheduler.AddOnce(() =>
        {
            if (!enabled.Value)
                Stop();
            Render();
        });
        Add(toggle);
        if (!enabled.Value || Config.GetControllerProfiles() is not { } profiles)
            return;

        var slots = Slots(profiles).ToArray();
        if (selected == default || !slots.Contains(selected))
            selected = slots.FirstOrDefault();
        if (slots.Length > 0)
            AddChoices(BmsStrings.ControllerProfile, slots, selected, slot => ProfileName(profiles, slot), slot =>
            {
                Capture?.EndAssignment();
                selected = slot;
                identify = false;
                calibration = null;
                previousAxis = null;
                Render();
            });

        AddButton(Capture == null ? BmsStrings.ControllerMonitor : BmsStrings.ControllerStopMonitor, () =>
        {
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
            if (device == null || inventory.All(pad => pad.Id != device))
                device = inventory.Length == 1 ? inventory[0].Id : null;
            AddChoices(BmsStrings.ControllerDevice, inventory.Prepend(default), inventory.FirstOrDefault(pad => pad.Id == device),
                pad => pad.Model != null ? BmsStrings.ControllerConnectionName(pad.Name is { } name ? (LocalisableString)name : BmsStrings.ControllerUnnamed,
                    Array.IndexOf(inventory, pad) + 1) : BmsStrings.ControllerUnassigned,
                pad => { device = pad.Model != null ? pad.Id : null; Render(); });
            if (device is { } instance && inventory.FirstOrDefault(pad => pad.Id == instance) is { Model: not null } current)
            {
                AddButton(BmsStrings.ControllerCreateBms, () => addProfile(current, withDisks: true, newMode: false));
                AddButton(BmsStrings.ControllerCreatePms, () => addProfile(current, withDisks: false, newMode: false));
                if (selected != default)
                    AddButton(BmsStrings.ControllerAddFirmware, () => addProfile(current, profiles.GetFirmware(selected).Disks.Length > 0, newMode: true));
            }

            if (selected != default)
            {
                if (Connected(profiles, selected) is { } connected)
                {
                    device ??= connected;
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
            index => { Capture?.EndAssignment(); calibration = null; diskIndex = index; Render(); });
        var disk = mode.Disks.ElementAtOrDefault(diskIndex) ?? new BmsControllerDisk(BmsControllerScratchKind.None);
        AddChoices(BmsStrings.ControllerScratchType, Enum.GetValues<BmsControllerScratchKind>(), disk.Kind, nameOf,
            kind => editDisk(current => current with { Kind = kind }, render: true));
        if (disk.Kind != BmsControllerScratchKind.Analog)
            return;

        if (mode.Identity.Axes is > 0 and <= 256)
            AddChoices(BmsStrings.ControllerAxisLabel, Enumerable.Range(0, mode.Identity.Axes.Value).Prepend(-1), (int?)disk.Axis ?? -1,
                axis => axis < 0 ? BmsStrings.ControllerUnassigned : BmsStrings.ControllerAxis(axis + 1),
                axis => editDisk(current => current with { Axis = axis < 0 ? null : (byte)axis, Period = null, UnitsPerTurn = null }, render: true));

        var period = new SettingsNumberBox { LabelText = BmsStrings.ControllerPeriod };
        period.Current.Value = disk.Period;
        period.Current.ValueChanged += change =>
        {
            if (change.NewValue is null or >= 2 and <= 65536)
                editDisk(current => current with { Period = change.NewValue, UnitsPerTurn = null }, render: true);
        };
        Add(period);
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
                if (Connected(profiles, selected) is not { } connected || !Capture.TryBeginAssignment(connected, axis: true, channel: axis))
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
        calibration = null;
        Capture?.EndAssignment();
        var period = disk.Period ?? (samples.Contains(short.MinValue) && samples.Contains(short.MaxValue) ? 65536 : 0);
        int travel = 0;
        if (period > 1)
        {
            for (var i = 1; i < samples.Count; i++)
            {
                var delta = (samples[i] - samples[i - 1]) % period;
                if (Math.Abs(delta) * 2 == period)
                {
                    travel = 0;
                    break;
                }
                if (Math.Abs(delta) * 2 > period)
                    delta -= Math.Sign(delta) * period;
                travel += delta;
            }
        }
        if (travel == 0)
        {
            Status.Text = BmsStrings.ControllerCalibrationUnavailable;
            Render();
            return;
        }
        Status.Text = BmsStrings.ControllerAssigned;
        editDisk(current => current with { Period = period, UnitsPerTurn = Math.Abs(travel) }, render: true);
    }

    private void editDisk(Func<BmsControllerDisk, BmsControllerDisk> edit, bool render = false)
    {
        IgnoreProfileUpdates = true;
        try
        {
            Config.TryUpdateControllerProfiles(profiles =>
            {
                var firmware = profiles.GetFirmware(selected);
                var disks = firmware.Disks.Concat(Enumerable.Repeat(new BmsControllerDisk(BmsControllerScratchKind.None), 2)).Take(2).ToArray();
                var disk = disks[diskIndex] = edit(disks[diskIndex]);
                profiles.Controllers[selected.ControllerId].Firmware[selected.FirmwareId] = firmware with { Disks = disks };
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
        if (render)
            Scheduler.AddOnce(Render);
    }

    private void monitor(BmsControllerEvent input)
    {
        if (input.Kind is BmsControllerEventKind.Connected or BmsControllerEventKind.Disconnected)
        {
            if (input.Kind == BmsControllerEventKind.Disconnected && input.DeviceId == device)
            {
                calibration = null;
                Status.Text = BmsStrings.ControllerDisconnected;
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
            Status.Text = BmsStrings.ControllerAxisReading(input.Channel + 1, input.Value, Math.Sign(input.Value - (previousAxis ?? input.Value)));
            previousAxis = input.Value;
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
        if (Config.TryUpdateControllerProfiles(profiles =>
        {
            if (!newMode)
                profiles.Controllers[slot.ControllerId] = new(source.Name, [], Pms: !withDisks);
            profiles.Controllers[slot.ControllerId].Firmware[slot.FirmwareId] = new(identity, withDisks ? [new(BmsControllerScratchKind.None)] : []);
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
