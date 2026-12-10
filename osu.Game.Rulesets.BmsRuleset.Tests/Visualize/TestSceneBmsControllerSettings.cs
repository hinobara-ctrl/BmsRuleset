#nullable enable
using System;
using System.Collections.Immutable;
using System.Linq;
using NUnit.Framework;
using osu.Framework.Allocation;
using osu.Framework.Extensions;
using osu.Framework.Graphics.Containers;
using osu.Framework.Input.Handlers;
using osu.Framework.Input.StateChanges;
using osu.Framework.Platform;
using osu.Framework.Testing;
using osu.Game.Input.Bindings;
using osu.Game.Graphics.UserInterfaceV2;
using osu.Game.Overlays;
using osu.Game.Overlays.Dialog;
using osu.Game.Overlays.Settings;
using osu.Game.Overlays.Settings.Sections;
using osu.Game.Overlays.Settings.Sections.Input;
using osu.Game.Rulesets.BmsRuleset.BmsParser;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Configuration;
using osu.Game.Rulesets.BmsRuleset.IO.Input;
using osu.Game.Rulesets.BmsRuleset.Localisation;
using osu.Game.Rulesets.BmsRuleset.Tests.Normal.Gameplay.Input;
using osu.Game.Rulesets.BmsRuleset.UI.Settings;
using osu.Game.Tests.Visual;

namespace osu.Game.Rulesets.BmsRuleset.Tests.Visualize;

[HeadlessTest]
[NonParallelizable]
public partial class TestSceneBmsControllerSettings : OsuGameTestScene
{
    [Test]
    public void InsertsADeviceAndSeparatesBothGroupsInsideTheNativeBindingPanel()
    {
        AddUntilStep("native settings loaded", () => Game.Settings.IsLoaded);
        AddStep("open native input settings", () => Game.Settings.Show());
        AddUntilStep("native controller device loads", () => Game.Settings.ChildrenOfType<BmsControllerDeviceSettings>().SingleOrDefault()?.IsLoaded == true);
        AddAssert("the BMS device uses the native InputSubsection header", () => nativeDevice() != null);
        AddStep("scroll to the native controller header", () => Game.Settings.SectionsContainer.ScrollTo(nativeDevice()!));
        AddUntilStep("the native header is off and its body is folded", () => !headerSwitch().Current.Value
            && device().Parent is { Alpha: 0, DrawHeight: 0 });
        AddStep("check the native device header and enable from its indicator", () =>
        {
            var indicator = headerSwitch();
            Assert.That((indicator.Width, indicator.Height), Is.EqualTo((15f, 22f)));
            Assert.That(nativeDevice()!.ChildrenOfType<osu.Game.Graphics.Sprites.OsuSpriteText>().Any(text =>
                text.Text.ToString() == "Device: BMS / PMS Controller" && text.Font.Equals(osu.Game.Graphics.OsuFont.Style.Heading2)), Is.True);
            Assert.That(device().ChildrenOfType<SettingsCheckbox>(), Is.Empty);
            indicator.Current.Value = true;
        });
        AddUntilStep("the monitor appears after native expansion", () => device().Parent is { Alpha: 1, DrawHeight: > 0 }
            && device().ChildrenOfType<SettingsButtonV2>().Any(button => button.Text.ToString() == BmsStrings.ControllerMonitor.ToString()));
        AddAssert("the header updates the ruleset setting", () => ((BmsRulesetConfigManager)Game.Dependencies.Get<IRulesetConfigCache>()
            .GetConfigFor(new BmsRuleset())!).Get<bool>(BmsRulesetSetting.ControllerSupportEnabled));
        AddStep("switch the native device off", () => headerSwitch().Current.Value = false);
        AddUntilStep("the native body collapses again", () => !headerSwitch().Current.Value && device().Parent is { Alpha: 0, DrawHeight: 0 });

        KeyBindingPanel panel = null!;
        AddStep("open the conventional binding panel", () =>
        {
            panel = Game.Settings.ChildrenOfType<KeyBindingPanel>().Single();
            panel.Show();
        });
        AddUntilStep("both groups appear", () => panel.ChildrenOfType<BmsControllerSettingsIntegration.BindingGroup>().Count() == 2);
        AddStep("check the native and controller variants", () =>
        {
            var bms = panel.ChildrenOfType<RulesetBindingsSection>().Single(section =>
                section.Children.OfType<BmsControllerSettingsIntegration.BindingGroup>().Any());
            var groups = bms.Children.OfType<BmsControllerSettingsIntegration.BindingGroup>().ToArray();
            Assert.That(groups.Select(group => group.FilterTerms.Single()), Is.EqualTo(new[]
            {
                BmsStrings.ControllerKeyboard, BmsStrings.ControllerGroup,
            }));
            Assert.That(groups[0].Body.Children.OfType<VariantBindingsSubsection>().Count(), Is.EqualTo(8));
            Assert.That(groups[1].Body.Children.OfType<BmsControllerVariantSettings>().Count(), Is.EqualTo(8));
            Assert.That(panel.ChildrenOfType<RulesetBindingsSection>().Where(section => section != bms)
                .SelectMany(section => section.Children).OfType<BmsControllerSettingsIntegration.BindingGroup>(), Is.Empty);

            Assert.That(groups[0].Body.Alpha, Is.EqualTo(1));
            Assert.That(groups[1].Body.Alpha, Is.Zero);
            ((SettingsButtonV2)groups[1].Children[0]).Action();
            Assert.That(groups[0].Body.Alpha, Is.EqualTo(1));
            Assert.That(groups[1].Body.Alpha, Is.EqualTo(1));
            ((SettingsButtonV2)groups[0].Children[0]).Action();
            Assert.That(groups[0].Body.Alpha, Is.Zero);
            Assert.That(groups[1].Body.Alpha, Is.EqualTo(1));
        });
        AddStep("search for a variant", () => panel.ChildrenOfType<SettingsSearchTextBox>().Single().Current.Value = "DP 9K");
        AddUntilStep("BMS search result stays available", () => panel.ChildrenOfType<BmsControllerVariantSettings>()
            .Count(section => section.IsPresent) > 0);
        AddStep("close binding settings", panelHide);
        void panelHide() => panel.State.Value = Visibility.Hidden;
        BmsControllerDeviceSettings device() => Game.Settings.ChildrenOfType<BmsControllerDeviceSettings>().Single();
        InputSubsection? nativeDevice() => Game.Settings.ChildrenOfType<InputSubsection>()
            .SingleOrDefault(section => section.ChildrenOfType<BmsControllerDeviceSettings>().Any());
        SwitchButton headerSwitch() => nativeDevice()!.ChildrenOfType<SwitchButton>().Single(indicator => !indicator.ExpandOnCurrent);
    }

    private BmsControllerSdlCaptureTest.FrameworkWindow? virtualWindow;
    private GameHost? testHost;
    private IWindow? originalWindow;
    private ImmutableArray<InputHandler>? originalHandlers;

    [TearDown]
    public void RestoreTestWindow()
    {
        if (testHost != null)
        {
            typeof(GameHost).GetProperty(nameof(GameHost.Window))!.SetValue(testHost, originalWindow);
            if (originalHandlers is { } handlers)
                typeof(GameHost).GetProperty(nameof(GameHost.AvailableInputHandlers))!.SetValue(testHost, handlers);
            originalHandlers = null;
            testHost = null;
        }
        virtualWindow?.Dispose();
        virtualWindow = null;
    }

    [Test]
    public void NativePanelSavesOneControllerAndCancelsAnotherCaptureImmediately()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Ignore("This scenario uses the native Windows SDL fixture.");

        KeyBindingPanel panel = null!;
        BmsControllerVariantSettings seven = null!;
        BmsRulesetConfigManager config = null!;
        Guid setupId = default;
        BmsControllerSlot slot = default;
        uint selected = 0;
        uint other = 0;

        AddUntilStep("settings loaded", () => Game.Settings.IsLoaded);
        AddStep("install two real SDL virtual joysticks for the scene", () =>
        {
            virtualWindow = new BmsControllerSdlCaptureTest.FrameworkWindow();
            selected = (uint)virtualWindow.AttachJoystick();
            other = (uint)virtualWindow.AttachJoystick();
            testHost = Game.Dependencies.Get<GameHost>();
            originalWindow = testHost.Window;
            typeof(GameHost).GetProperty(nameof(GameHost.Window))!.SetValue(testHost, virtualWindow.Window);
            config = (BmsRulesetConfigManager)Game.Dependencies.Get<IRulesetConfigCache>().GetConfigFor(new BmsRuleset())!;
            using var capture = BmsControllerCapture.TryStart(virtualWindow.Window)!;
            var pad = capture.SnapshotDevices().Single(device => device.Id == selected);
            slot = new BmsControllerSlot(Guid.NewGuid(), Guid.NewGuid());
            setupId = Guid.NewGuid();
            Assert.That(config.TryUpdateControllerProfiles(_ => new(new()
            {
                [slot.ControllerId] = new("Test controller", new()
                {
                    [slot.FirmwareId] = new(new(pad.Model, Axes: pad.Axes, Buttons: pad.Buttons), [new(BmsControllerScratchKind.Analog, 0)]),
                }),
            }, [new(setupId, BmsLayoutVariant.Bme7K, [slot], [], [])], new()
            {
                [BmsLayoutVariant.Bme7K] = setupId,
            })), Is.True);
            config.IdentifiedControllers[slot] = selected;
            config.SetValue(BmsRulesetSetting.ControllerSupportEnabled, true);
        });
        AddStep("open native key binding panel", () =>
        {
            Game.Settings.Show();
            panel = Game.Settings.ChildrenOfType<KeyBindingPanel>().Single();
            panel.Show();
        });
        AddUntilStep("controller group exists", () => panel.ChildrenOfType<BmsControllerSettingsIntegration.BindingGroup>()
            .Any(group => group.FilterTerms.Single().ToString() == "Controller"));
        AddStep("expand controller layouts and scroll to 7K", () =>
        {
            var group = panel.ChildrenOfType<BmsControllerSettingsIntegration.BindingGroup>().Single(candidate => candidate.FilterTerms.Single().ToString() == "Controller");
            ((SettingsButtonV2)group.Children[0]).Action();
            seven = group.Body.Children.OfType<BmsControllerVariantSettings>().ElementAt(2);
            panel.SectionsContainer.ScrollTo(seven);
        });
        AddUntilStep("available action renders", () => bindingButton(BmsStrings.ActionKey1)?.IsLoaded == true);
        AddStep("press both devices with the same button", () =>
        {
            bindingButton(BmsStrings.ActionKey1)!.Action();
            virtualWindow!.SetButton(other, 0, true);
            Assert.That(virtualWindow.ReadStandardInput().OfType<JoystickButtonInput>().Single().Entries.Single().IsPressed, Is.True);
            virtualWindow.SetButton(selected, 0, true);
            Assert.That(virtualWindow.ReadStandardInput().OfType<JoystickButtonInput>(), Is.Empty);
        });
        AddUntilStep("the selected controller's raw button saves the profile", () =>
            config.GetControllerProfiles()!.Setups.Single(setup => setup.Id == setupId).Buttons
                .SequenceEqual(new[] { new BmsControllerButtonBinding(0, 0, BmsAction.Key1) }));
        AddAssert("the assignment and its clear control occupy one row", () =>
        {
            var row = bindingRow(BmsAction.Key1);
            var caption = row.ChildrenOfType<FormFieldCaption>().Single();
            return row.Assign.Text.ToString() == "BUTTON 1" && row.ClearBinding is { } clear
                && row.Assign.Parent == clear.Parent && clear.TooltipText.ToString() == "Clear Key 1"
                && caption.ScreenSpaceDrawQuad.Centre.X < row.Assign.ScreenSpaceDrawQuad.Centre.X;
        });

        AddStep("complete the release and close during another capture", () =>
        {
            virtualWindow!.SetButton(selected, 0, false);
            Assert.That(virtualWindow.ReadStandardInput().OfType<JoystickButtonInput>(), Is.Empty);
            bindingButton(BmsStrings.ActionKey2)!.Action();
            virtualWindow.SetButton(selected, 1, true);
            Assert.That(virtualWindow.ReadStandardInput().OfType<JoystickButtonInput>(), Is.Empty);
            panel.Hide();
            Assert.That(panel.State.Value, Is.EqualTo(Visibility.Hidden));
            virtualWindow.SetButton(selected, 1, false);
            Assert.That(virtualWindow.ReadStandardInput().OfType<JoystickButtonInput>(), Is.Empty);
            virtualWindow.SetButton(other, 0, false);
            Assert.That(virtualWindow.ReadStandardInput().OfType<JoystickButtonInput>().Single().Entries.Single().IsPressed, Is.False);
        });
        AddAssert("closing left the second action unassigned", () =>
            config.GetControllerProfiles()!.Setups.Single(setup => setup.Id == setupId).Buttons.Length == 1);
        AddStep("reopen and assign the existing increase scroll speed action", () =>
        {
            panel.Show();
            bindingButton(BmsStrings.ActionIncreaseScrollSpeed)!.Action();
            virtualWindow!.SetButton(selected, 2, true);
            Assert.That(virtualWindow.ReadStandardInput().OfType<JoystickButtonInput>(), Is.Empty);
        });
        AddUntilStep("the auxiliary action is stored separately", () =>
            config.GetControllerProfiles()!.Setups.Single(setup => setup.Id == setupId).Buttons
                .Contains(new BmsControllerButtonBinding(0, 2, BmsAction.IncreaseScrollSpeed)));
        AddStep("load a legacy digital binding on a disk with no selected type", () =>
        {
            virtualWindow!.SetButton(selected, 2, false);
            Assert.That(virtualWindow.ReadStandardInput().OfType<JoystickButtonInput>(), Is.Empty);
            setDisk(new(BmsControllerScratchKind.None));
            Assert.That(config.TryUpdateControllerProfiles(profiles =>
            {
                var setup = profiles.Setups.Single();
                return profiles with { Setups = [setup with { Buttons = [.. setup.Buttons, new(0, 3, BmsAction.ScratchReverse)] }] };
            }), Is.True);
        });
        AddStep("ask for a scratch binding without choosing a type", () => bindingButton(BmsStrings.ActionScratch)!.Action());
        AddAssert("an unspecified type shows instructions and preserves the legacy button", () => statusContains("set Scratch type to Analog or Digital")
            && virtualWindow!.UpdateSubscriptions == 0 && config.GetControllerProfiles()!.Setups.Single().Buttons
                .Contains(new BmsControllerButtonBinding(0, 3, BmsAction.ScratchReverse)));
        AddStep("explicitly choose Digital", () => setDisk(new(BmsControllerScratchKind.Digital)));
        AddStep("digital scratch still captures a button", () =>
        {
            bindingButton(BmsStrings.ActionScratchReverse, BmsStrings.ControllerButton(4))!.Action();
            virtualWindow!.SetButton(selected, 4, true);
            Assert.That(virtualWindow.ReadStandardInput().OfType<JoystickButtonInput>(), Is.Empty);
        });
        AddUntilStep("digital capture saves a button without saving an axis", () =>
            config.GetControllerProfiles()!.Setups.Single() is { Scratch.Length: 0 } setup
            && setup.Buttons.Contains(new BmsControllerButtonBinding(0, 4, BmsAction.ScratchReverse)));
        AddStep("clear the digital button and select Analog without an axis", () =>
        {
            virtualWindow!.SetButton(selected, 4, false);
            Assert.That(virtualWindow.ReadStandardInput().OfType<JoystickButtonInput>(), Is.Empty);
            Assert.That(virtualWindow.UpdateSubscriptions, Is.Zero);
            bindingRow(BmsAction.ScratchReverse).ClearBinding!.Action();
            setDisk(new(BmsControllerScratchKind.Analog));
        });
        AddStep("ask for an analog scratch binding before selecting an axis", () => bindingButton(BmsStrings.ActionScratchReverse)!.Action());
        AddAssert("the panel explains where to pick the axis and calibrate", () => statusContains("select the disk’s axis")
            && virtualWindow!.UpdateSubscriptions == 0 && config.GetControllerProfiles()!.Setups.Single().Scratch.Length == 0);
        AddStep("return to Device settings", openDeviceSettings);
        AddUntilStep("the unassigned axis editor is visible", () => deviceSettings().ChildrenOfType<SettingsDropdown<int>>()
            .Any(choice => choice.LabelText.ToString() == "Scratch axis" && choice.Current.Value == -1));
        AddStep("select the first physical axis in Device settings", () =>
            deviceSettings().ChildrenOfType<SettingsDropdown<int>>().Single(choice => choice.LabelText.ToString() == "Scratch axis").Current.Value = 0);
        AddAssert("the physical axis is stored on the disk", () => config.GetControllerProfiles()!.GetFirmware(slot).Disks[0].Axis == 0);
        AddStep("return to the controller's binding rows", panelShow);
        AddStep("bind Reverse Scratch to the configured but uncalibrated axis", () =>
        {
            virtualWindow!.SetAxis((SDL.SDL_JoystickID)selected, 0, 3902);
            virtualWindow.ReadStandardInput();
            bindingButton(BmsStrings.ActionScratchReverse)!.Action();
            var profiles = config.GetControllerProfiles()!;
            Assert.That(profiles.Setups.Single().Scratch, Is.EqualTo(new[] { new BmsControllerScratchBinding(0, 0, BmsAction.Scratch) }));
            Assert.That(profiles.GetFirmware(slot).Disks[0].Period, Is.Null);
            Assert.That(profiles.GetFirmware(slot).Disks[0].UnitsPerTurn, Is.Null);
            Assert.That(virtualWindow.UpdateSubscriptions, Is.Zero, "Analog binding must not open a button capture");
        });
        AddUntilStep("both rows show Axis 1 and the panel explains how to calibrate", () =>
            bindingButton(BmsStrings.ActionScratch, BmsStrings.ControllerAxis(1)) != null
            && bindingButton(BmsStrings.ActionScratchReverse, BmsStrings.ControllerAxis(1)) != null
            && statusContains("full-range circular SDL axis"));
        AddStep("return to Device settings for calibration", openDeviceSettings);
        AddStep("open advanced controller settings", () => deviceSettings().ChildrenOfType<SettingsButtonV2>()
            .Single(control => control.Text.ToString() == BmsStrings.ControllerAdvanced.ToString()).Action());
        AddUntilStep("the period editor is available", () => numberBox(BmsStrings.ControllerPeriod) != null);
        AddStep("supply a verified period", () => numberBox(BmsStrings.ControllerPeriod)!.Current.Value = 65536);
        AddUntilStep("the units field is available", () => numberBox(BmsStrings.ControllerUnitsPerTurn) != null);
        AddStep("supply measured units per turn without rewriting the binding", () => numberBox(BmsStrings.ControllerUnitsPerTurn)!.Current.Value = 65536);
        AddAssert("calibration preserves the shared scratch binding", () => config.GetControllerProfiles()!.GetFirmware(slot).Disks[0].IsCalibrated
            && config.GetControllerProfiles()!.Setups.Single().Scratch.SequenceEqual(new[] { new BmsControllerScratchBinding(0, 0, BmsAction.Scratch) }));
        AddStep("return to the controller's binding rows", panelShow);
        AddStep("bind the calibrated disk while the physical axis rests away from zero", () =>
        {
            virtualWindow!.SetAxis((SDL.SDL_JoystickID)selected, 0, 16001);
            Assert.That(virtualWindow.ReadStandardInput().OfType<JoystickAxisInput>(), Is.Not.Empty);
            bindingButton(BmsStrings.ActionScratch, BmsStrings.ControllerAxis(1))!.Action();
            Assert.That(virtualWindow.ReadStandardInput(), Is.Empty);
            Assert.That(config.GetControllerProfiles()!.Setups.Single(setup => setup.Id == setupId).Scratch,
                Is.EqualTo(new[] { new BmsControllerScratchBinding(0, 0, BmsAction.Scratch) }));
        });
        AddUntilStep("both analog directions and their clear controls explain the shared assignment", () =>
            new[] { bindingRow(BmsAction.Scratch), bindingRow(BmsAction.ScratchReverse) }.All(row =>
                row.Assign.TooltipText.ToString() == "Scratch and Reverse Scratch share this analog axis. Assigning or clearing either direction changes both."
                && row.ClearBinding?.TooltipText.ToString() == row.Assign.TooltipText.ToString()));
        AddStep("choose Unassigned for the previously configured 7K layout", () =>
            seven.ChildrenOfType<SettingsDropdown<BmsControllerSlot>>().Single().Current.Value = default);
        AddAssert("7K stores an explicit disable while preserving its binding and calibration", () =>
        {
            var profiles = config.GetControllerProfiles()!;
            Assert.That(profiles.Selected.TryGetValue(BmsLayoutVariant.Bme7K, out var selectedId), Is.True);
            Assert.That(selectedId, Is.EqualTo(Guid.Empty));
            Assert.That(profiles.Setups.Single().Buttons, Has.Length.EqualTo(2));
            Assert.That(profiles.Setups.Single().Scratch.Single().Action, Is.EqualTo(BmsAction.Scratch));
            Assert.That(profiles.GetFirmware(slot).Disks[0].UnitsPerTurn, Is.EqualTo(65536));
            return true;
        });
        AddStep("restore the same physical profile", () =>
            seven.ChildrenOfType<SettingsDropdown<BmsControllerSlot>>().Single().Current.Value = slot);
        AddAssert("the original setup is selected again", () => config.GetControllerProfiles()!.Selected[BmsLayoutVariant.Bme7K] == setupId);
        AddStep("restore the conventional layout and keep the controller assignment", () =>
        {
            panel.Show();
            var keyboard = panel.ChildrenOfType<BmsControllerSettingsIntegration.BindingGroup>().Single(candidate => candidate.FilterTerms.Single().ToString() == "Keyboard");
            keyboard.Body.Children.OfType<VariantBindingsSubsection>().ElementAt(2).ChildrenOfType<ResetButton>().Single().Action();
            Assert.That(config.GetControllerProfiles()!.Setups.Single(setup => setup.Id == setupId).Buttons.Length, Is.EqualTo(2));
            Assert.That(config.GetControllerProfiles()!.Setups.Single(setup => setup.Id == setupId).Scratch, Has.Length.EqualTo(1));
        });
        AddStep("restore the controller layout and preserve conventional Realm bindings", () =>
        {
            string[] conventional() => Game.Realm.Run(store => store.All<RealmKeyBinding>().Where(binding => binding.RulesetName == Constant.SHORT_NAME)
                .AsEnumerable().Select(binding => $"{binding.ID}:{binding.KeyCombinationString}").Order().ToArray());
            var before = conventional();
            seven.ChildrenOfType<ResetButton>().Single().Action();
            Assert.That(config.GetControllerProfiles()!.Setups.Single(setup => setup.Id == setupId).Buttons, Is.Empty);
            Assert.That(conventional(), Is.EqualTo(before));
        });
        AddStep("begin a new binding before unplugging either controller", () => bindingRow(BmsAction.Key2).Assign.Action());
        AddUntilStep("the compact binding displays its pending state", () => bindingRow(BmsAction.Key2).Assign.Text.ToString() == "WAITING…");
        AddStep("disconnect the other virtual controller", () => virtualWindow!.DetachJoystick((SDL.SDL_JoystickID)other));
        AddAssert("an unrelated disconnect leaves the assignment pending", () => bindingRow(BmsAction.Key2).Assign.Text.ToString() == "WAITING…");
        AddStep("disconnect the selected controller", () => virtualWindow!.DetachJoystick((SDL.SDL_JoystickID)selected));
        AddUntilStep("disconnect clears the pending binding and unsubscribes capture", () =>
            bindingRow(BmsAction.Key2).Assign.Text.ToString() == "UNASSIGNED" && virtualWindow!.UpdateSubscriptions == 0);
        AddStep("close panels and restore the host", () => { panel.Hide(); Game.Settings.Hide(); RestoreTestWindow(); });

        BmsControllerBindingRow bindingRow(BmsAction action) => seven.ChildrenOfType<BmsControllerBindingRow>().Single(row => row.BoundAction == action);
        BmsControllerBindingRow.BindingBadge? bindingButton(osu.Framework.Localisation.LocalisableString action, osu.Framework.Localisation.LocalisableString? assignment = null) =>
            seven.ChildrenOfType<BmsControllerBindingRow>().FirstOrDefault(row => row.FilterTerms.First().ToString() == action.ToString()
                && row.Binding.ToString() == (assignment ?? BmsStrings.ControllerUnassigned).ToString())?.Assign;
        bool statusContains(string text) => seven.ChildrenOfType<osu.Game.Graphics.Sprites.OsuSpriteText>().Any(label => label.Text.ToString().Contains(text));
        BmsControllerDeviceSettings deviceSettings() => Game.Settings.ChildrenOfType<BmsControllerDeviceSettings>().Single();
        void openDeviceSettings()
        {
            panel.Hide();
            Game.Settings.Show();
            Game.Settings.SectionsContainer.ScrollTo(Game.Settings.ChildrenOfType<InputSubsection>()
                .Single(section => section.ChildrenOfType<BmsControllerDeviceSettings>().Any()));
        }
        void panelShow() => panel.Show();
        SettingsNumberBox? numberBox(osu.Framework.Localisation.LocalisableString label) => deviceSettings().ChildrenOfType<SettingsNumberBox>()
            .SingleOrDefault(box => box.LabelText.ToString() == label.ToString());
        void setDisk(BmsControllerDisk disk)
        {
            Assert.That(config.TryUpdateControllerProfiles(profiles =>
            {
                var controller = profiles.Controllers[slot.ControllerId];
                var mode = controller.Firmware[slot.FirmwareId];
                controller.Firmware[slot.FirmwareId] = mode with { Disks = [disk] };
                return profiles;
            }), Is.True);
        }
    }

    [TestCase(BmsLayoutVariant.Bms5KDouble, BmsAction.Key1, BmsAction.P2Key1)]
    [TestCase(BmsLayoutVariant.Bme7KDouble, BmsAction.Key1, BmsAction.P2Key1)]
    [TestCase(BmsLayoutVariant.Pms9KDouble, BmsAction.PmsKey1, BmsAction.P2PmsKey1)]
    public void DoublePlaySelectorsKeepTheirOwnSideAndRestoreHistoricalCompositions(BmsLayoutVariant variant, BmsAction p1Action, BmsAction p2Action)
    {
        KeyBindingPanel panel = null!;
        BmsRulesetConfigManager config = null!;
        BmsControllerVariantSettings controls = null!;
        var a = new BmsControllerSlot(Guid.NewGuid(), Guid.NewGuid());
        var b = new BmsControllerSlot(Guid.NewGuid(), Guid.NewGuid());
        var pms = variant == BmsLayoutVariant.Pms9KDouble;
        var separate = new BmsControllerSetup(Guid.NewGuid(), variant, [a, b], [new(0, 2, p1Action), new(1, 3, p2Action)], []);
        var shared = new BmsControllerSetup(Guid.NewGuid(), variant, [b], [new(0, 4, p1Action), new(0, 5, p2Action)], []);
        AddUntilStep("native settings are loaded", () => Game.Settings.IsLoaded);
        AddStep("open the native panel with both historical compositions", () =>
        {
            config = (BmsRulesetConfigManager)Game.Dependencies.Get<IRulesetConfigCache>().GetConfigFor(new BmsRuleset())!;
            Assert.That(config.TryUpdateControllerProfiles(_ => new(new()
            {
                [a.ControllerId] = new("a", new() { [a.FirmwareId] = new(new("a"), []) }),
                [b.ControllerId] = new("b", new()
                {
                    [b.FirmwareId] = new(new("b"), pms ? [] :
                        [new(BmsControllerScratchKind.Analog, 0, 65536, 720), new(BmsControllerScratchKind.None)]),
                }),
            }, [separate, shared], new() { [variant] = separate.Id })), Is.True);
            config.SetValue(BmsRulesetSetting.ControllerSupportEnabled, true);
            Game.Settings.Show();
            panel = Game.Settings.ChildrenOfType<KeyBindingPanel>().Single();
            panel.Show();
        });
        AddUntilStep("controller binding group exists", () => panel.ChildrenOfType<BmsControllerSettingsIntegration.BindingGroup>()
            .Any(group => group.FilterTerms.Single().ToString() == "Controller"));
        AddStep("show the DP variant in Controller", () =>
        {
            var group = panel.ChildrenOfType<BmsControllerSettingsIntegration.BindingGroup>().Single(candidate => candidate.FilterTerms.Single().ToString() == "Controller");
            ((SettingsButtonV2)group.Children[0]).Action();
            controls = group.Body.Children.OfType<BmsControllerVariantSettings>()
                .ElementAt(Array.IndexOf(BmsKeyBindingConfiguration.AvailableVariants.ToArray(), (int)variant));
            panel.SectionsContainer.ScrollTo(controls);
        });
        AddUntilStep("the side selectors show different profiles", () => sides().SequenceEqual(new[] { a, b }));
        AddAssert("controller actions use native captions and form backgrounds", () =>
            controls.ChildrenOfType<FormFieldCaption>().Any(caption => caption.Caption.ToString() == p1Action.GetLocalisableDescription().ToString())
            && controls.ChildrenOfType<FormControlBackground>().Any());
        AddStep("unassign P1", () => select(0, default));
        AddUntilStep("P2 stays displayed on the right with its original button", () => sides().SequenceEqual(new[] { default, b })
            && chosen().Player == 2 && chosen().Buttons.SequenceEqual(new[] { new BmsControllerButtonBinding(0, 3, p2Action) }));
        AddStep("restore P1", () => select(0, a));
        AddUntilStep("the two-device setup is recovered", () => sides().SequenceEqual(new[] { a, b }) && chosen().Id == separate.Id);
        AddStep("unassign P2", () => select(1, default));
        AddUntilStep("P1 stays displayed on the left with its original button", () => sides().SequenceEqual(new[] { a, default })
            && chosen().Player == 1 && chosen().Buttons.SequenceEqual(new[] { new BmsControllerButtonBinding(0, 2, p1Action) }));
        AddStep("unassign the remaining side", () => select(0, default));
        AddUntilStep("both sides are unassigned and the historical setups remain", () => sides().SequenceEqual(new BmsControllerSlot[2])
            && config.GetControllerProfiles()!.Selected[variant] == Guid.Empty
            && new[] { separate.Id, shared.Id }.All(id => config.GetControllerProfiles()!.Setups.Any(setup => setup.Id == id)));
        AddStep("select profile B on P2 again", () => select(1, b));
        AddUntilStep("only P2 is assigned again", () => sides().SequenceEqual(new[] { default, b }) && chosen().Player == 2);
        if (!pms)
        {
            AddStep("assign P2 Scratch using the SP controller's only calibrated disk", () =>
                controls.ChildrenOfType<BmsControllerBindingRow>().Single(row => row.BoundAction == BmsAction.P2Scratch
                    && row.Binding.ToString() == "Unassigned").Assign.Action());
            AddAssert("P2 Scratch saved disk zero instead of requesting a digital button", () =>
                chosen().Scratch.SequenceEqual(new[] { new BmsControllerScratchBinding(0, 0, BmsAction.P2Scratch) }));
            AddUntilStep("the binding row shows the first physical axis", () =>
                controls.ChildrenOfType<BmsControllerBindingRow>().Any(row => row.BoundAction == BmsAction.P2Scratch && row.Assign.Text.ToString() == "AXIS 1"));
        }
        AddStep("select the same physical profile on P1", () => select(0, b));
        AddUntilStep("one physical device covers both sides with its original two buttons", () => sides().SequenceEqual(new[] { b, b })
            && chosen().Id == shared.Id && chosen().Buttons.SequenceEqual(shared.Buttons));
        AddStep("close the panels", () => { panel.Hide(); Game.Settings.Hide(); });

        BmsControllerSlot[] sides() => controls.ChildrenOfType<SettingsDropdown<BmsControllerSlot>>().Select(choice => choice.Current.Value).ToArray();
        void select(int side, BmsControllerSlot slot) => controls.ChildrenOfType<SettingsDropdown<BmsControllerSlot>>().ElementAt(side).Current.Value = slot;
        BmsControllerSetup chosen()
        {
            var profiles = config.GetControllerProfiles()!;
            return profiles.Setups.Single(setup => setup.Id == profiles.Selected[variant]);
        }
    }

    [Test]
    public void ConnectedControllerIsRegisteredOnSelectionAndCanBeForgottenWhileConnected()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Ignore("This scenario uses native SDL.");
        BmsRulesetConfigManager config = null!;
        BmsControllerVariantSettings rules = null!;
        BmsControllerDeviceSettings device = null!;
        KeyBindingPanel panel = null!;
        BmsControllerSlot first = default;
        AddUntilStep("settings loaded", () => Game.Settings.IsLoaded);
        AddStep("connect a controller and show the monitor before registering", () =>
        {
            virtualWindow = new BmsControllerSdlCaptureTest.FrameworkWindow();
            virtualWindow.AttachJoystick(false);
            testHost = Game.Dependencies.Get<GameHost>();
            originalWindow = testHost.Window;
            typeof(GameHost).GetProperty(nameof(GameHost.Window))!.SetValue(testHost, virtualWindow.Window);
            config = (BmsRulesetConfigManager)Game.Dependencies.Get<IRulesetConfigCache>().GetConfigFor(new BmsRuleset())!;
            config.SetValue(BmsRulesetSetting.ControllerSupportEnabled, true);
            Game.Settings.Show();
            panel = Game.Settings.ChildrenOfType<KeyBindingPanel>().Single();
        });
        AddUntilStep("device section is ready", () => (device = Game.Settings.ChildrenOfType<BmsControllerDeviceSettings>().SingleOrDefault()!)?.IsLoaded == true);
        AddStep("trace unregistered hardware", () => button(BmsStrings.ControllerStartTrace).Action());
        AddAssert("trace contains an open raw handle and no profile is registered", () =>
            config.ControllerTrace?.Export().Contains("handle=open axes=2 buttons=24") == true && config.GetControllerProfiles()!.Controllers.Count == 0);
        AddStep("open the native bindings", () => panel.Show());
        AddUntilStep("controller group loaded", () => panel.ChildrenOfType<BmsControllerSettingsIntegration.BindingGroup>().Count() == 2);
        AddStep("expand the controller group", () =>
        {
            var group = panel.ChildrenOfType<BmsControllerSettingsIntegration.BindingGroup>()
                .Single(candidate => candidate.FilterTerms.Single().ToString() == "Controller");
            ((SettingsButtonV2)group.Children[0]).Action();
            rules = group.Body.Children.OfType<BmsControllerVariantSettings>()
                .ElementAt(Array.IndexOf(BmsKeyBindingConfiguration.AvailableVariants.ToArray(), (int)BmsLayoutVariant.Bme7K));
            panel.SectionsContainer.ScrollTo(rules);
        });
        AddUntilStep("variant choices are loaded", () => rules.ChildrenOfType<SettingsDropdown<BmsControllerSlot>>().Any());
        AddStep("select the unconfigured device", selectNew);
        AddUntilStep("the variant points at a new persistent profile", () => (first = choice().Current.Value).ControllerId != Guid.Empty
            && config.GetControllerProfiles()!.Controllers.ContainsKey(first.ControllerId));
        AddStep("return to physical profile settings", () =>
        {
            panel.Hide();
            Game.Settings.Show();
            Game.Settings.SectionsContainer.ScrollTo(device);
        });
        AddUntilStep("the physical profile appears in the Device panel", () => device.ChildrenOfType<SettingsDropdown<BmsControllerSlot>>()
            .Any(dropdown => dropdown.Current.Value == first));
        AddStep("open advanced controller settings", () => button(BmsStrings.ControllerAdvanced).Action());
        AddStep("request forgetting the controller", () => button(BmsStrings.ControllerForget).Action());
        AddUntilStep("confirmation shown with the profile still present", () =>
            Game.Dependencies.Get<IDialogOverlay>().CurrentDialog is ConfirmDialog && config.GetControllerProfiles()!.Controllers.Count == 1);
        AddStep("confirm forgetting the controller", () => Game.Dependencies.Get<IDialogOverlay>().CurrentDialog!
            .ChildrenOfType<PopupDialogOkButton>().Single().Action());
        AddUntilStep("forget clears the profile and setup without recreating either", () =>
            config.GetControllerProfiles() is { Controllers.Count: 0, Setups.Length: 0 } profiles
            && profiles.IsExplicitlyUnassigned(BmsLayoutVariant.Bme7K) && config.IdentifiedControllers.Count == 0);
        AddStep("return to the variant", () => { panel.Show(); panel.SectionsContainer.ScrollTo(rules); });
        AddUntilStep("the variant reflects the explicit unassignment", () => choice().Current.Value == default);
        AddStep("deliberately reselect the same connected device", selectNew);
        AddUntilStep("deliberate selection creates a new profile", () => choice().Current.Value.ControllerId != Guid.Empty
            && choice().Current.Value.ControllerId != first.ControllerId && config.GetControllerProfiles()!.Controllers.Count == 1);
        AddStep("close panels", () => { panel.Hide(); Game.Settings.Hide(); RestoreTestWindow(); });

        SettingsDropdown<BmsControllerSlot> choice() => rules.ChildrenOfType<SettingsDropdown<BmsControllerSlot>>().Single();
        void selectNew() => choice().Current.Value = choice().Items.Single(slot => slot.ControllerId == Guid.Empty && slot != default
            && slot.FirmwareId != new Guid("00000000-0000-0000-0000-000000000001"));
        SettingsButtonV2 button(osu.Framework.Localisation.LocalisableString label) => device.ChildrenOfType<SettingsButtonV2>()
            .Single(control => control.Text.ToString() == label.ToString());
    }

    [Test]
    public void DevicePanelCalibratesOneDiskAndKeepsTheOtherAndPmsIndependent()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Ignore("This scenario uses the native Windows SDL fixture.");

        BmsControllerDeviceSettings device = null!;
        BmsRulesetConfigManager config = null!;
        BmsControllerSlot bms = default;
        BmsControllerSlot pms = default;
        SDL.SDL_JoystickID selected = default;
        SDL.SDL_JoystickID pmsDevice = default;
        AddUntilStep("settings loaded", () => Game.Settings.IsLoaded);
        AddStep("seed one two-disk profile and one PMS profile with a different shape", () =>
        {
            virtualWindow = new BmsControllerSdlCaptureTest.FrameworkWindow();
            selected = virtualWindow.AttachJoystick();
            pmsDevice = virtualWindow.AttachJoystick(gamepad: false, buttons: 18);
            testHost = Game.Dependencies.Get<GameHost>();
            originalWindow = testHost.Window;
            typeof(GameHost).GetProperty(nameof(GameHost.Window))!.SetValue(testHost, virtualWindow.Window);
            config = (BmsRulesetConfigManager)Game.Dependencies.Get<IRulesetConfigCache>().GetConfigFor(new BmsRuleset())!;
            using var probe = BmsControllerCapture.TryStart(virtualWindow.Window)!;
            var pad = probe.SnapshotDevices().Single(item => item.Id == (uint)selected);
            var pmsPad = probe.SnapshotDevices().Single(item => item.Id == (uint)pmsDevice);
            bms = new(Guid.NewGuid(), Guid.NewGuid());
            pms = new(Guid.NewGuid(), Guid.NewGuid());
            Assert.That(config.TryUpdateControllerProfiles(_ => new(new()
            {
                [bms.ControllerId] = new("DP", new()
                {
                    [bms.FirmwareId] = new(new(pad.Model, Axes: 2, Buttons: 24),
                        [new(BmsControllerScratchKind.Analog, 0), new(BmsControllerScratchKind.Analog, 1, 256, 500, 27, true)]),
                }, Pms: false),
                [pms.ControllerId] = new("PMS", new() { [pms.FirmwareId] = new(new(pmsPad.Model, Axes: 2, Buttons: 18), []) }, Pms: true),
            }, [], [])), Is.True);
            config.SetValue(BmsRulesetSetting.ControllerSupportEnabled, true);
            Game.Settings.Show();
        });
        AddUntilStep("physical panel is ready", () => (device = Game.Settings.ChildrenOfType<BmsControllerDeviceSettings>().SingleOrDefault()!)?.IsLoaded == true);
        AddStep("show the physical controller", () => Game.Settings.SectionsContainer.ScrollTo(device));
        AddStep("start the physical monitor", () => button(BmsStrings.ControllerMonitor).Action());
        AddAssert("the known DP controller is selected from two connected devices", () => monitoredDevice() == (uint)selected);
        AddStep("move an uncalibrated axis", () =>
        {
            virtualWindow!.SetAxis(selected, 0, 16000);
            virtualWindow.SetAxis(selected, 0, 3902);
        });
        AddUntilStep("the uncalibrated axis only displays raw values", () => hadReading(BmsStrings.ControllerAxisRawReading(1, 3902)));
        AddAssert("the raw reading directly follows Stop monitoring", () =>
        {
            var stop = button(BmsStrings.ControllerStopMonitor);
            var controls = ((FillFlowContainer)stop.Parent!).Children.ToArray();
            var reading = device.ChildrenOfType<osu.Game.Graphics.Sprites.OsuSpriteText>()
                .Single(text => text.Text.ToString() == "Axis 1 · raw value 3902");
            return Array.IndexOf(controls, reading) == Array.IndexOf(controls, stop) + 1;
        });
        AddStep("return the calibration channel to its neutral position", () =>
        {
            virtualWindow!.SetAxis(selected, 0, 0);
            virtualWindow.ReadStandardInput();
        });
        AddStep("open advanced controller settings", () => button(BmsStrings.ControllerAdvanced).Action());
        AddStep("start one-turn calibration", () => button(BmsStrings.ControllerCalibrate).Action());
        AddStep("rotate a complete signed circular axis", () =>
        {
            foreach (var sample in new short[] { 8000, 16000, 24000, short.MaxValue, short.MinValue, -24000, -16000, -8000, 0 })
                virtualWindow!.SetAxis(selected, 0, sample);
            Assert.That(virtualWindow!.ReadStandardInput().OfType<JoystickAxisInput>(), Is.Empty);
        });
        AddStep("finish calibration", () => button(BmsStrings.ControllerFinishCalibration).Action());
        AddAssert("the other disk retained its own settings", () =>
        {
            var disks = config.GetControllerProfiles()!.GetFirmware(bms).Disks;
            Assert.That(disks[0], Is.EqualTo(new BmsControllerDisk(BmsControllerScratchKind.Analog, 0, 65536, 65536)));
            Assert.That(disks[1], Is.EqualTo(new BmsControllerDisk(BmsControllerScratchKind.Analog, 1, 256, 500, 27, true)));
            return true;
        });
        AddStep("cross the signed axis wrap in the positive direction", () =>
        {
            virtualWindow!.SetAxis(selected, 0, short.MaxValue);
            virtualWindow.SetAxis(selected, 0, short.MinValue);
        });
        AddUntilStep("the monitor reports a short positive movement across the wrap", () =>
            hadReading(BmsStrings.ControllerAxisReading(1, short.MinValue, 1)));
        AddStep("alternate between independent calibrated channels", () =>
        {
            virtualWindow!.SetAxis(selected, 1, 20);
            virtualWindow.SetAxis(selected, 0, -32700);
        });
        AddUntilStep("the first sample after switching axis has no inherited direction", () =>
            hadReading(BmsStrings.ControllerAxisRawReading(1, -32700)));
        AddStep("return to neutral before trying another calibration", () => virtualWindow!.SetAxis(selected, 0, 0));
        AddStep("overflow the same production capture queue during calibration", () =>
        {
            button(BmsStrings.ControllerCalibrate).Action();
            virtualWindow!.PushTrace(Enumerable.Range(1, 4100).Select(i =>
                new BmsControllerEvent(BmsControllerEventKind.Axis, (uint)selected, 0, 0, (short)i)));
        });
        AddUntilStep("overflow disables the monitor and leaves the previous calibration intact", () =>
            device.ChildrenOfType<SettingsButtonV2>().Any(control => control.Text.ToString() == BmsStrings.ControllerMonitor.ToString())
            && config.GetControllerProfiles()!.GetFirmware(bms).Disks[0].UnitsPerTurn == 65536);
        AddStep("reopen monitoring after overflow", () => button(BmsStrings.ControllerMonitor).Action());
        AddStep("select the other disk and enter independently verified SDL units", () =>
            device.ChildrenOfType<SettingsDropdown<int>>().First().Current.Value = 1);
        AddStep("store a measurement for the already known second disk period", () =>
            device.ChildrenOfType<SettingsNumberBox>().Single(control => control.LabelText.ToString() == BmsStrings.ControllerUnitsPerTurn.ToString())
                .Current.Value = 640);
        AddAssert("manual calibration updates the second disc only", () =>
        {
            var disks = config.GetControllerProfiles()!.GetFirmware(bms).Disks;
            return disks[0].Period == 65536 && disks[0].UnitsPerTurn == 65536
                && disks[1].Period == 256 && disks[1].UnitsPerTurn == 640;
        });
        AddStep("attempt to give both analog disks the first axis", () =>
            device.ChildrenOfType<SettingsDropdown<int>>().Last().Current.Value = 0);
        AddAssert("a rejected edit restores the previous axis and displays feedback", () =>
        {
            var disks = config.GetControllerProfiles()!.GetFirmware(bms).Disks;
            Assert.That(disks[0].Axis, Is.Zero);
            Assert.That(disks[1].Axis, Is.EqualTo(1));
            Assert.That(disks[1].UnitsPerTurn, Is.EqualTo(640));
            Assert.That(device.ChildrenOfType<SettingsDropdown<int>>().Last().Current.Value, Is.EqualTo(1));
            return device.ChildrenOfType<osu.Game.Graphics.Sprites.OsuSpriteText>().Any(control =>
                control.Text.ToString() == "Controller settings could not be saved.");
        });
        AddStep("keep the conventional handler enabled while the disk rests off centre", () =>
        {
            originalHandlers = testHost!.AvailableInputHandlers;
            typeof(GameHost).GetProperty(nameof(GameHost.AvailableInputHandlers))!
                .SetValue(testHost, ImmutableArray.Create<InputHandler>(virtualWindow!.StandardHandler));
            virtualWindow!.SetAxis(selected, 1, 13);
            virtualWindow.ReadStandardInput();
        });
        AddUntilStep("the existing off-centre sample has reached the monitor", () => hadReading(BmsStrings.ControllerAxisRawReading(2, 13))
            || hadReading(BmsStrings.ControllerAxisReading(2, 13, -1)) || hadReading(BmsStrings.ControllerAxisReading(2, 13, 1)));
        AddStep("try calibrating with the native handler enabled", () => button(BmsStrings.ControllerCalibrate).Action());
        AddAssert("the monitor directs the user to safe isolation", () => hadReading(BmsStrings.ControllerCalibrationNeedsIsolation));
        AddStep("disable the native handler and arm from the arbitrary position", () =>
        {
            virtualWindow!.StandardHandler.Enabled.Value = false;
            button(BmsStrings.ControllerCalibrate).Action();
            virtualWindow.Poll();
        });
        AddStep("submit two quantized electronic wraps while the other device moves", () =>
        {
            for (var i = 1; i <= 8; i++)
            {
                virtualWindow!.SetAxis(pmsDevice, 1, (short)(i * 2000));
                virtualWindow.SetAxis(selected, 1, unchecked((sbyte)(13 + i * 64)));
            }
            Assert.That(virtualWindow!.ReadStandardInput(), Is.Empty);
        });
        AddStep("finish the measured turn", () => button(BmsStrings.ControllerFinishCalibration).Action());
        AddAssert("only the selected physical disk saved the 512-unit turn", () =>
            config.GetControllerProfiles()!.GetFirmware(bms).Disks.Select(disk => disk.UnitsPerTurn).SequenceEqual(new int?[] { 65536, 512 }));
        AddStep("begin another turn and re-enable the native handler before finishing", () =>
        {
            button(BmsStrings.ControllerCalibrate).Action();
            virtualWindow!.Poll();
            virtualWindow.StandardHandler.Enabled.Value = true;
        });
        AddUntilStep("reactivating the handler cancels calibration without changing the result", () =>
            hadReading(BmsStrings.ControllerCalibrationNeedsIsolation)
            && config.GetControllerProfiles()!.GetFirmware(bms).Disks[1].UnitsPerTurn == 512
            && device.ChildrenOfType<SettingsButtonV2>().All(control => control.Text.ToString() != BmsStrings.ControllerFinishCalibration.ToString()));
        AddStep("select PMS", () => device.ChildrenOfType<SettingsDropdown<BmsControllerSlot>>().Single().Current.Value = pms);
        AddAssert("PMS shows no scratch controls", () => !device.ChildrenOfType<SettingsDropdown<BmsControllerScratchKind>>().Any()
            && !device.ChildrenOfType<SettingsItemV2>().Any());
        AddAssert("switching profiles selects the known PMS device", () => monitoredDevice() == (uint)pmsDevice);
        AddStep("disconnect the PMS device", () => virtualWindow!.DetachJoystick(pmsDevice));
        AddUntilStep("an unrelated DP controller does not replace the missing PMS instance", () => monitoredDevice() == 0);
        AddStep("reconnect the PMS device", () => pmsDevice = virtualWindow!.AttachJoystick(gamepad: false, buttons: 18));
        AddUntilStep("the profile resolves the replacement SDL instance", () => monitoredDevice() == (uint)pmsDevice);
        AddStep("clear the intentionally pending raw edge from the forced overflow", () =>
            virtualWindow!.PushTrace([new(BmsControllerEventKind.Axis, (uint)selected, 0)]));
        for (var cycle = 1; cycle <= 3; cycle++)
        {
            AddStep($"close settings with monitor active ({cycle})", () => Game.Settings.Hide());
            AddUntilStep($"no native update subscriber remains ({cycle})", () => virtualWindow!.UpdateSubscriptions == 0);
            AddStep($"reopen settings ({cycle})", () => Game.Settings.Show());
            AddUntilStep($"monitor is inactive after reopening ({cycle})", () =>
                device.ChildrenOfType<SettingsButtonV2>().Any(control => control.Text.ToString() == BmsStrings.ControllerMonitor.ToString()));
            AddStep($"start monitoring again ({cycle})", () => button(BmsStrings.ControllerMonitor).Action());
            AddAssert($"only one monitor subscriber is active ({cycle})", () => virtualWindow!.UpdateSubscriptions == 1);
        }
        AddStep("disable the native section with the monitor running", () => Game.Settings.ChildrenOfType<InputSubsection>()
            .Single(section => section.ChildrenOfType<BmsControllerDeviceSettings>().Any())
            .ChildrenOfType<SwitchButton>().Single(indicator => !indicator.ExpandOnCurrent).Current.Value = false);
        AddUntilStep("disabling closes the capture and collapses the content", () => virtualWindow!.UpdateSubscriptions == 0
            && device.Parent is { Alpha: 0, DrawHeight: 0 });
        AddStep("close settings and restore the host", () => { Game.Settings.Hide(); RestoreTestWindow(); });

        uint monitoredDevice() => device.ChildrenOfType<SettingsDropdown<BmsControllerDevice>>().Single().Current.Value.Id;

        bool hadReading(osu.Framework.Localisation.LocalisableString expected) =>
            device.ChildrenOfType<osu.Game.Graphics.Sprites.OsuSpriteText>().Any(text => text.Text.ToString() == expected.ToString());

        SettingsButtonV2 button(osu.Framework.Localisation.LocalisableString label) => device.ChildrenOfType<SettingsButtonV2>()
            .Single(control => control.Text.ToString() == label.ToString());
    }
}
