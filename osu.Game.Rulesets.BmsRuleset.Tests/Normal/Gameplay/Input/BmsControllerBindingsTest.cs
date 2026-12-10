#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using NUnit.Framework;
using osu.Framework.Input.Bindings;
using osu.Framework.Testing;
using osu.Game.Configuration;
using osu.Game.Database;
using osu.Game.Input;
using osu.Game.Input.Bindings;
using osu.Game.Rulesets.BmsRuleset.BmsParser;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Configuration;
using osu.Game.Rulesets.BmsRuleset.IO.Input;
using osu.Game.Rulesets.BmsRuleset.UI.Settings;

namespace osu.Game.Rulesets.BmsRuleset.Tests.Normal.Gameplay.Input;

public partial class BmsControllerBindingsTest
{
    [Test]
    public void IdenticalProfileLabelsIncludePersistentIdentifiersAndHandleShortPrefixCollisions()
    {
        var left = Guid.Parse("11AABBCC-0000-0000-0000-000000000001");
        var right = Guid.Parse("FEFF2233-0000-0000-0000-000000000001");
        var collision = Guid.Parse("11AABBCC-0000-0000-0000-000000000002");
        var mode = Guid.Parse("12345678-0000-0000-0000-000000000000");
        var twin = new BmsPhysicalController("Same pad", new() { [mode] = new(new("same"), []) });
        var profiles = new BmsControllerProfiles(new() { [left] = twin, [right] = twin }, [], []);

        string label(Guid controller) => BmsControllerSettingsSection.ProfileName(profiles, new(controller, mode)).ToString();

        Assert.That(label(left), Is.EqualTo("Same pad · 11aabbcc"));
        Assert.That(label(right), Is.EqualTo("Same pad · feff2233"));
        profiles.Controllers.Add(collision, twin);
        Assert.That(label(left), Is.EqualTo("Same pad · 11aabbcc000000000000000000000001"));
        Assert.That(label(collision), Is.EqualTo("Same pad · 11aabbcc000000000000000000000002"));
    }

    [Test]
    public void CalibrationInfersFullRangeOnlyWithEndpointsAndAConsistentCrossing()
    {
        Assert.Multiple(() =>
        {
            Assert.That(BmsControllerDeviceSettings.MeasureCalibration([0, 16000, 32767, -32768, -16000, 0], null),
                Is.EqualTo((65536, 65536)));
            // Both endpoints are observed elsewhere; each actual wrap skips at least one endpoint.
            Assert.That(BmsControllerDeviceSettings.MeasureCalibration(
                [20000, 32767, -32000, -30000, -15000, 0, 16000, 32000, -32768, -18000, 0, 20000], null),
                Is.EqualTo((65536, 131072)));
            Assert.That(BmsControllerDeviceSettings.MeasureCalibration([32767, -32768], null), Is.Null);
            Assert.That(BmsControllerDeviceSettings.MeasureCalibration([0, 16000, 32760, -32760, -16000, 0], null), Is.Null);
            Assert.That(BmsControllerDeviceSettings.MeasureCalibration([0, 16000, 32767, 20000, -5000, -32768, -16000, 0], null), Is.Null);
        });
    }

    [Test]
    public void CalibrationMeasuresNetTravelWithAKnownPeriod()
    {
        Assert.Multiple(() =>
        {
            Assert.That(BmsControllerDeviceSettings.MeasureCalibration([0, 200, 450, 650, 850, 0], 1024), Is.EqualTo((1024, 1024)));
            Assert.That(BmsControllerDeviceSettings.MeasureCalibration([0, 200, 400, 512], 1024), Is.EqualTo((1024, 512)));
            Assert.That(BmsControllerDeviceSettings.MeasureCalibration([0, 300, 600, 900, 0, 300, 600, 900, 0], 1024), Is.EqualTo((1024, 2048)));
            Assert.That(BmsControllerDeviceSettings.MeasureCalibration([0, 300, 200, 400, 600, 800, 0], 1024), Is.EqualTo((1024, 1024)));
            Assert.That(BmsControllerDeviceSettings.MeasureCalibration([0, 512], 1024), Is.Null);
            Assert.That(BmsControllerDeviceSettings.MeasureCalibration([0, 80, 0], 256), Is.Null);
            Assert.That(BmsControllerDeviceSettings.MeasureCalibration([0, -90, 70, 0], 256), Is.EqualTo((256, 256)));
        });
    }

    [Test]
    public void RegistersOnlyOnDemandAndRecoversTheSamePhysicalProfileAcrossPorts()
    {
        var initial = new BmsControllerDevice(10, "same", "Control", "serial A", "port A", 2, 12);
        var other = initial with { Id = 20, Serial = "serial B", Path = "port B" };
        var profiles = new BmsControllerProfiles([], [], []);
        var slot = profiles.Register(initial, [initial, other], new Dictionary<BmsControllerSlot, uint>());
        Assert.That(profiles.Controllers.Keys, Is.EqualTo(new[] { slot.ControllerId }));
        var mode = profiles.GetFirmware(slot);
        var physical = new BmsControllerDisk(BmsControllerScratchKind.Analog, 1, 256, 768, 65, true);
        profiles.Controllers[slot.ControllerId].Firmware[slot.FirmwareId] = mode with { Disks = [physical] };

        var reloaded = JsonSerializer.Deserialize<BmsControllerProfiles>(JsonSerializer.Serialize(profiles))!;
        var replugged = initial with { Id = 30, Path = "port C" };
        Assert.That(reloaded.Register(replugged, [other, replugged], new Dictionary<BmsControllerSlot, uint>()), Is.EqualTo(slot));
        Assert.That(reloaded.GetFirmware(slot).Disks.Single(), Is.EqualTo(physical));
        var second = reloaded.Register(other, [other, replugged], new Dictionary<BmsControllerSlot, uint>());
        Assert.That(second.ControllerId, Is.Not.EqualTo(slot.ControllerId));
        Assert.That(reloaded.Controllers, Has.Count.EqualTo(2));
    }

    [Test]
    public void IndistinguishableDevicesRequirePhysicalConfirmationAndDoNotStealProfiles()
    {
        var left = new BmsControllerDevice(11, "same", "Controller", null, null, 2, 12);
        var right = left with { Id = 23 };
        var profiles = new BmsControllerProfiles([], [], []);
        var identified = new Dictionary<BmsControllerSlot, uint>();
        Assert.That(profiles.Register(right, [left, right], identified), Is.EqualTo(default(BmsControllerSlot)));
        Assert.That(profiles.Controllers, Is.Empty);
        var rightSlot = profiles.Register(right, [left, right], identified, confirmed: true);
        identified.Add(rightSlot, right.Id);
        var leftSlot = profiles.Register(left, [left, right], identified, confirmed: true);
        Assert.That(leftSlot.ControllerId, Is.Not.EqualTo(rightSlot.ControllerId));
        Assert.That(profiles.Controllers, Has.Count.EqualTo(2));

        identified.Clear();
        Assert.That(profiles.Register(left, [left, right], identified, confirmed: true), Is.EqualTo(default(BmsControllerSlot)));
        Assert.That(profiles.Controllers, Has.Count.EqualTo(2));
        Assert.That(profiles.Register(left, [left, right], new Dictionary<BmsControllerSlot, uint> { [leftSlot] = left.Id }), Is.EqualTo(leftSlot));
    }

    [TestCase(BmsLayoutVariant.Bms5KDouble)]
    [TestCase(BmsLayoutVariant.Bme7KDouble)]
    [TestCase(BmsLayoutVariant.Pms9KDouble)]
    public void ForgetRemovesBothKindsOfDependentDpSetupWithoutReassigningEitherSide(BmsLayoutVariant variant)
    {
        var first = new BmsControllerDevice(10, "first", "First", null, "path A");
        var second = new BmsControllerDevice(20, "second", "Second", null, "path B");
        var profiles = new BmsControllerProfiles([], [], []);
        var identified = new Dictionary<BmsControllerSlot, uint>();
        var a = profiles.Register(first, [first, second], identified);
        var b = profiles.Register(second, [first, second], identified);
        var mixed = new BmsControllerSetup(Guid.NewGuid(), variant, [a, b], [], []);
        var complex = new BmsControllerSetup(Guid.NewGuid(), variant, [a], [], []);
        var other = new BmsControllerSetup(Guid.NewGuid(), variant, [b], [], [], 2);
        profiles = profiles with { Setups = [mixed, complex, other] };
        profiles.Selected[variant] = mixed.Id;
        profiles.Selected[BmsLayoutVariant.Bme7K] = Guid.Empty;

        var reopened = JsonSerializer.Deserialize<BmsControllerProfiles>(JsonSerializer.Serialize(profiles.Forget(a.ControllerId)))!;
        Assert.That(reopened.IsValid(), Is.True);
        Assert.That(reopened.Controllers.Keys, Is.EqualTo(new[] { b.ControllerId }));
        Assert.That(reopened.Setups.Select(setup => setup.Id), Is.EqualTo(new[] { other.Id }));
        Assert.That(reopened.Setups.Single().DeviceForPlayer(1), Is.EqualTo(default(BmsControllerSlot)));
        Assert.That(reopened.Setups.Single().DeviceForPlayer(2), Is.EqualTo(b));
        Assert.That(reopened.IsExplicitlyUnassigned(variant), Is.True);
        Assert.That(reopened.IsExplicitlyUnassigned(BmsLayoutVariant.Bme7K), Is.True);
        Assert.That(reopened.Selected.ContainsKey(BmsLayoutVariant.Bms5K), Is.False);
        var replacement = reopened.Register(first, [first, second], identified);
        Assert.That(replacement.ControllerId, Is.Not.EqualTo(a.ControllerId));
        Assert.That(reopened.Setups.Single().Id, Is.EqualTo(other.Id));
    }

    private static readonly BmsAction[] pms_actions =
    [
        BmsAction.PmsKey1, BmsAction.PmsKey2, BmsAction.PmsKey3, BmsAction.PmsKey4, BmsAction.PmsKey5,
        BmsAction.PmsKey6, BmsAction.PmsKey7, BmsAction.PmsKey8, BmsAction.PmsKey9,
    ];

    private static readonly BmsAction[] p2_pms_actions =
    [
        BmsAction.P2PmsKey1, BmsAction.P2PmsKey2, BmsAction.P2PmsKey3, BmsAction.P2PmsKey4, BmsAction.P2PmsKey5,
        BmsAction.P2PmsKey6, BmsAction.P2PmsKey7, BmsAction.P2PmsKey8, BmsAction.P2PmsKey9,
    ];

    [TestCase(BmsLayoutVariant.Bms5K, BmsAction.ScratchReverse)]
    [TestCase(BmsLayoutVariant.Bms5K2P, BmsAction.ScratchReverse)]
    [TestCase(BmsLayoutVariant.Bme7K, BmsAction.ScratchReverse)]
    [TestCase(BmsLayoutVariant.Bme7K2P, BmsAction.ScratchReverse)]
    [TestCase(BmsLayoutVariant.Bms5KDouble, BmsAction.P2ScratchReverse)]
    [TestCase(BmsLayoutVariant.Bme7KDouble, BmsAction.P2ScratchReverse)]
    [TestCase(BmsLayoutVariant.Pms9K, BmsAction.PmsKey9)]
    [TestCase(BmsLayoutVariant.Pms9KDouble, BmsAction.P2PmsKey9)]
    [TestCase(BmsLayoutVariant.Bme7K, BmsAction.IncreaseScrollSpeed)]
    [TestCase(BmsLayoutVariant.Pms9KDouble, BmsAction.DecreaseScrollSpeed)]
    public void RegistersAndTranslatesOneDigitalButtonForEachLayout(BmsLayoutVariant variant, BmsAction action)
    {
        var session = new BmsControllerBindings(variant, new([new("pad")], []));
        session.UpdateDevices([device(10, "pad")]);

        Assert.That(session.TryRegisterButton(action, button(11, 7, true)), Is.False);
        Assert.That(session.TryRegisterButton(action, button(10, 7, false)), Is.False);
        Assert.That(session.TryRegisterButton(action, new(BmsControllerEventKind.Axis, 10, 0, 7, 1)), Is.False);
        Assert.That(session.TryRegisterButton(action, button(10, 7, true)), Is.True);
        Assert.That(session.TranslateButton(button(10, 7, true)), Is.EqualTo((action, true)));
        Assert.That(session.TranslateButton(button(10, 7, false)), Is.EqualTo((action, false)));
        Assert.That(session.TranslateButton(button(11, 7, true)), Is.Null);
        Assert.That(session.TranslateButton(new(BmsControllerEventKind.Button, 10, 0, 7, 9)), Is.Null);
        Assert.That(session.GetProfile().Buttons, Is.EqualTo(new[] { new BmsControllerButtonBinding(0, 7, action) }));
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void MapsPmsChordsAndReleasesInInputOrder(bool doublePlay, bool splitDevices)
    {
        var variant = doublePlay ? BmsLayoutVariant.Pms9KDouble : BmsLayoutVariant.Pms9K;
        BmsControllerDeviceIdentity[] devices = splitDevices ? [new("left"), new("right")] : [new("left")];
        BmsAction[] actions = doublePlay ? [.. pms_actions, .. p2_pms_actions] : [.. pms_actions];
        var session = new BmsControllerBindings(variant, new(devices, []));
        session.UpdateDevices(splitDevices ? [device(24, "right"), device(81, "left")] : [device(81, "left")]);

        var presses = actions.Select((action, index) => (Action: action, Event: button(
            splitDevices && index >= 9 ? 24u : 81u, (byte)(splitDevices ? index % 9 : index), true))).ToArray();
        foreach (var (action, input) in presses)
            Assert.That(session.TryRegisterButton(action, input), Is.True);

        Assert.That(session.TryRegisterButton(BmsAction.Scratch, presses[0].Event), Is.False);
        Assert.That(session.TryRegisterButton((BmsAction)999, presses[0].Event), Is.False);
        Assert.That(presses.Select(press => session.TranslateButton(press.Event)),
            Is.EqualTo(actions.Select(action => (action, true))));
        Assert.That(presses.Reverse().Select(press => session.TranslateButton(press.Event with { Value = 0 })),
            Is.EqualTo(actions.Reverse().Select(action => (action, false))));
    }

    [Test]
    public void HandlesFastScratchTransitionsAndRebindingOnRightSideSinglePlay()
    {
        var session = new BmsControllerBindings(BmsLayoutVariant.Bme7K2P, new([new("pad")], []));
        session.UpdateDevices([device(73, "pad")]);
        Assert.That(session.TryRegisterButton(BmsAction.Scratch, button(73, 2, true)), Is.True);
        Assert.That(session.TryRegisterButton(BmsAction.Key7, button(73, 3, true)), Is.True);
        Assert.That(session.TryRegisterButton(BmsAction.ScratchReverse, button(73, 3, true)), Is.True);
        Assert.That(session.TryRegisterButton(BmsAction.P2Scratch, button(73, 4, true)), Is.False);

        BmsControllerEvent[] events = [button(73, 2, true), button(73, 2, false), button(73, 3, true), button(73, 3, false)];
        Assert.That(events.Select(input => session.TranslateButton(input)), Is.EqualTo(new[]
        {
            (BmsAction.Scratch, true), (BmsAction.Scratch, false), (BmsAction.ScratchReverse, true), (BmsAction.ScratchReverse, false),
        }));
        Assert.That(session.GetProfile().Buttons.Select(binding => binding.Action), Is.EquivalentTo(new[] { BmsAction.Scratch, BmsAction.ScratchReverse }));
    }

    [Test]
    public void ReconnectsUniqueSerialAndPortWithoutUsingConnectionOrder()
    {
        var session = new BmsControllerBindings(BmsLayoutVariant.Bme7KDouble,
            new([new("pad", "A", "old"), new("pad", Path: "right")], [new(0, 3, BmsAction.Key1), new(1, 3, BmsAction.P2Key1)]));

        session.UpdateDevices([device(50, "pad", "B", "right"), device(80, "pad", "A", "new")]);
        Assert.That(session.NeedsIdentification(0), Is.False);
        Assert.That(session.NeedsIdentification(1), Is.False);
        Assert.That(session.TranslateButton(button(80, 3, true)), Is.EqualTo((BmsAction.Key1, true)));
        Assert.That(session.TranslateButton(button(50, 3, true)), Is.EqualTo((BmsAction.P2Key1, true)));

        session.UpdateDevices([device(50, "pad", "B", "right"), device(17, "pad", "C", "new")]);
        Assert.That(session.TranslateButton(button(80, 3, false)), Is.Null);
        Assert.That(session.TranslateButton(button(17, 3, true)), Is.Null);
        Assert.That(session.NeedsIdentification(0), Is.False);

        session.UpdateDevices([device(81, "pad", "A", "right"), device(51, "pad", "B", "other")]);
        Assert.That(session.TranslateButton(button(81, 3, true)), Is.EqualTo((BmsAction.Key1, true)));
    }

    [Test]
    public void IdentifiesAnonymousIdenticalPadsOnlyWhenAmbiguous()
    {
        var session = new BmsControllerBindings(BmsLayoutVariant.Bme7KDouble,
            new([new("pad"), new("pad")], [new(0, 4, BmsAction.Key1), new(1, 4, BmsAction.P2Key1)]));

        session.UpdateDevices([device(31, "pad"), device(70, "different")]);
        Assert.That(session.NeedsIdentification(0), Is.True);
        Assert.That(session.NeedsIdentification(1), Is.True);
        Assert.That(session.TranslateButton(button(31, 4, true)), Is.Null);

        session.UpdateDevices([device(31, "pad"), device(62, "pad"), device(70, "different")]);
        Assert.That(session.TryIdentify(0, button(31, 4, false)), Is.False);
        Assert.That(session.TryIdentify(0, button(70, 4, true)), Is.False);
        Assert.That(session.TryIdentify(0, button(62, 4, true)), Is.True);
        Assert.That(session.NeedsIdentification(1), Is.False);
        Assert.That(session.TranslateButton(button(62, 4, true)), Is.EqualTo((BmsAction.Key1, true)));
        Assert.That(session.TranslateButton(button(31, 4, true)), Is.EqualTo((BmsAction.P2Key1, true)));

        session.UpdateDevices([device(31, "pad"), device(63, "pad")]);
        Assert.That(session.TranslateButton(button(62, 4, true)), Is.Null);
        Assert.That(session.TranslateButton(button(63, 4, true)), Is.EqualTo((BmsAction.Key1, true)));
        Assert.That(session.TryIdentify(1, button(63, 4, true)), Is.False);

        session.UpdateDevices([]);
        session.UpdateDevices([device(66, "pad"), device(32, "pad")]);
        Assert.That(session.NeedsIdentification(0), Is.True);
        Assert.That(session.NeedsIdentification(1), Is.True);
    }

    [Test]
    public void IdentifyingAModelOnlyProfileCanRememberAUniqueSerial()
    {
        var session = new BmsControllerBindings(BmsLayoutVariant.Bme7K,
            new([new("pad")], [new(0, 4, BmsAction.Key1)]));
        session.UpdateDevices([device(51, "pad", "B"), device(74, "pad", "A")]);
        Assert.That(session.NeedsIdentification(0), Is.True);
        Assert.That(session.TryIdentify(0, button(74, 4, true)), Is.True);

        var saved = session.GetProfile();
        Assert.That(saved.Devices.Single().Serial, Is.EqualTo("A"));
        var reopened = new BmsControllerBindings(BmsLayoutVariant.Bme7K, saved);
        reopened.UpdateDevices([device(19, "pad", "B")]);
        Assert.That(reopened.TranslateButton(button(19, 4, true)), Is.Null);
        reopened.UpdateDevices([device(48, "pad", "A"), device(19, "pad", "B")]);
        Assert.That(reopened.NeedsIdentification(0), Is.False);
        Assert.That(reopened.TranslateButton(button(48, 4, true)), Is.EqualTo((BmsAction.Key1, true)));
    }

    [Test]
    public void UsesPortToDisambiguateDuplicateSerials()
    {
        var session = new BmsControllerBindings(BmsLayoutVariant.Bms5KDouble,
            new([new("pad", "X", "left"), new("pad", "X", "right")], [new(0, 4, BmsAction.Key1), new(1, 4, BmsAction.P2Key1)]));
        session.UpdateDevices([device(19, "pad", "X", "right")]);
        Assert.That(session.TranslateButton(button(19, 4, true)), Is.EqualTo((BmsAction.P2Key1, true)));

        session.UpdateDevices([device(77, "pad", "X", "other")]);
        Assert.That(session.NeedsIdentification(0), Is.True);
        Assert.That(session.NeedsIdentification(1), Is.True);
        Assert.That(session.TranslateButton(button(77, 4, true)), Is.Null);
    }

[TestCase(false)]
    [TestCase(true)]
    public void StaggeredReconnectAfterPortSwapUsesOnlyDistinguishableIdentity(bool duplicateSerial)
    {
        var leftSerial = "A";
        var rightSerial = duplicateSerial ? leftSerial : "B";
        var session = new BmsControllerBindings(BmsLayoutVariant.Bme7KDouble,
            new([new("pad", leftSerial, "left"), new("pad", rightSerial, "right")],
                [new(0, 3, BmsAction.Key1), new(1, 3, BmsAction.P2Key1)]));

        session.UpdateDevices([device(10, "pad", rightSerial, "right")]);
        Assert.That(session.TranslateButton(button(10, 3, true)), Is.EqualTo((BmsAction.P2Key1, true)));

        session.UpdateDevices([device(10, "pad", rightSerial, "right"), device(20, "pad", leftSerial, "left")]);
        Assert.That(session.TranslateButton(button(20, 3, true)), Is.EqualTo((BmsAction.Key1, true)));

        session.UpdateDevices([]);
        session.UpdateDevices([device(30, "pad", rightSerial, "left")]);
        var fromLeftPort = duplicateSerial ? BmsAction.Key1 : BmsAction.P2Key1;
        var fromRightPort = duplicateSerial ? BmsAction.P2Key1 : BmsAction.Key1;
        Assert.That(session.TranslateButton(button(30, 3, true)), Is.EqualTo((fromLeftPort, true)));

        session.UpdateDevices([device(30, "pad", rightSerial, "left"), device(40, "pad", leftSerial, "right")]);
        Assert.That(session.TranslateButton(button(30, 3, true)), Is.EqualTo((fromLeftPort, true)));
        Assert.That(session.TranslateButton(button(40, 3, true)), Is.EqualTo((fromRightPort, true)));
    }

    [Test]
    public void MultipleButtonsCanRemainBoundToOneAction()
    {
        var session = new BmsControllerBindings(BmsLayoutVariant.Bme7K, new([new("pad")], []));
        session.UpdateDevices([device(10, "pad")]);

        Assert.That(session.TryRegisterButton(BmsAction.Key1, button(10, 3, true)), Is.True);
        Assert.That(session.TryRegisterButton(BmsAction.Key1, button(10, 4, true)), Is.True);
        Assert.That(session.GetProfile().Buttons, Is.EquivalentTo(new[]
        {
            new BmsControllerButtonBinding(0, 3, BmsAction.Key1),
            new BmsControllerButtonBinding(0, 4, BmsAction.Key1),
        }));
    }

    [TestCase(BmsLayoutVariant.Pms9K, BmsAction.PmsKey9)]
    [TestCase(BmsLayoutVariant.Bme7K2P, BmsAction.ScratchReverse, TestName = "PreservesSeparate7KAnd7K2PProfilesThroughRealmReopenAndReset")]
    public void PreservesExistingBindingsAndPersistsPerVariantThroughReopen(BmsLayoutVariant otherVariant, BmsAction otherAction)
    {
        using var host = new TestRunHeadlessGameHost($"{nameof(BmsControllerBindingsTest)}-{Guid.NewGuid()}");
        var game = new ConfigTestGame(() =>
        {
            using var storage = new TemporaryNativeStorage($"{nameof(BmsControllerBindingsTest)}-{Guid.NewGuid()}", host);
            var ruleset = new BmsRuleset().RulesetInfo;
            const string database = "client.realm";
            var keyboard = new RealmKeyBinding(BmsAction.Key1, new KeyCombination(InputKey.Q), ruleset.ShortName, (int)BmsLayoutVariant.Bme7K);
            var conventionalPad = new RealmKeyBinding(GlobalAction.Back, new KeyCombination(InputKey.Joystick1));
            var existing = bindingRows([keyboard, conventionalPad]);
            var legacy = JsonSerializer.Serialize(new Dictionary<BmsLayoutVariant, BmsControllerProfile>
            {
                [BmsLayoutVariant.Bme7K] = new([new("a", "serial")], [new(0, 5, BmsAction.Scratch)]),
                [otherVariant] = new([new("b")], [new(0, 5, otherAction)]),
            });
            Guid bmsSetupId = default;
            Guid otherSetupId = default;

            using (var realm = new RealmAccess(storage, database))
            using (var config = new BmsRulesetConfigManager(new SettingsStore(realm), ruleset))
            {
                realm.Write(r => { r.Add(keyboard); r.Add(conventionalPad); });
                Assert.That(config.GetControllerProfiles()!.Setups, Is.Empty);
                config.SetValue(BmsRulesetSetting.ControllerProfilesV1, legacy);
                var profiles = config.GetControllerProfiles()!;
                bmsSetupId = profiles.Selected[BmsLayoutVariant.Bme7K];
                otherSetupId = profiles.Selected[otherVariant];
                Assert.That(bmsSetupId, Is.Not.EqualTo(otherSetupId));
                Assert.That(config.Get<string>(BmsRulesetSetting.ControllerProfilesV1), Is.EqualTo(legacy));

                Assert.That(config.Save(), Is.True);
            }

            using (var realm = new RealmAccess(storage, database))
            using (var config = new BmsRulesetConfigManager(new SettingsStore(realm), ruleset))
            {
                var profiles = config.GetControllerProfiles()!;
                var bms = new BmsControllerBindings(BmsLayoutVariant.Bme7K, profiles.GetBindings(profiles.Setups.Single(setup => setup.Id == bmsSetupId)));
                var other = new BmsControllerBindings(otherVariant, profiles.GetBindings(profiles.Setups.Single(setup => setup.Id == otherSetupId)));

                bms.UpdateDevices([device(23, "a", "serial"), device(17, "b")]);
                other.UpdateDevices([device(17, "b"), device(23, "a", "serial")]);
                Assert.That(bms.TranslateButton(button(23, 5, true)), Is.EqualTo((BmsAction.Scratch, true)));
                Assert.That(bms.TranslateButton(button(17, 5, true)), Is.Null);
                Assert.That(other.TranslateButton(button(17, 5, true)), Is.EqualTo((otherAction, true)));
                Assert.That(other.TranslateButton(button(23, 5, true)), Is.Null);
                Assert.That(config.TryUpdateControllerProfiles(profiles => profiles.ResetBindings(bmsSetupId)), Is.True);
                Assert.That(config.Save(), Is.True);
            }

            using (var realm = new RealmAccess(storage, database))
            using (var config = new BmsRulesetConfigManager(new SettingsStore(realm), ruleset))
            {
                var profiles = config.GetControllerProfiles()!;
                Assert.That(profiles.Setups.Single(setup => setup.Id == bmsSetupId).Buttons, Is.Empty);
                Assert.That(profiles.Setups.Single(setup => setup.Id == otherSetupId).Buttons, Is.EqualTo(new[] { new BmsControllerButtonBinding(0, 5, otherAction) }));
                Assert.That(config.Get<string>(BmsRulesetSetting.ControllerProfilesV1), Is.EqualTo(legacy));

                Assert.That(realm.Run(r => bindingRows(r.All<RealmKeyBinding>().ToArray())), Is.EquivalentTo(existing));
            }
        });

        host.Run(game);

        if (game.Error != null)
            throw game.Error;
    }

    [Test]
    public void RejectsInvalidProfilesAndPreservesUnreadableStorage()
    {
        using var config = new BmsRulesetConfigManager(null, new BmsRuleset().RulesetInfo);
        Assert.That(new BmsControllerProfile([], []).IsValidFor(BmsLayoutVariant.Pms9K2P), Is.False);
        Assert.That(new BmsControllerProfile([new("b")], [new(0, 1, BmsAction.Scratch)]).IsValidFor(BmsLayoutVariant.Pms9K), Is.False);
        Assert.That(new BmsControllerProfile([new("b")], [new(1, 1, BmsAction.PmsKey1)]).IsValidFor(BmsLayoutVariant.Pms9K), Is.False);
        Assert.That(new BmsControllerProfile([new("b")], [new(0, 1, BmsAction.PmsKey1), new(0, 1, BmsAction.PmsKey2)])
                            .IsValidFor(BmsLayoutVariant.Pms9K), Is.False);

        config.SetValue(BmsRulesetSetting.ControllerProfilesV1, "{broken");
        Assert.That(config.GetControllerProfiles(), Is.Null);
        Assert.That(config.TryUpdateControllerProfiles(profiles => profiles), Is.False);
        Assert.That(config.Get<string>(BmsRulesetSetting.ControllerProfilesV1), Is.EqualTo("{broken"));
        Assert.That(config.Get<string>(BmsRulesetSetting.ControllerProfilesV2), Is.Empty);

        config.SetValue(BmsRulesetSetting.ControllerProfilesV1, string.Empty);
        config.SetValue(BmsRulesetSetting.ControllerProfilesV2, """{"Controllers":{},"Setups":[],"Selected":{"Bme7K":"20000000-0000-0000-0000-000000000001"}}""");
        Assert.That(config.GetControllerProfiles(), Is.Null);
        Assert.That(config.TryUpdateControllerProfiles(profiles => profiles), Is.False);
        Assert.That(config.Get<string>(BmsRulesetSetting.ControllerProfilesV2), Does.Contain("20000000-0000-0000-0000-000000000001"));
    }

    [Test]
    public void RetainsIndependentControllersDisksAndFirmwareAcrossRealmReopen()
    {
        using var host = new TestRunHeadlessGameHost($"{nameof(BmsControllerBindingsTest)}-{Guid.NewGuid()}");
        var game = new ConfigTestGame(() =>
        {
            using var storage = new TemporaryNativeStorage($"{nameof(BmsControllerBindingsTest)}-{Guid.NewGuid()}", host);
            var ruleset = new BmsRuleset().RulesetInfo;
            BmsControllerSlot phoenix = new(Guid.NewGuid(), Guid.NewGuid());
            var digital = phoenix with { FirmwareId = Guid.NewGuid() };
            BmsControllerSlot yuan = new(Guid.NewGuid(), Guid.NewGuid());
            BmsControllerSlot pms = new(Guid.NewGuid(), Guid.NewGuid());
            var seven = new BmsControllerSetup(Guid.NewGuid(), BmsLayoutVariant.Bme7K, [phoenix],
                [new(0, 2, BmsAction.Key1)], [new(0, 0, BmsAction.Scratch)]);
            var right = new BmsControllerSetup(Guid.NewGuid(), BmsLayoutVariant.Bme7K2P, [phoenix], [], [new(0, 0, BmsAction.Scratch)]);
            var dp = new BmsControllerSetup(Guid.NewGuid(), BmsLayoutVariant.Bme7KDouble, [phoenix],
                [], [new(0, 0, BmsAction.Scratch), new(0, 1, BmsAction.P2Scratch)]);
            var other = new BmsControllerSetup(Guid.NewGuid(), BmsLayoutVariant.Bme7K, [yuan], [new(0, 4, BmsAction.Key2)], []);
            var pop = new BmsControllerSetup(Guid.NewGuid(), BmsLayoutVariant.Pms9K, [pms], [new(0, 8, BmsAction.PmsKey9)], []);
            var firmware = new BmsControllerSetup(Guid.NewGuid(), BmsLayoutVariant.Bme7K, [digital], [new(0, 5, BmsAction.ScratchReverse)], []);
            var profiles = new BmsControllerProfiles(new()
            {
                [phoenix.ControllerId] = new("PHOENIXWAN", new()
                {
                    [phoenix.FirmwareId] = new(new("analog", "one"), [new(BmsControllerScratchKind.Analog, 0, 256, 1440, 73),
                        new(BmsControllerScratchKind.Analog, 1, 1024, 720, 25, true)]),
                    [digital.FirmwareId] = new(new("buttons", "one"), [new(BmsControllerScratchKind.Digital)]),
                }),
                [yuan.ControllerId] = new("YuanCon", new() { [yuan.FirmwareId] = new(new("yuan", "two"), []) }),
                [pms.ControllerId] = new("PMS", new() { [pms.FirmwareId] = new(new("pms", "three"), []) }),
            }, [seven, right, dp, other, pop, firmware], new()
            {
                [BmsLayoutVariant.Bme7K] = seven.Id,
                [BmsLayoutVariant.Bme7K2P] = right.Id,
                [BmsLayoutVariant.Bme7KDouble] = dp.Id,
                [BmsLayoutVariant.Pms9K] = pop.Id,
            });

            using (var realm = new RealmAccess(storage, "profiles.realm"))
            using (var config = new BmsRulesetConfigManager(new SettingsStore(realm), ruleset))
            {
                Assert.That(config.TryUpdateControllerProfiles(_ => profiles), Is.True);
                Assert.That(config.TryUpdateControllerProfiles(current =>
                {
                    current.Selected[BmsLayoutVariant.Bme7K] = other.Id;
                    return current;
                }), Is.True);
                Assert.That(config.Save(), Is.True);
            }

            using (var realm = new RealmAccess(storage, "profiles.realm"))
            using (var config = new BmsRulesetConfigManager(new SettingsStore(realm), ruleset))
            {
                var reloaded = config.GetControllerProfiles()!;
                Assert.That(reloaded.Selected[BmsLayoutVariant.Bme7K], Is.EqualTo(other.Id));
                var assignments = reloaded.Setups.ToDictionary(setup => setup.Id);
                Assert.That(assignments[seven.Id].Buttons.Single(), Is.EqualTo(new BmsControllerButtonBinding(0, 2, BmsAction.Key1)));
                Assert.That(assignments[pop.Id].Buttons.Single().Action, Is.EqualTo(BmsAction.PmsKey9));
                Assert.That(assignments[right.Id].Devices.Single(), Is.EqualTo(assignments[seven.Id].Devices.Single()));
                Assert.That(reloaded.GetFirmware(phoenix).Disks.Select(disk => (disk.Axis, disk.Period, disk.UnitsPerTurn, disk.Deadzone, disk.Inverted)),
                    Is.EqualTo(new[] { ((byte?)0, (int?)256, (int?)1440, 73m, false), ((byte?)1, (int?)1024, (int?)720, 25m, true) }));
                Assert.That(reloaded.GetFirmware(digital).Disks.Single().Kind, Is.EqualTo(BmsControllerScratchKind.Digital));
                Assert.That(assignments[dp.Id].Scratch.Select(binding => (binding.Disk, binding.Action)),
                    Is.EqualTo(new[] { (0, BmsAction.Scratch), (1, BmsAction.P2Scratch) }));
                Assert.That(config.TryUpdateControllerProfiles(current => current.ResetBindings(seven.Id)), Is.True);
                Assert.That(config.TryUpdateControllerProfiles(current =>
                {
                    current.Selected[BmsLayoutVariant.Bme7K] = seven.Id;
                    return current;
                }), Is.True);
                Assert.That(config.Save(), Is.True);
            }

            using (var realm = new RealmAccess(storage, "profiles.realm"))
            using (var config = new BmsRulesetConfigManager(new SettingsStore(realm), ruleset))
            {
                var reloaded = config.GetControllerProfiles()!;
                var assignments = reloaded.Setups.ToDictionary(setup => setup.Id);
                Assert.That(reloaded.Selected[BmsLayoutVariant.Bme7K], Is.EqualTo(seven.Id));
                Assert.That(assignments[seven.Id].Buttons, Is.Empty);
                Assert.That(assignments[seven.Id].Scratch, Is.Empty);
                Assert.That(assignments[other.Id].Buttons.Single().Action, Is.EqualTo(BmsAction.Key2));
                Assert.That(assignments[firmware.Id].Buttons.Single().Action, Is.EqualTo(BmsAction.ScratchReverse));
                Assert.That(reloaded.GetFirmware(phoenix).Disks.Select(disk => disk.Deadzone), Is.EqualTo(new[] { 73m, 25m }));
                Assert.That(reloaded.Controllers.Keys, Is.EquivalentTo(new[] { phoenix.ControllerId, yuan.ControllerId, pms.ControllerId }));
            }
        });
        host.Run(game);
        if (game.Error != null)
            throw game.Error;
    }

    [Test]
    public void ReopensAPendingScratchAssignmentAndCalibratesWithoutRebinding()
    {
        using var host = new TestRunHeadlessGameHost($"{nameof(BmsControllerBindingsTest)}-{Guid.NewGuid()}");
        var game = new ConfigTestGame(() =>
        {
            using var storage = new TemporaryNativeStorage($"{nameof(BmsControllerBindingsTest)}-{Guid.NewGuid()}", host);
            var ruleset = new BmsRuleset().RulesetInfo;
            var slot = new BmsControllerSlot(Guid.NewGuid(), Guid.NewGuid());
            var disk = new BmsControllerDisk(BmsControllerScratchKind.Analog, 0);
            var setup = new BmsControllerSetup(Guid.NewGuid(), BmsLayoutVariant.Bme7K, [slot], [], [new(0, 0, BmsAction.Scratch)]);
            using (var realm = new RealmAccess(storage, "scratch.realm"))
            using (var config = new BmsRulesetConfigManager(new SettingsStore(realm), ruleset))
            {
                Assert.That(config.TryUpdateControllerProfiles(_ => new(new()
                {
                    [slot.ControllerId] = new("controller", new() { [slot.FirmwareId] = new(new("model"), [disk]) }),
                }, [setup], new() { [setup.Variant] = setup.Id })), Is.True);
                Assert.That(config.Save(), Is.True);
            }

            using (var realm = new RealmAccess(storage, "scratch.realm"))
            using (var config = new BmsRulesetConfigManager(new SettingsStore(realm), ruleset))
            {
                Assert.That(config.GetControllerProfiles()!.Setups.Single().Scratch, Is.EqualTo(setup.Scratch));
                Assert.That(config.GetControllerProfiles()!.GetFirmware(slot).Disks.Single(), Is.EqualTo(disk));
                Assert.That(config.TryUpdateControllerProfiles(profiles =>
                {
                    var controller = profiles.Controllers[slot.ControllerId];
                    controller.Firmware[slot.FirmwareId] = profiles.GetFirmware(slot) with
                    {
                        Disks = [disk with { Period = 65536, UnitsPerTurn = 720 }],
                    };
                    return profiles;
                }), Is.True);
                Assert.That(config.Save(), Is.True);
            }

            using (var realm = new RealmAccess(storage, "scratch.realm"))
            using (var config = new BmsRulesetConfigManager(new SettingsStore(realm), ruleset))
            {
                var profiles = config.GetControllerProfiles()!;
                Assert.That(profiles.Setups.Single().Scratch, Is.EqualTo(setup.Scratch));
                Assert.That(profiles.GetFirmware(slot).Disks.Single(), Is.EqualTo(new BmsControllerDisk(BmsControllerScratchKind.Analog, 0, 65536, 720)));
            }
        });
        host.Run(game);
        if (game.Error != null)
            throw game.Error;
    }

    [Test]
    public void ReopensExplicitUnassignedForAllEightVariantsAndKeepsOneSidedSetups()
    {
        using var host = new TestRunHeadlessGameHost($"{nameof(BmsControllerBindingsTest)}-{Guid.NewGuid()}");
        var game = new ConfigTestGame(() =>
        {
            using var storage = new TemporaryNativeStorage($"{nameof(BmsControllerBindingsTest)}-{Guid.NewGuid()}", host);
            var ruleset = new BmsRuleset().RulesetInfo;
            BmsLayoutVariant[] variants = [BmsLayoutVariant.Bms5K, BmsLayoutVariant.Bms5K2P, BmsLayoutVariant.Bme7K,
                BmsLayoutVariant.Bme7K2P, BmsLayoutVariant.Pms9K, BmsLayoutVariant.Bms5KDouble,
                BmsLayoutVariant.Bme7KDouble, BmsLayoutVariant.Pms9KDouble];
            var slot = new BmsControllerSlot(Guid.NewGuid(), Guid.NewGuid());
            BmsControllerSetup[] setups = [
                new(Guid.NewGuid(), BmsLayoutVariant.Bms5KDouble, [slot], [new(0, 2, BmsAction.Key1)], [], 1),
                new(Guid.NewGuid(), BmsLayoutVariant.Bme7KDouble, [slot], [], [new(0, 1, BmsAction.P2Scratch)], 2),
                new(Guid.NewGuid(), BmsLayoutVariant.Pms9KDouble, [slot], [new(0, 8, BmsAction.P2PmsKey9)], [], 2),
            ];
            using (var realm = new RealmAccess(storage, "selections.realm"))
            using (var config = new BmsRulesetConfigManager(new SettingsStore(realm), ruleset))
            {
                Assert.That(config.TryUpdateControllerProfiles(_ => new(new()
                {
                    [slot.ControllerId] = new("physical", new()
                    {
                        [slot.FirmwareId] = new(new("device"), [new(BmsControllerScratchKind.Analog, 0),
                            new(BmsControllerScratchKind.Analog, 1, 1024, 720, 25, true)]),
                    }),
                }, setups, variants.ToDictionary(variant => variant, _ => Guid.Empty))), Is.True);
                Assert.That(config.Save(), Is.True);
            }

            using (var realm = new RealmAccess(storage, "selections.realm"))
            using (var config = new BmsRulesetConfigManager(new SettingsStore(realm), ruleset))
            {
                var profiles = config.GetControllerProfiles()!;
                Assert.That(profiles.Selected.Keys, Is.EquivalentTo(variants));
                Assert.That(profiles.Selected.Values, Is.All.EqualTo(Guid.Empty));
                Assert.That(profiles.Setups.Select(setup => setup.Player), Is.EqualTo(new[] { 1, 2, 2 }));
                Assert.That(profiles.Setups[0].Buttons, Is.EqualTo(setups[0].Buttons));
                Assert.That(profiles.Setups[1].Scratch, Is.EqualTo(setups[1].Scratch));
                Assert.That(profiles.Setups[2].Buttons, Is.EqualTo(setups[2].Buttons));
                Assert.That(profiles.GetFirmware(slot).Disks[1], Is.EqualTo(new BmsControllerDisk(BmsControllerScratchKind.Analog, 1, 1024, 720, 25, true)));
                Assert.That(config.TryUpdateControllerProfiles(current =>
                {
                    current.Selected.Remove(BmsLayoutVariant.Bme7K);
                    foreach (var setup in setups)
                        current.Selected[setup.Variant] = setup.Id;
                    return current;
                }), Is.True);
                Assert.That(config.Save(), Is.True);
            }

            using (var realm = new RealmAccess(storage, "selections.realm"))
            using (var config = new BmsRulesetConfigManager(new SettingsStore(realm), ruleset))
            {
                var selected = config.GetControllerProfiles()!.Selected;
                Assert.That(selected.ContainsKey(BmsLayoutVariant.Bme7K), Is.False);
                Assert.That(selected[BmsLayoutVariant.Bme7K2P], Is.EqualTo(Guid.Empty));
                foreach (var setup in setups)
                    Assert.That(selected[setup.Variant], Is.EqualTo(setup.Id));
            }
        });
        host.Run(game);
        if (game.Error != null)
            throw game.Error;
    }

    [Test]
    public void LegacyMigrationSharesOnlyUnambiguousPhysicalIdentities()
    {
        using var config = new BmsRulesetConfigManager(null, new BmsRuleset().RulesetInfo);
        var known = new BmsControllerDeviceIdentity("serial pad", "genuine");
        var ambiguous = new BmsControllerDeviceIdentity("anonymous pad");
        config.SetValue(BmsRulesetSetting.ControllerProfilesV1, JsonSerializer.Serialize(new Dictionary<BmsLayoutVariant, BmsControllerProfile>
        {
            [BmsLayoutVariant.Bme7K] = new([known], [new(0, 1, BmsAction.Key1)]),
            [BmsLayoutVariant.Bme7K2P] = new([known], [new(0, 2, BmsAction.Key2)]),
            [BmsLayoutVariant.Bme7KDouble] = new([ambiguous, ambiguous], [new(0, 0, BmsAction.Key1), new(1, 0, BmsAction.P2Key1)]),
        }));

        var setups = config.GetControllerProfiles()!.Setups.ToDictionary(setup => setup.Variant);
        Assert.That(setups[BmsLayoutVariant.Bme7K].Devices.Single(), Is.EqualTo(setups[BmsLayoutVariant.Bme7K2P].Devices.Single()));
        var dp = setups[BmsLayoutVariant.Bme7KDouble];
        Assert.That(dp.Devices[0].ControllerId, Is.Not.EqualTo(dp.Devices[1].ControllerId));
        Assert.That(dp.Buttons.Select(binding => (binding.DeviceSlot, binding.Action)),
            Is.EqualTo(new[] { (0, BmsAction.Key1), (1, BmsAction.P2Key1) }));
    }

    [Test]
    public void DistinguishesIncompatibleJoystickShapesWithTheSameModelAndSerial()
    {
        var session = new BmsControllerBindings(BmsLayoutVariant.Bme7K, new(
            [new("same-model", "same-unit", Axes: 2, Buttons: 12), new("same-model", "same-unit", Axes: 0, Buttons: 16)],
            [new(0, 3, BmsAction.Key1), new(1, 3, BmsAction.ScratchReverse)]));
        var analog = device(12, "same-model", "same-unit") with { Axes = 2, Buttons = 12 };
        session.UpdateDevices([analog]);
        Assert.That(session.TranslateButton(button(12, 3, true)), Is.EqualTo((BmsAction.Key1, true)));
        var digital = analog with { Id = 27, Axes = 0, Buttons = 16 };
        session.UpdateDevices([digital]);
        Assert.That(session.TranslateButton(button(12, 3, true)), Is.Null);
        Assert.That(session.TranslateButton(button(27, 3, true)), Is.EqualTo((BmsAction.ScratchReverse, true)));
        session.UpdateDevices([digital with { Id = 35, Buttons = 15 }]);
        Assert.That(session.TranslateButton(button(35, 3, true)), Is.Null);
    }

    private static BmsControllerEvent button(uint id, byte channel, bool down) =>
        new(BmsControllerEventKind.Button, id, 1, channel, down ? (short)1 : (short)0);

    private static BmsControllerDevice device(uint id, string model, string? serial = null, string? path = null) =>
        new(id, model, null, serial, path);

    private static (Guid, string?, int?, int, string)[] bindingRows(IEnumerable<RealmKeyBinding> bindings) =>
        bindings.Select(binding => (binding.ID, binding.RulesetName, binding.Variant, binding.ActionInt, binding.KeyCombinationString)).ToArray();

    private partial class ConfigTestGame(Action work) : Framework.Game
    {
        internal Exception? Error { get; private set; }

        protected override void LoadComplete()
        {
            base.LoadComplete();

            Scheduler.Add(() =>
            {
                try
                {
                    work();
                }
                catch (Exception exception)
                {
                    Error = exception;
                }
                finally
                {
                    Exit();
                }
            });
        }
    }
}
