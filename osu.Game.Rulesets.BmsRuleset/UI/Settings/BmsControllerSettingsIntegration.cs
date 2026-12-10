using System;
using System.Linq;
using HarmonyLib;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Input.Handlers;
using osu.Framework.Localisation;
using osu.Game.Overlays.Settings;
using osu.Game.Overlays.Settings.Sections;
using osu.Game.Overlays.Settings.Sections.Input;
using osu.Game.Rulesets.BmsRuleset.BmsParser;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Configuration;
using osu.Game.Rulesets.BmsRuleset.Localisation;

namespace osu.Game.Rulesets.BmsRuleset.UI.Settings;

internal static partial class BmsControllerSettingsIntegration
{
    internal static bool Available { get; private set; }

    internal static void Install()
    {
        var harmony = new Harmony("osu.Game.Rulesets.BmsRuleset.ControllerSettings");
        try
        {
            var input = AccessTools.DeclaredMethod(typeof(InputSection), "load", [typeof(osu.Framework.Platform.GameHost), typeof(OsuGameBase)]);
            var bindings = AccessTools.DeclaredMethod(typeof(RulesetBindingsSection), "load", []);
            var rulesetField = AccessTools.DeclaredField(typeof(RulesetBindingsSection), "ruleset");
            if (input?.ReturnType != typeof(void) || bindings?.ReturnType != typeof(void) || rulesetField?.FieldType != typeof(RulesetInfo))
            {
                BmsLogger.Log("Native BMS/PMS controller settings are unavailable in this client's settings panels.");
                return;
            }

            harmony.Patch(input, postfix: new HarmonyMethod(typeof(BmsControllerSettingsIntegration), nameof(addDevice)));
            harmony.Patch(bindings, postfix: new HarmonyMethod(typeof(BmsControllerSettingsIntegration), nameof(groupBindings)));
            Available = true;
        }
        catch (Exception exception)
        {
            try { harmony.UnpatchAll(harmony.Id); }
            catch (Exception unpatchError) { BmsLogger.Error(unpatchError, "Failed to remove the BMS controller settings patches."); }
            fail(exception);
        }
    }

    private static void addDevice(InputSection __instance)
    {
        if (!Available)
            return;
        try
        {
            var device = new DeviceSubsection(new SettingsToggle());
            var flow = (FillFlowContainer)AccessTools.Field(typeof(SettingsSection), "FlowContent").GetValue(__instance)!;
            var siblings = flow.Children.OrderBy(flow.GetLayoutPosition).ToArray();
            var joystick = Array.FindIndex(siblings, child => child is JoystickSettings);
            flow.Add(device);
            if (joystick >= 0)
            {
                for (var i = 0; i < siblings.Length; i++)
                    flow.SetLayoutPosition(siblings[i], i);
                flow.SetLayoutPosition(device, joystick + 0.5f);
            }
        }
        catch (Exception exception) { fail(exception); }
    }

    private static void groupBindings(RulesetBindingsSection __instance, RulesetInfo ___ruleset)
    {
        if (!Available || ___ruleset.ShortName != Constant.SHORT_NAME)
            return;

        var original = __instance.Children.ToArray();
        var keyboard = new BindingGroup(BmsStrings.ControllerKeyboard, initiallyExpanded: true);
        var controller = new BindingGroup(BmsStrings.ControllerGroup, initiallyExpanded: false);
        var moved = false;
        try
        {
            if (original.Length != BmsKeyBindingConfiguration.AvailableVariants.Count() || original.Any(drawable => drawable is not VariantBindingsSubsection))
                throw new InvalidOperationException("The BMS binding variants are not in their expected locations.");

            controller.Body.AddRange(BmsKeyBindingConfiguration.AvailableVariants.Select(variant =>
                new BmsControllerVariantSettings((BmsLayoutVariant)variant, controller)));
            __instance.Clear(false);
            moved = true;
            keyboard.Body.AddRange(original);
            __instance.AddRange([keyboard, controller]);
        }
        catch (Exception exception)
        {
            if (moved)
            {
                keyboard.Body.Clear(false);
                __instance.Clear();
                __instance.AddRange(original);
            }
            fail(exception);
        }
    }

    private static void fail(Exception exception)
    {
        Available = false;
        BmsLogger.Error(exception, "Native BMS/PMS controller settings are unavailable.");
    }

    private sealed partial class DeviceSubsection : InputSubsection
    {
        protected override LocalisableString Header => BmsStrings.ControllerDevice;

        internal DeviceSubsection(SettingsToggle toggle)
            : base(toggle)
        {
            Add(new BmsControllerDeviceSettings(toggle.Enabled));
        }
    }

    // InputSubsection binds its header to a handler. This adapter is only used by the settings panel.
    private sealed class SettingsToggle : InputHandler
    {
        internal SettingsToggle() => Enabled.Value = false;
        public override bool IsActive => false;
    }

    internal sealed partial class BindingGroup : FillFlowContainer, IFilterable
    {
        internal readonly FillFlowContainer Body = new() { RelativeSizeAxes = Axes.X, AutoSizeAxes = Axes.Y, Direction = FillDirection.Vertical };
        internal event Action? Collapsed;
        internal event Action? Expanded;
        private readonly LocalisableString title;
        private bool expanded;
        private bool searching;

        internal BindingGroup(LocalisableString title, bool initiallyExpanded)
        {
            this.title = title;
            expanded = initiallyExpanded;
            RelativeSizeAxes = Axes.X;
            AutoSizeAxes = Axes.Y;
            Direction = FillDirection.Vertical;
            Children =
            [
                new SettingsButtonV2 { Text = title, Height = 42, Action = toggle },
                Body,
            ];
            updateExpansion();
        }

        private void toggle()
        {
            expanded = !expanded;
            if (!expanded)
                Collapsed?.Invoke();
            else
                Expanded?.Invoke();
            updateExpansion();
        }

        private void updateExpansion() => Body.Alpha = expanded || searching ? 1 : 0;

        public System.Collections.Generic.IEnumerable<LocalisableString> FilterTerms => [title];
        public bool MatchingFilter { set => Alpha = value ? 1 : 0; }
        public bool FilteringActive
        {
            set
            {
                searching = value;
                updateExpansion();
            }
        }
    }
}
