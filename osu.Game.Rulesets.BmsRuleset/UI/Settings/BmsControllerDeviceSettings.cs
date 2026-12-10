using System;
using System.Collections.Generic;
using System.Linq;
using osu.Framework.Allocation;
using osu.Framework.Bindables;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Input.Handlers.Joystick;
using osu.Framework.Localisation;
using osu.Framework.Platform;
using osu.Game.Graphics.UserInterfaceV2;
using osu.Game.Overlays;
using osu.Game.Overlays.Dialog;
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

    [Resolved(CanBeNull = true)]
    private IDialogOverlay? dialogs { get; set; }
    [Resolved(CanBeNull = true)]
    private Clipboard? clipboard { get; set; }

    private BmsControllerSlot selected;
    private uint? device;
    private int diskIndex;
    private bool identify;
    private List<short>? calibration;
    private JoystickHandler? passiveHandler;
    private ulong calibrationTime;
    private bool advanced;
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
        {
            abortCalibration();
            enabled.UnbindAll();
        }
        base.Dispose(isDisposing);
    }

    protected override void Render()
    {
        ClearControls();
        if (Capture == null)
        {
            abortCalibration();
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
                abortCalibration();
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
            abortCalibration();
            Render();
        });
        Add(Status);
        AddButton(Config.ControllerTrace == null ? BmsStrings.ControllerStartTrace : BmsStrings.ControllerCopyTrace, () =>
        {
            if (Config.ControllerTrace is { } trace)
            {
                if (clipboard == null)
                {
                    Status.Text = BmsStrings.ControllerUnavailable;
                    return;
                }

                clipboard.SetText(trace.Export());
                Config.ControllerTrace = null;
                if (Capture != null)
                    Capture.Trace = null;
                Status.Text = BmsStrings.ControllerTraceCopied;
            }
            else if (enabled.Value)
            {
                Config.ControllerTrace = new BmsControllerTrace();
                if (!Start(monitor))
                    Config.ControllerTrace.Record("capture unavailable");
            }
            Render();
        });

        if (Capture != null)
        {
            var inventory = Capture.SnapshotDevices();
            var connected = Connected(profiles, selected, inventory);
            if (device == null || inventory.All(pad => pad.Id != device))
                device = connected ?? (selected == default && inventory.Length == 1 ? inventory[0].Id : null);
            Capture.Trace?.Record($"monitor selected={device} resolved={connected} inventory={inventory.Length}");
            monitoredDisks = connected.HasValue && device == connected ? profiles.GetFirmware(selected).Disks : [];
            AddChoices(BmsStrings.ControllerDevice, inventory.Prepend(default), inventory.FirstOrDefault(pad => pad.Id == device),
                pad => pad.Model != null ? BmsStrings.ControllerConnectionName(pad.Name is { } name ? (LocalisableString)name : BmsStrings.ControllerUnnamed,
                    Array.IndexOf(inventory, pad) + 1) : BmsStrings.ControllerUnassigned,
                pad => { abortCalibration(); device = pad.Model != null ? pad.Id : null; Render(); });
            if (device is { } instance && inventory.FirstOrDefault(pad => pad.Id == instance) is { Model: not null } current)
            {
                if (advanced && selected != default)
                    AddButton(BmsStrings.ControllerAddFirmware, () => addFirmware(current));
            }

            if (selected != default)
            {
                if (connected != null)
                {
                    if (Status.Text == default)
                        Status.Text = BmsStrings.ControllerConnected;
                }
                else if (inventory.Any(pad => canIdentify(profiles, pad, inventory)))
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

        if (selected == default)
            Add(new osu.Game.Graphics.Sprites.OsuSpriteText { Text = BmsStrings.ControllerChooseInBindings, RelativeSizeAxes = Axes.X, AllowMultiline = true });
        else if (profiles.GetFirmware(selected) is { } mode
            && (mode.Disks.Length > 0 || profiles.Setups.Any(setup => setup.Devices.Contains(selected)
                && setup.Variant is not (BmsLayoutVariant.Pms9K or BmsLayoutVariant.Pms9KDouble))))
            renderDisk(mode);

        if (selected != default)
        {
            AddButton(BmsStrings.ControllerAdvanced, () => { abortCalibration(); advanced = !advanced; Render(); });
            if (advanced && dialogs != null)
                AddButton(BmsStrings.ControllerForget, () =>
                {
                    var controller = selected.ControllerId;
                    dialogs.Push(new ConfirmDialog(BmsStrings.ControllerForgetPrompt, () =>
                    {
                        Stop();
                        if (!SaveProfiles(current => current.Forget(controller)))
                            return;
                        foreach (var slot in Config.IdentifiedControllers.Keys.Where(slot => slot.ControllerId == controller).ToArray())
                            Config.IdentifiedControllers.Remove(slot);
                        selected = default;
                        diskIndex = 0;
                        Status.Text = default;
                    }));
                });
        }
    }

    private void renderDisk(BmsControllerFirmware mode)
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
                    editDisk(current => current with { Axis = axis < 0 ? null : (byte)axis, Period = null, UnitsPerTurn = null, AssumeNominalPeriod = false }, render: true);
                });

        if (disk.Axis.HasValue && disk.Period == null)
        {
            var nominal = new SettingsCheckbox { LabelText = BmsStrings.ControllerNominalPeriod };
            nominal.Current.Value = disk.AssumeNominalPeriod;
            nominal.Current.ValueChanged += change =>
            {
                abortCalibration();
                editDisk(current => current with { AssumeNominalPeriod = change.NewValue }, render: true);
            };
            Add(nominal);
        }

        var deadzone = new BindableDouble((double)disk.Deadzone / 100) { MinValue = 0, MaxValue = 1, Precision = 0.01, Default = 0.5 };
        deadzone.ValueChanged += change => editDisk(current => current with { Deadzone = decimal.Round((decimal)change.NewValue * 100, 2) });
        Add(new SettingsItemV2(new FormSliderBar<double>
        {
            Current = deadzone, Caption = BmsStrings.ControllerDeadzone,
            HintText = disk.IsCalibrated ? BmsStrings.ControllerDeadzoneHint : BmsStrings.ControllerNormalizedSensitivity,
            DisplayAsPercentage = true,
        }));
        var inversion = new SettingsCheckbox { LabelText = BmsStrings.ControllerInvert };
        inversion.Current.Value = disk.Inverted;
        inversion.Current.ValueChanged += change => editDisk(current => current with { Inverted = change.NewValue });
        Add(inversion);

        if (!advanced)
            return;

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

        if (Capture != null && disk.Axis is { } axis)
            AddButton(calibration == null ? BmsStrings.ControllerCalibrate : BmsStrings.ControllerFinishCalibration, () =>
            {
                if (calibration != null)
                {
                    finishCalibration(disk);
                    return;
                }
                if (device is not { } connected || Config.GetControllerProfiles() is not { } profiles || Connected(profiles, selected) != device)
                {
                    Status.Text = BmsStrings.ControllerCalibrationUnavailable;
                    return;
                }
                var handlers = Host.AvailableInputHandlers.OfType<JoystickHandler>().Take(2).ToArray();
                calibrationTime = Capture.GetMonotonicTimeNanoseconds();
                if (handlers is [var handler] && !handler.Enabled.Value && Capture.TryRequestAxisBaseline(connected, axis))
                {
                    passiveHandler = handler;
                    handler.Enabled.ValueChanged += cancelIfJoystickEnabled;
                    calibration = [];
                }
                else if (Capture.TryBeginAssignment(connected, axis: true, channel: axis))
                    calibration = [0];
                else
                {
                    Status.Text = BmsStrings.ControllerCalibrationNeedsIsolation;
                    return;
                }
                Status.Text = BmsStrings.ControllerRotateOnce;
                Render();
            });
        if (calibration != null)
            AddButton(BmsStrings.ControllerCancel, () => { abortCalibration(); Status.Text = default; Render(); });
        if (disk.IsCalibrated)
            Add(new osu.Game.Graphics.Sprites.OsuSpriteText { Text = BmsStrings.ControllerCalibration(disk.UnitsPerTurn!.Value, disk.Period!.Value), Margin = SettingsPanel.CONTENT_PADDING });
    }

    private void finishCalibration(BmsControllerDisk disk)
    {
        var samples = calibration!;
        abortCalibration();
        if (MeasureCalibration(samples, disk.Period) is not { } result)
        {
            Status.Text = disk.Period == null ? BmsStrings.ControllerCalibrationNeedsPeriod : BmsStrings.ControllerCalibrationUnavailable;
            Render();
            return;
        }
        if (editDisk(current => current with { Period = result.Period, UnitsPerTurn = result.Units }, render: true))
            Status.Text = BmsStrings.ControllerAssigned;
    }

    private void abortCalibration()
    {
        if (passiveHandler != null)
        {
            passiveHandler.Enabled.ValueChanged -= cancelIfJoystickEnabled;
            passiveHandler = null;
        }
        else if (calibration != null)
            Capture?.EndAssignment();
        calibration = null;
        previousAxis = null;
    }

    private void cancelIfJoystickEnabled(ValueChangedEvent<bool> change)
    {
        if (!change.NewValue)
            return;

        abortCalibration();
        Status.Text = BmsStrings.ControllerCalibrationNeedsIsolation;
        Scheduler.AddOnce(Render);
    }

    internal static (int Period, int Units)? MeasureCalibration(IReadOnlyList<short> samples, int? knownPeriod)
    {
        var period = knownPeriod;
        if (period == null && samples.Contains(short.MinValue) && samples.Contains(short.MaxValue))
        {
            for (var i = 1; i < samples.Count; i++)
            {
                var jump = samples[i] - samples[i - 1];
                if (Math.Abs(jump) <= BmsControllerDisk.NominalSdlPeriod / 2)
                    continue;

                var step = jump - Math.Sign(jump) * BmsControllerDisk.NominalSdlPeriod;
                var before = i > 1 ? samples[i - 1] - samples[i - 2] : 0;
                var after = i + 1 < samples.Count ? samples[i + 1] - samples[i] : 0;
                // A sweep can miss an endpoint at the crossing. Require both endpoints elsewhere and local continuity.
                if (Math.Sign(step) == Math.Sign(before) && Math.Sign(step) == Math.Sign(after)
                    && Math.Abs(step) <= Math.Abs(before) + Math.Abs(after))
                {
                    period = BmsControllerDisk.NominalSdlPeriod;
                    break;
                }
            }
        }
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
                abortCalibration();
            }
            Render();
            return;
        }
        if (identify && input.Kind == BmsControllerEventKind.Button && input.Value == 1 && input.DeviceId is { } id
            && Config.GetControllerProfiles() is { } profiles && Capture!.SnapshotDevices() is { } inventory
            && inventory.FirstOrDefault(pad => pad.Id == id) is { Model: not null } candidate && canIdentify(profiles, candidate, inventory))
        {
            var mode = profiles.GetFirmware(selected);
            if (mode.Identity.MatchPriority(candidate) < 0 && !SaveProfiles(current =>
                {
                    current.Controllers[selected.ControllerId].Firmware[selected.FirmwareId] = mode with { Identity = mode.Identity with { Path = candidate.Path } };
                    return current;
                }))
                return;
            remember(id);
            identify = false;
            device = id;
            Status.Text = BmsStrings.ControllerConnected;
            Render();
            return;
        }
        if (calibration != null && input.DeviceId == device && monitoredDisks.ElementAtOrDefault(diskIndex)?.Axis == input.Channel)
        {
            if (passiveHandler != null && input.Kind == BmsControllerEventKind.AxisBaseline && input.TimestampNanoseconds >= calibrationTime && calibration.Count == 0)
            {
                calibrationTime = input.TimestampNanoseconds;
                calibration.Add(input.Value);
                return;
            }
            var sample = input.Kind == BmsControllerEventKind.Axis && calibration.Count > 0 && (input.Isolated || passiveHandler != null);
            if (sample && calibration.Count < 65536 && Capture!.TryGetTimestamp(input, DispatchTime, out var time) && time >= calibrationTime)
            {
                calibrationTime = time;
                calibration.Add(input.Value);
            }
            else if (sample || (passiveHandler != null && input.Kind == BmsControllerEventKind.AxisBaselineMissing && input.TimestampNanoseconds >= calibrationTime))
            {
                abortCalibration();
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
                    if (disk.Axis == input.Channel && disk.CanPlay && disk.EffectivePeriod is { } period)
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

    private bool canIdentify(BmsControllerProfiles profiles, BmsControllerDevice pad, BmsControllerDevice[] inventory)
        => profiles.GetFirmware(selected).Identity.CanIdentify(pad)
            && !profiles.GetSlots().Any(slot => slot != selected && Connected(profiles, slot, inventory) == pad.Id);

    private void remember(uint id)
    {
        foreach (var old in Config.IdentifiedControllers.Where(entry => entry.Value == id).Select(entry => entry.Key).ToArray())
            Config.IdentifiedControllers.Remove(old);
        Config.IdentifiedControllers[selected] = id;
        Config.ControllerTrace?.Record($"identified instance={id} profile={selected.ControllerId} firmware={selected.FirmwareId}");
    }

    private void addFirmware(BmsControllerDevice source)
    {
        var slot = new BmsControllerSlot(selected.ControllerId, Guid.NewGuid());
        var identity = new BmsControllerDeviceIdentity(source.Model, source.Serial, source.Path, source.Axes, source.Buttons);
        if (SaveProfiles(profiles =>
        {
            if (!profiles.Controllers.TryGetValue(slot.ControllerId, out var controller))
                return null;
            if (controller.Firmware.Values.Any(mode => mode.Identity.MatchPriority(source) >= 0))
                return null;
            controller.Firmware[slot.FirmwareId] = new(identity, []);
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
