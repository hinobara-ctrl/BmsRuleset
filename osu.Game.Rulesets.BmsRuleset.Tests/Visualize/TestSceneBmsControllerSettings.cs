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
                [slot.ControllerId] = new("Test controller", new() { [slot.FirmwareId] = new(new(pad.Model), []) }),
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
        AddStep("restore the conventional layout and keep the controller assignment", () =>
        {
            virtualWindow!.SetButton(selected, 2, false);
            Assert.That(virtualWindow.ReadStandardInput().OfType<JoystickButtonInput>(), Is.Empty);
            panel.Show();
            var keyboard = panel.ChildrenOfType<BmsControllerSettingsIntegration.BindingGroup>().Single(candidate => candidate.FilterTerms.Single().ToString() == "Keyboard");
            keyboard.Body.Children.OfType<VariantBindingsSubsection>().ElementAt(2).ChildrenOfType<ResetButton>().Single().Action();
            Assert.That(config.GetControllerProfiles()!.Setups.Single(setup => setup.Id == setupId).Buttons.Length, Is.EqualTo(2));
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
        AddUntilStep("settings loaded", () => Game.Settings.IsLoaded);
        AddStep("seed one two-disk profile and an offline PMS profile", () =>
        {
            virtualWindow = new BmsControllerSdlCaptureTest.FrameworkWindow();
            selected = virtualWindow.AttachJoystick();
            testHost = Game.Dependencies.Get<GameHost>();
            originalWindow = testHost.Window;
            typeof(GameHost).GetProperty(nameof(GameHost.Window))!.SetValue(testHost, virtualWindow.Window);
            config = (BmsRulesetConfigManager)Game.Dependencies.Get<IRulesetConfigCache>().GetConfigFor(new BmsRuleset())!;
            using var probe = BmsControllerCapture.TryStart(virtualWindow.Window)!;
            var pad = probe.SnapshotDevices().Single(item => item.Id == (uint)selected);
            bms = new(Guid.NewGuid(), Guid.NewGuid());
            pms = new(Guid.NewGuid(), Guid.NewGuid());
            Assert.That(config.TryUpdateControllerProfiles(_ => new(new()
            {
                [bms.ControllerId] = new("DP", new()
                {
                    [bms.FirmwareId] = new(new(pad.Model, Axes: 2, Buttons: 24),
                        [new(BmsControllerScratchKind.Analog, 0), new(BmsControllerScratchKind.Analog, 1, 256, 500, 27, true)]),
                }, Pms: false),
                [pms.ControllerId] = new("PMS", new() { [pms.FirmwareId] = new(new("pms"), []) }, Pms: true),
            }, [], [])), Is.True);
            config.SetValue(BmsRulesetSetting.ControllerSupportEnabled, true);
            Game.Settings.Show();
        });
        AddUntilStep("physical panel is ready", () => (device = Game.Settings.ChildrenOfType<BmsControllerDeviceSettings>().SingleOrDefault()!)?.IsLoaded == true);
        AddStep("show the physical controller", () => Game.Settings.SectionsContainer.ScrollTo(device));
        AddStep("start the physical monitor", () => button(BmsStrings.ControllerMonitor).Action());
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
        AddStep("select PMS", () => device.ChildrenOfType<SettingsDropdown<BmsControllerSlot>>().Single().Current.Value = pms);
        AddAssert("PMS shows no scratch controls", () => !device.ChildrenOfType<SettingsDropdown<BmsControllerScratchKind>>().Any()
            && !device.ChildrenOfType<SettingsItemV2>().Any());
        AddStep("close settings and restore the host", () => { Game.Settings.Hide(); RestoreTestWindow(); });

        SettingsButtonV2 button(osu.Framework.Localisation.LocalisableString label) => device.ChildrenOfType<SettingsButtonV2>()
            .Single(control => control.Text.ToString() == label.ToString());
    }
}
