using System;
using System.Collections.Generic;
using System.Linq;
using osu.Framework.Allocation;
using osu.Framework.Bindables;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Localisation;
using osu.Framework.Platform;
using osu.Game.Graphics.Sprites;
using osu.Game.Overlays;
using osu.Game.Overlays.Settings;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Configuration;
using osu.Game.Rulesets.BmsRuleset.IO.Input;
using osu.Game.Rulesets.BmsRuleset.Localisation;

namespace osu.Game.Rulesets.BmsRuleset.UI.Settings;

internal abstract partial class BmsControllerSettingsSection : SettingsSubsection
{
    [Resolved]
    protected GameHost Host { get; private set; } = null!;
    [Resolved]
    private IRulesetConfigCache configurations { get; set; } = null!;

    protected BmsRulesetConfigManager Config { get; private set; } = null!;
    protected bool IgnoreProfileUpdates { get; set; }
    protected BmsControllerCapture? Capture { get; private set; }
    protected ulong DispatchTime { get; private set; }
    protected readonly OsuSpriteText Status = new() { Padding = SettingsPanel.CONTENT_PADDING, RelativeSizeAxes = Axes.X, AllowMultiline = true };
    private static BmsControllerSettingsSection? captureOwner;
    private Bindable<string>? profilesChanged;
    private VisibilityContainer? panel;
    private Action<BmsControllerEvent>? onInput;
    private readonly List<BmsControllerEvent> dispatch = [];

    protected override void LoadComplete()
    {
        base.LoadComplete();
        if (configurations.GetConfigFor(new BmsRuleset()) is not BmsRulesetConfigManager config)
            return;
        Config = config;
        profilesChanged = config.GetBindable<string>(BmsRulesetSetting.ControllerProfilesV2);
        profilesChanged.ValueChanged += scheduleRender;
        panel = this.FindClosestParent<SettingsPanel>();
        if (panel != null)
            panel.State.ValueChanged += visibilityChanged;
        Host.IsActive.ValueChanged += focusChanged;
        Render();
    }

    private void scheduleRender(ValueChangedEvent<string> _)
    {
        if (!IgnoreProfileUpdates)
            Scheduler.AddOnce(Render);
    }
    private void visibilityChanged(ValueChangedEvent<Visibility> e)
    {
        if (e.NewValue == Visibility.Hidden)
            Stop();
    }
    private void focusChanged(ValueChangedEvent<bool> e)
    {
        if (!e.NewValue)
            Stop();
    }

    protected bool Start(Action<BmsControllerEvent> receive)
    {
        if (captureOwner != this)
            captureOwner?.Stop();
        Capture ??= BmsControllerSettingsIntegration.Available ? BmsControllerCapture.TryStart(Host.Window) : null;
        if (Capture == null)
        {
            Status.Text = BmsStrings.ControllerUnavailable;
            return false;
        }
        Capture.Trace = Config.ControllerTrace;
        Capture.Trace?.Record($"capture backend={Capture.Backend}");
        captureOwner = this;
        onInput = receive;
        return true;
    }

    protected void Stop() => stop(render: true);

    private void stop(bool render)
    {
        onInput = null;
        if (Capture == null)
            return;

        captureOwner = null;
        Capture.Dispose();
        Capture = null;
        if (render && IsLoaded)
            Scheduler.AddOnce(Render);
    }

    protected override void Update()
    {
        base.Update();
        if (Capture != null && panel is SettingsOverlay { AcceptsFocus: false })
            Stop();
        if (Capture == null)
            return;

        try
        {
            DispatchTime = Capture.ReadDispatch(dispatch, out var dropped, out _);
            if (Capture.IsFaulted || dropped != 0)
            {
                Capture.Trace?.Record($"capture stopped: faulted={Capture.IsFaulted}, queue-overflow={dropped}");
                Stop();
                Status.Text = BmsStrings.ControllerUnavailable;
                return;
            }

            foreach (var input in dispatch)
                onInput?.Invoke(input);
        }
        catch (Exception exception)
        {
            Stop();
            Status.Text = BmsStrings.ControllerUnavailable;
            BmsLogger.Error(exception, "BMS controller configuration could not process captured input.");
        }
        finally { dispatch.Clear(); }
    }

    protected override void Dispose(bool isDisposing)
    {
        if (isDisposing)
        {
            stop(render: false);
            if (profilesChanged != null)
                profilesChanged.ValueChanged -= scheduleRender;
            if (panel != null)
                panel.State.ValueChanged -= visibilityChanged;
            if (Host != null)
                Host.IsActive.ValueChanged -= focusChanged;
        }
        base.Dispose(isDisposing);
    }

    protected abstract void Render();

    protected bool SaveProfiles(Func<BmsControllerProfiles, BmsControllerProfiles?> update)
    {
        if (Config.TryUpdateControllerProfiles(update))
            return true;

        Status.Text = BmsStrings.ControllerSaveFailed;
        Scheduler.AddOnce(Render);
        return false;
    }

    protected uint? Connected(BmsControllerProfiles profiles, BmsControllerSlot slot, BmsControllerDevice[]? inventory = null)
    {
        if (slot == default)
            return null;
        var slots = profiles.GetSlots();
        var registry = profiles.CreateRegistry(slots);
        registry.UpdateDevices(inventory ?? Capture?.SnapshotDevices() ?? [], slots, Config.IdentifiedControllers);
        return registry.GetDevice(Array.IndexOf(slots, slot));
    }

    internal static LocalisableString ProfileName(BmsControllerProfiles profiles, BmsControllerSlot slot)
    {
        var profile = profiles.Controllers[slot.ControllerId];
        var name = profile.Name is { } storedName ? (LocalisableString)storedName : BmsStrings.ControllerUnnamed;
        var duplicates = profiles.Controllers.Where(entry => entry.Key != slot.ControllerId && entry.Value.Name == profile.Name).ToArray();
        if (duplicates.Length > 0)
        {
            var id = slot.ControllerId.ToString("N");
            var shortId = id[..8];
            name = BmsStrings.ControllerProfileIdentifier(name, duplicates.Any(entry => entry.Key.ToString("N").StartsWith(shortId, StringComparison.Ordinal)) ? id : shortId);
        }
        return profile.Firmware.Count == 1 ? name : BmsStrings.ControllerFirmwareName(name, Array.IndexOf(profile.Firmware.Keys.ToArray(), slot.FirmwareId) + 1);
    }

    protected void ClearControls()
    {
        Remove(Status, false);
        Clear();
    }

    protected void AddButton(LocalisableString text, Action action) => Add(new SettingsButtonV2 { Height = 36, Text = text, Action = action });

    protected void AddChoices<T>(LocalisableString label, IEnumerable<T> values, T selection, Func<T, LocalisableString> text, Action<T> changed)
    {
        var dropdown = new ChoiceDropdown<T>(text) { LabelText = label, Items = values };
        dropdown.Current.Value = selection;
        dropdown.Current.ValueChanged += value => changed(value.NewValue);
        Add(dropdown);
    }

    private sealed partial class ChoiceDropdown<T>(Func<T, LocalisableString> text) : SettingsDropdown<T>
    {
        protected override osu.Game.Graphics.UserInterface.OsuDropdown<T> CreateDropdown() => new Menu(this);
        private sealed partial class Menu(ChoiceDropdown<T> owner) : DropdownControl
        {
            protected override LocalisableString GenerateItemText(T item) => owner.label(item);
        }

        private readonly Func<T, LocalisableString> label = text;
    }

}
