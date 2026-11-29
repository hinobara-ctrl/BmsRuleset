#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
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

namespace osu.Game.Rulesets.BmsRuleset.Tests.Normal.Gameplay.Input;

public partial class BmsControllerBindingsTest
{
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
        Assert.That(session.TryRegisterButton(BmsAction.IncreaseScrollSpeed, presses[0].Event), Is.False);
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

            using (var realm = new RealmAccess(storage, database))
            using (var config = new BmsRulesetConfigManager(new SettingsStore(realm), ruleset))
            {
                realm.Write(r => { r.Add(keyboard); r.Add(conventionalPad); });
                Assert.That(config.GetControllerProfile(BmsLayoutVariant.Bme7K), Is.Null);
                Assert.That(config.TrySaveControllerProfile(BmsLayoutVariant.Bme7K, new([new("a", "serial")], [new(0, 5, BmsAction.Scratch)])), Is.True);
                Assert.That(config.TrySaveControllerProfile(otherVariant, new([new("b")], [new(0, 5, otherAction)])), Is.True);
                Assert.That(config.Save(), Is.True);
            }

            using (var realm = new RealmAccess(storage, database))
            using (var config = new BmsRulesetConfigManager(new SettingsStore(realm), ruleset))
            {
                var bms = new BmsControllerBindings(BmsLayoutVariant.Bme7K, config.GetControllerProfile(BmsLayoutVariant.Bme7K)!);
                var other = new BmsControllerBindings(otherVariant, config.GetControllerProfile(otherVariant)!);
                bms.UpdateDevices([device(23, "a", "serial"), device(17, "b")]);
                other.UpdateDevices([device(17, "b"), device(23, "a", "serial")]);
                Assert.That(bms.TranslateButton(button(23, 5, true)), Is.EqualTo((BmsAction.Scratch, true)));
                Assert.That(bms.TranslateButton(button(17, 5, true)), Is.Null);
                Assert.That(other.TranslateButton(button(17, 5, true)), Is.EqualTo((otherAction, true)));
                Assert.That(other.TranslateButton(button(23, 5, true)), Is.Null);
                Assert.That(config.TrySaveControllerProfile(BmsLayoutVariant.Bme7K, null), Is.True);
                Assert.That(config.Save(), Is.True);
            }

            using (var realm = new RealmAccess(storage, database))
            using (var config = new BmsRulesetConfigManager(new SettingsStore(realm), ruleset))
            {
                Assert.That(config.GetControllerProfile(BmsLayoutVariant.Bme7K), Is.Null);
                Assert.That(config.GetControllerProfile(otherVariant)!.Buttons, Is.EqualTo(new[] { new BmsControllerButtonBinding(0, 5, otherAction) }));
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
        Assert.That(config.TrySaveControllerProfile(BmsLayoutVariant.Pms9K2P, new([], [])), Is.False);
        Assert.That(config.TrySaveControllerProfile(BmsLayoutVariant.Pms9K, new([new("b")], [new(0, 1, BmsAction.Scratch)])), Is.False);
        Assert.That(config.TrySaveControllerProfile(BmsLayoutVariant.Pms9K, new([new("b")], [new(1, 1, BmsAction.PmsKey1)])), Is.False);
        Assert.That(config.TrySaveControllerProfile(BmsLayoutVariant.Pms9K,
            new([new("b")], [new(0, 1, BmsAction.PmsKey1), new(0, 1, BmsAction.PmsKey2)])), Is.False);
        Assert.That(config.GetControllerProfile(BmsLayoutVariant.Pms9K), Is.Null);

        config.SetValue(BmsRulesetSetting.ControllerProfilesV1, "{broken");
        Assert.That(config.GetControllerProfile(BmsLayoutVariant.Pms9K), Is.Null);
        Assert.That(config.TrySaveControllerProfile(BmsLayoutVariant.Pms9K, new([new("b")], [])), Is.False);
        Assert.That(config.Get<string>(BmsRulesetSetting.ControllerProfilesV1), Is.EqualTo("{broken"));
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
