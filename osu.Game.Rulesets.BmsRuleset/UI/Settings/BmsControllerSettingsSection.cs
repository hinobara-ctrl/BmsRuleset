using System;
using System.Collections.Generic;
using System.Linq;
using osu.Framework.Allocation;
using osu.Framework.Bindables;
using osu.Framework.Extensions;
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
    private GameHost host { get; set; } = null!;
    [Resolved]
    private IRulesetConfigCache configurations { get; set; } = null!;

    protected BmsRulesetConfigManager Config { get; private set; } = null!;
    protected bool IgnoreProfileUpdates { get; set; }
    protected BmsControllerCapture? Capture { get; private set; }
    protected readonly OsuSpriteText Status = new() { Margin = SettingsPanel.CONTENT_PADDING };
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
        host.IsActive.ValueChanged += focusChanged;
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
        Capture ??= BmsControllerSettingsIntegration.Available ? BmsControllerCapture.TryStart(host.Window) : null;
        if (Capture == null)
        {
            Status.Text = BmsStrings.ControllerUnavailable;
            return false;
        }
        captureOwner = this;
        onInput = receive;
        return true;
    }

    protected void Stop()
    {
        onInput = null;
        if (Capture == null)
            return;

        captureOwner = null;
        Capture.Dispose();
        Capture = null;
        if (IsLoaded)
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
            Capture.ReadDispatch(dispatch, out var dropped);
            if (Capture.IsFaulted || dropped != 0)
            {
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
            Stop();
            if (profilesChanged != null)
                profilesChanged.ValueChanged -= scheduleRender;
            if (panel != null)
                panel.State.ValueChanged -= visibilityChanged;
            if (host != null)
                host.IsActive.ValueChanged -= focusChanged;
        }
        base.Dispose(isDisposing);
    }

    protected abstract void Render();

    protected uint? Connected(BmsControllerProfiles profiles, BmsControllerSlot slot)
    {
        var inventory = Capture?.SnapshotDevices() ?? [];
        if (Config.IdentifiedControllers.TryGetValue(slot, out var id) && inventory.Any(device => device.Id == id))
            return id;
        var selected = profiles.GetFirmware(slot).Identity;
        var matches = inventory.Select(device => (device.Id, Priority: selected.MatchPriority(device)))
            .Where(match => match.Priority >= 0).OrderByDescending(match => match.Priority).Take(2).ToArray();
        if (matches.Length == 0 || (matches.Length == 2 && matches[0].Priority == matches[1].Priority))
            return null;
        var candidate = inventory.Single(device => device.Id == matches[0].Id);
        var indistinguishable = profiles.Controllers.SelectMany(controller => controller.Value.Firmware.Select(mode =>
            (Slot: new BmsControllerSlot(controller.Key, mode.Key), Priority: mode.Value.Identity.MatchPriority(candidate))))
            .Any(mode => mode.Slot != slot && mode.Priority >= matches[0].Priority);
        return indistinguishable ? null : matches[0].Id;
    }

    protected static IEnumerable<BmsControllerSlot> Slots(BmsControllerProfiles profiles) => profiles.Controllers
        .SelectMany(controller => controller.Value.Firmware.Keys.Select(mode => new BmsControllerSlot(controller.Key, mode)));

    protected static LocalisableString ProfileName(BmsControllerProfiles profiles, BmsControllerSlot slot)
    {
        var profile = profiles.Controllers[slot.ControllerId];
        var name = profile.Name is { } storedName ? (LocalisableString)storedName : BmsStrings.ControllerUnnamed;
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

    protected static LocalisableString ActionName(BmsAction action) => action.GetLocalisableDescription();
}
