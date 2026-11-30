using System;
using System.Collections.Generic;
using System.Linq;
using osu.Framework.Input.Bindings;
using osu.Framework.Graphics;
using osu.Framework.Platform;
using osu.Game.Rulesets.BmsRuleset.BmsParser;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Configuration;
using osu.Framework.Input.StateChanges.Events;
using osu.Framework.Input.States;
using osu.Game.Rulesets.BmsRuleset.UI.Gameplay;
using osu.Game.Input.Bindings;
using osu.Game.Rulesets.Mods;
using osu.Game.Rulesets.UI;
using static osu.Game.Input.Handlers.ReplayInputHandler;

namespace osu.Game.Rulesets.BmsRuleset.IO.Input;

/// <summary>
///     Input manager for native BMS actions.
/// </summary>
public partial class BmsInputManager(RulesetInfo ruleset, int variant)
    : RulesetInputManager<BmsAction>(ruleset, variant, SimultaneousBindingMode.Unique)
{
    private IBmsActionProducer[] actionProducers = [];
    private IBmsActionFilter[] actionFilters = [];

    internal BmsPlayfield? ControllerPlayfield { get; set; }
    internal double? ControllerActionTime { get; private set; }
    internal BmsControllerTimingAdjustment? LastTimingAdjustment { get; private set; }
    internal long AdjustedControllerActions { get; private set; }
    internal double LargestControllerAdjustment { get; private set; }
    private double lastActionTime = double.NegativeInfinity;
    private readonly BmsLayoutVariant controllerVariant = (BmsLayoutVariant)variant;
    private BmsControllerGameplay? controllers;
    private BmsRulesetConfigManager? controllerConfig;
    private string? profileSetting;
    private bool attemptedCapture;

    internal void MaintainControllers(IWindow? window, BmsRulesetConfigManager? config, bool active)
    {
        if (!active || !UseParentInput || config?.Get<bool>(BmsRulesetSetting.ControllerSupportEnabled) != true)
        {
            StopControllers();
            attemptedCapture = false;
            return;
        }

        var setting = config.Get<string>(BmsRulesetSetting.ControllerProfilesV2);
        if (!ReferenceEquals(profileSetting, setting))
        {
            StopControllers();
            attemptedCapture = false;
        }

        if (attemptedCapture)
            return;

        attemptedCapture = true;
        lastActionTime = double.NegativeInfinity;
        controllerConfig = config;
        var profiles = config.GetControllerProfiles();
        profileSetting = config.Get<string>(BmsRulesetSetting.ControllerProfilesV2);
        if (profiles != null && !profiles.IsExplicitlyUnassigned(controllerVariant)
            && profiles.Setups.Any(setup => setup.Variant == controllerVariant)
            && BmsControllerCapture.TryStart(window) is { } capture)
            controllers = new BmsControllerGameplay(capture, profiles, controllerVariant, this);
    }

    internal void StopControllers()
    {
        controllers?.Dispose();
        controllers = null;
    }

    internal bool AllowsControllerAction(BmsAction action) => allowPhysicalAction(action);

    internal void DispatchControllerAction(ulong captured, double converted, BmsAction action, bool pressed)
    {
        var now = Time.Current;
        var consolidated = ControllerPlayfield?.LastJudgementFrame ?? double.NegativeInfinity;
        // A replay at the closed checkpoint would receive input before automatic judgements at that time.
        var afterCheckpoint = consolidated <= now ? Math.BitIncrement(consolidated) : now;
        var earliest = Math.Max(afterCheckpoint, Math.Min(now, lastActionTime));
        var applied = Math.Clamp(converted, earliest, Math.Max(now, earliest));
        if (applied != converted)
        {
            var cause = converted > now ? BmsControllerTimingCause.AfterFrame
                : consolidated >= lastActionTime ? BmsControllerTimingCause.ConsolidatedFrame : BmsControllerTimingCause.PreviousAction;
            LastTimingAdjustment = new(captured, converted, applied, cause);
            AdjustedControllerActions++;
            LargestControllerAdjustment = Math.Max(LargestControllerAdjustment, Math.Abs(applied - converted));
        }

        ControllerActionTime = applied;
        try
        {
            if (pressed)
                KeyBindingContainer.TriggerPressed(action);
            else
                KeyBindingContainer.TriggerReleased(action);
        }
        finally
        {
            ControllerActionTime = null;
        }
    }

    internal void ConfigureInputMods(IReadOnlyList<Mod> mods)
    {
        actionProducers = mods.OfType<IBmsActionProducer>().ToArray();
        actionFilters = mods.OfType<IBmsActionFilter>().ToArray();
    }

    protected override void Update()
    {
        base.Update();
        if (controllers != null && (!UseParentInput || Clock.Rate < 0 ||
            !controllers.Update(Time.Current, Clock.Rate, controllerConfig!.IdentifiedControllers)))
            StopControllers();
        foreach (var producer in actionProducers)
            producer.UpdateActions(Time.Current);
    }

    public override void HandleInputStateChange(InputStateChangeEvent inputStateChange)
    {
        if (actionFilters.Length > 0 && inputStateChange is ReplayStateChangeEvent<BmsAction> replay)
        {
            foreach (var action in replay.ReleasedActions)
                if (allowReplayAction(action)) KeyBindingContainer.TriggerReleased(action);
            foreach (var action in replay.PressedActions)
                if (allowReplayAction(action)) KeyBindingContainer.TriggerPressed(action);
            return;
        }
        base.HandleInputStateChange(inputStateChange);
    }

    private bool allowReplayAction(BmsAction action)
    {
        foreach (var filter in actionFilters)
            if (!filter.AllowReplayAction(action)) return false;
        return true;
    }

    private bool allowPhysicalAction(BmsAction action)
    {
        foreach (var filter in actionFilters)
            if (!filter.AllowPhysicalAction(action)) return false;
        return true;
    }

    protected override KeyBindingContainer<BmsAction> CreateKeyBindingContainer(RulesetInfo info, int layout, SimultaneousBindingMode mode)
        => new BmsKeyBindingContainer(info, layout, mode, this);

    private sealed partial class BmsKeyBindingContainer(RulesetInfo info, int layout, SimultaneousBindingMode mode, BmsInputManager owner)
        : RulesetKeyBindingContainer(info, layout, mode)
    {
        protected override Drawable PropagatePressed(IEnumerable<Drawable> drawables, InputState state, BmsAction pressed,
                                                     float scrollAmount = 0, bool isPrecise = false, bool repeat = false)
        {
            if ((owner.controllers != null || owner.ControllerActionTime.HasValue) && !PressedActions.Contains(pressed))
                owner.lastActionTime = owner.ControllerActionTime ?? owner.Time.Current;
            return base.PropagatePressed(drawables, state, pressed, scrollAmount, isPrecise, repeat);
        }

        protected override void PropagateReleased(IEnumerable<Drawable> drawables, InputState state, BmsAction released)
        {
            if (owner.controllers == null && !owner.ControllerActionTime.HasValue)
            {
                base.PropagateReleased(drawables, state, released);
                return;
            }

            if (owner.controllers?.Holds(released) == true)
                return;

            var wasPressed = PressedActions.Contains(released);
            base.PropagateReleased(drawables, state, released);
            if (wasPressed && !PressedActions.Contains(released))
                owner.lastActionTime = owner.ControllerActionTime ?? owner.Time.Current;
        }

        protected override void ReloadMappings(IQueryable<RealmKeyBinding> mappings)
        {
            base.ReloadMappings(mappings);
            // Suppress physical sources before they change the framework's shared pressed-action state.
            KeyBindings = KeyBindings.Where(binding => owner.allowPhysicalAction(binding.GetAction<BmsAction>())).ToArray();
        }
    }
}

internal enum BmsControllerTimingCause
{
    ConsolidatedFrame,
    PreviousAction,
    AfterFrame,
}

internal readonly record struct BmsControllerTimingAdjustment(ulong Captured, double Converted, double Applied, BmsControllerTimingCause Cause);
