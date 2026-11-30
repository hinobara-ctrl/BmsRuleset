#nullable enable
using System;
using System.Linq;
using NUnit.Framework;
using osu.Framework.Allocation;
using osu.Framework.Graphics.Containers;
using osu.Framework.Input.StateChanges;
using osu.Framework.Platform;
using osu.Framework.Testing;
using osu.Game.Input.Bindings;
using osu.Game.Overlays;
using osu.Game.Overlays.Settings;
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
        AddAssert("device is disabled and folded initially", () =>
        {
            var device = Game.Settings.ChildrenOfType<BmsControllerDeviceSettings>().Single();
            return !device.ChildrenOfType<SettingsCheckbox>().Single().Current.Value && !device.ChildrenOfType<SettingsButtonV2>().Any();
        });
        AddStep("scroll to input", () => Game.Settings.SectionsContainer.ScrollTo(Game.Settings.ChildrenOfType<BmsControllerDeviceSettings>().Single()));
        AddStep("enable controller support", () => Game.Settings.ChildrenOfType<BmsControllerDeviceSettings>().Single()
            .ChildrenOfType<SettingsCheckbox>().Single().Current.Value = true);
        AddUntilStep("monitor appears when enabled", () => Game.Settings.ChildrenOfType<BmsControllerDeviceSettings>().Single()
            .ChildrenOfType<SettingsButtonV2>().Any(button => button.Text.ToString() == BmsStrings.ControllerMonitor.ToString()));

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
    }

    private BmsControllerSdlCaptureTest.FrameworkWindow? virtualWindow;
    private GameHost? testHost;
    private IWindow? originalWindow;

    [TearDown]
    public void RestoreTestWindow()
    {
        if (testHost != null)
        {
            typeof(GameHost).GetProperty(nameof(GameHost.Window))!.SetValue(testHost, originalWindow);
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
            var slot = new BmsControllerSlot(Guid.NewGuid(), Guid.NewGuid());
            setupId = Guid.NewGuid();
            Assert.That(config.TryUpdateControllerProfiles(_ => new(new()
            {
                [slot.ControllerId] = new("Test controller", new()
                {
                    [slot.FirmwareId] = new(new(pad.Model), [new(BmsControllerScratchKind.Analog, 0, 65536, 65536)]),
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
            var actions = seven.ChildrenOfType<SettingsButtonV2>().ToArray();
            var assigned = actions.Single(button => button.Text.ToString() ==
                BmsStrings.ControllerActionBinding(BmsStrings.ActionKey1, BmsStrings.ControllerButton(1)).ToString());
            var clear = actions.Single(button => button.TooltipText.ToString() == BmsStrings.ControllerClearAction(BmsStrings.ActionKey1).ToString());
            return assigned.Parent == clear.Parent && clear.Text.ToString() == BmsStrings.ControllerClear.ToString();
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
        AddStep("bind the calibrated disk while the physical axis rests away from zero", () =>
        {
            virtualWindow!.SetButton(selected, 2, false);
            Assert.That(virtualWindow.ReadStandardInput().OfType<JoystickButtonInput>(), Is.Empty);
            virtualWindow.SetAxis((SDL.SDL_JoystickID)selected, 0, 16001);
            Assert.That(virtualWindow.ReadStandardInput().OfType<JoystickAxisInput>(), Is.Not.Empty);
            bindingButton(BmsStrings.ActionScratch)!.Action();
            Assert.That(virtualWindow.ReadStandardInput(), Is.Empty);
            Assert.That(config.GetControllerProfiles()!.Setups.Single(setup => setup.Id == setupId).Scratch,
                Is.EqualTo(new[] { new BmsControllerScratchBinding(0, 0, BmsAction.Scratch) }));
        });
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
            panel.Hide();
            Game.Settings.Hide();
            RestoreTestWindow();
        });

        SettingsButtonV2? bindingButton(osu.Framework.Localisation.LocalisableString action) =>
            seven.ChildrenOfType<SettingsButtonV2>().FirstOrDefault(button =>
                button.Text.ToString() == BmsStrings.ControllerActionBinding(action, BmsStrings.ControllerUnassigned).ToString());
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
            virtualWindow.SetAxis(selected, 0, 12000);
        });
        AddUntilStep("the uncalibrated axis only displays raw values", () => hadReading(BmsStrings.ControllerAxisRawReading(1, 12000)));
        AddStep("return the calibration channel to its neutral position", () =>
        {
            virtualWindow!.SetAxis(selected, 0, 0);
            virtualWindow.ReadStandardInput();
        });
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
        AddStep("close settings and restore the host", () => { Game.Settings.Hide(); RestoreTestWindow(); });

        uint monitoredDevice() => device.ChildrenOfType<SettingsDropdown<BmsControllerDevice>>().Single().Current.Value.Id;

        bool hadReading(osu.Framework.Localisation.LocalisableString expected) =>
            device.ChildrenOfType<osu.Game.Graphics.Sprites.OsuSpriteText>().Any(text => text.Text.ToString() == expected.ToString());

        SettingsButtonV2 button(osu.Framework.Localisation.LocalisableString label) => device.ChildrenOfType<SettingsButtonV2>()
            .Single(control => control.Text.ToString() == label.ToString());
    }
}
