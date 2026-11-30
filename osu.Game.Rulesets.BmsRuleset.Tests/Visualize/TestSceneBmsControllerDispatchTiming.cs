#nullable enable
using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using NUnit.Framework;
using osu.Framework.Graphics;
using osu.Framework.Input;
using osu.Framework.Input.StateChanges;
using osu.Framework.Testing;
using osu.Framework.Timing;
using osu.Game.Beatmaps;
using osu.Game.Rulesets.BmsRuleset.Beatmaps;
using osu.Game.Rulesets.BmsRuleset.Beatmaps.Objects;
using osu.Game.Rulesets.BmsRuleset.BmsParser;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Configuration;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Mods;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Replays;
using osu.Game.Rulesets.BmsRuleset.Gameplay.Scoring;
using osu.Game.Rulesets.BmsRuleset.IO.Input;
using osu.Game.Rulesets.BmsRuleset.Tests.Normal.Gameplay.Input;
using osu.Game.Rulesets.BmsRuleset.UI.Gameplay;
using osu.Game.Rulesets.Scoring;
using osu.Game.Screens.Play;
using osu.Game.Tests.Visual;
using osuTK.Input;
using SDL;

namespace osu.Game.Rulesets.BmsRuleset.Tests.Visualize;

[HeadlessTest]
[NonParallelizable]
public partial class TestSceneBmsControllerDispatchTiming : BmsPlayerTestScene
{
    private BmsLongNoteMode? longNoteMode;
    private bool mineAtCheckpoint;
    private BmsLayoutVariant layout = BmsLayoutVariant.Bme7K;

    protected override TestPlayer CreatePlayer(Ruleset ruleset) => CreateBmsPlayer(null);

    protected override IBeatmap CreateBeatmap(RulesetInfo ruleset)
    {
        var beatmap = new BmsBeatmap
        {
            LayoutVariant = layout, TotalColumns = BmsLayout.GetTotalColumns(layout), Rank = 2,
            HitObjects = [new BmsNote { StartTime = 3000, Column = 1 }, new BmsNote { StartTime = 3030, Column = 2 },
                new BmsNote { StartTime = 10000, Column = 1 }],
        };
        if (longNoteMode is { } mode)
        {
            beatmap.LockedLongNoteMode = mode;
            beatmap.HitObjects = [new BmsLongNote { StartTime = 3000, Duration = 600, Column = 0 }, new BmsNote { StartTime = 10000, Column = 1 }];
        }
        if (mineAtCheckpoint)
            beatmap.HitObjects.Add(new BmsLandmine { StartTime = 3005, Column = 1, LandmineDamagePercent = 10 });
        BmsTestBeatmaps.SetupBeatmapInfo(beatmap, ruleset);
        return beatmap;
    }

    [Test]
    public void ExistingActionDispatchCollapsesDistinctTimesIntoTheCurrentFrame()
    {
        AddStep("load player", () => { longNoteMode = null; mineAtCheckpoint = false; layout = BmsLayoutVariant.Bme7K; LoadPlayer(); });
        AddUntilStep("player ready", () => Player.IsLoaded && Player.LoadedBeatmapSuccessfully && Player.Alpha == 1);
        AddStep("attach live recorder and freeze at 3040 ms", () =>
        {
            Player.DrawableRuleset.SetRecordTarget(Player.Score);
            Player.GameplayClockContainer.Seek(3040);
            typeof(GameplayClockContainer).GetMethod("StopGameplayClock", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(Player.GameplayClockContainer, null);
        });
        AddUntilStep("recorder and frozen clock ready", () => input.Recorder?.IsLoaded == true
            && Math.Abs(Player.DrawableRuleset.FrameStableClock.CurrentTime - 3040) < 0.001);
        AddStep("deliver a burst whose source times are 3000, 3010, 3030 and 3035 ms", () =>
        {
            Assert.That(Player.DrawableRuleset.FrameStableClock.CurrentTime, Is.EqualTo(3040));
            // The current action APIs have no parameter for the source timestamps.
            input.KeyBindingContainer.TriggerPressed(BmsAction.Key1);
            input.KeyBindingContainer.TriggerReleased(BmsAction.Key1);
            input.KeyBindingContainer.TriggerPressed(BmsAction.Key2);
            input.KeyBindingContainer.TriggerReleased(BmsAction.Key2);
            var actions = Player.Score.Replay.Frames.OfType<BmsReplayFrame>().Where(frame => frame.Time == 3040).ToArray();
            Assert.That(actions.TakeLast(4).Select(frame => string.Join(",", frame.Actions)), Is.EqualTo(new[] { "Key1", "", "Key2", "" }));
            TestContext.Out.WriteLine($"Source 3000/3010/3030/3035 ms; replay {string.Join('/', actions.TakeLast(4).Select(frame => frame.Time))} ms.");
        });
        AddAssert("both judges used the dispatch frame", () =>
        {
            var observations = ((BmsScoreProcessor)Player.ScoreProcessor).JudgementEvents
                .SelectMany(result => result.TimingObservations).ToArray();
            TestContext.Out.WriteLine($"Note judgement times {string.Join('/', observations.Select(result => result.ActualTime))} ms.");
            Assert.That(observations.Select(result => result.ActualTime), Is.EqualTo(new double[] { 3040, 3040 }));
            return true;
        });
    }

    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void TimedDispatchPreservesPendingEdgesAndOnlyAdjustsAlreadyConsolidatedTime(bool oneLateEvent, bool sameFrame)
    {
        var checkpoint = oneLateEvent ? 3005 : 2990;
        var firstEdge = oneLateEvent ? 3005.0000000000005 : 3000;
        AddStep("load player", () => { longNoteMode = null; mineAtCheckpoint = oneLateEvent; layout = BmsLayoutVariant.Bme7K; LoadPlayer(); });
        AddUntilStep("player ready", () => Player.IsLoaded && Player.LoadedBeatmapSuccessfully && Player.Alpha == 1);
        AddStep("attach recorder and freeze before controller burst", () =>
        {
            Player.DrawableRuleset.SetRecordTarget(Player.Score);
            Player.GameplayClockContainer.Seek(checkpoint);
            typeof(GameplayClockContainer).GetMethod("StopGameplayClock", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(Player.GameplayClockContainer, null);
        });
        AddUntilStep("checkpoint consolidated and recorder loaded", () => input.Recorder?.IsLoaded == true
            && Playfield.LastJudgementFrame == checkpoint);
        AddStep("deliver the pending burst to the BMS timestamp bridge", () =>
        {
            var originalClock = input.Clock;
            var playfieldClock = Playfield.Clock;
            var sourceClock = new ManualClock { CurrentTime = checkpoint, Rate = 1 };
            var frameClock = new FramedClock(sourceClock);
            frameClock.ProcessFrame();
            input.Clock = frameClock;
            Playfield.Clock = frameClock;
            try
            {
                if (sameFrame)
                {
                    input.DispatchControllerAction(3_000_000_000, 3000, BmsAction.Key1, true);
                    input.Recorder!.RecordFrame(false);
                    Assert.That(Player.Score.Replay.Frames.Last().Time, Is.EqualTo(firstEdge));
                    var reloaded = BmsTestReplayArchive.RoundTrip(Player.Score);
                    Assert.That(BitConverter.DoubleToInt64Bits(reloaded.Replay.Frames.Last().Time),
                        Is.EqualTo(BitConverter.DoubleToInt64Bits(firstEdge)));
                }

                sourceClock.CurrentTime = 3040;
                frameClock.ProcessFrame();
                if (!sameFrame)
                    input.DispatchControllerAction(3_000_000_000, 3000, BmsAction.Key1, true);
                input.DispatchControllerAction(3_010_000_000, 3010, BmsAction.Key1, false);
                input.DispatchControllerAction(3_030_000_000, 3030, BmsAction.Key2, true);
                input.DispatchControllerAction(3_035_000_000, 3035, BmsAction.Key2, false);
                Playfield.UpdateSubTree();
            }
            finally
            {
                Playfield.Clock = playfieldClock;
                input.Clock = originalClock;
            }

            Assert.That(input.AdjustedControllerActions, Is.EqualTo(oneLateEvent ? 1 : 0));
            Assert.That(input.LargestControllerAdjustment, Is.EqualTo(oneLateEvent ? 5 : 0).Within(1e-10));
            if (oneLateEvent)
                Assert.That(input.LastTimingAdjustment, Is.EqualTo(new BmsControllerTimingAdjustment(
                    3_000_000_000, 3000, firstEdge, BmsControllerTimingCause.ConsolidatedFrame)));

            var frames = Player.Score.Replay.Frames.OfType<BmsReplayFrame>().Where(frame => frame.Time is >= 3000 and <= 3035).ToArray();
            Assert.That(frames.Select(frame => frame.Time), Is.EqualTo(new double[] { firstEdge, 3010, 3030, 3035 }));
            Assert.That(frames.Select(frame => string.Join(",", frame.Actions)), Is.EqualTo(new[] { "Key1", "", "Key2", "" }));
            TestContext.Out.WriteLine($"Recorded {string.Join('/', frames.Select(frame => frame.Time))} ms; adjustments: " +
                                      $"{input.AdjustedControllerActions}, largest: {input.LargestControllerAdjustment} ms.");

            var observations = ((BmsScoreProcessor)Player.ScoreProcessor).JudgementEvents.SelectMany(result => result.TimingObservations);
            Assert.That(observations.Select(result => result.ActualTime).ToArray(), Is.EqualTo(new double[] { firstEdge, 3030 }));
            var archived = BmsTestReplayArchive.RoundTrip(Player.Score);
            var replayed = BmsReplaySimulation.Run(Playfield.Beatmap, archived.Replay, archived.ScoreInfo);
            Assert.That(JsonSerializer.Serialize(replayed.Judgements), Is.EqualTo(JsonSerializer.Serialize(
                ((BmsScoreProcessor)Player.ScoreProcessor).JudgementEvents)));
            Assert.That(JsonSerializer.Serialize(replayed.Gauges), Is.EqualTo(JsonSerializer.Serialize(
                ((BmsHealthProcessor)Player.HealthProcessor).GaugeHistory)));
        });
    }

    [Test]
    public void VirtualControllerTraversesNativeCaptureAndKeepsConventionalAndPadSourcesIndependent()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Ignore("The SDL fixture uses Windows native window binaries.");

        AddStep("load game", () => { longNoteMode = null; mineAtCheckpoint = false; layout = BmsLayoutVariant.Bme7K; LoadPlayer(); });
        AddUntilStep("game ready", () => Player.IsLoaded && Player.LoadedBeatmapSuccessfully && Player.Alpha == 1);
        AddStep("exercise the physical routes and disconnect", () =>
        {
            using var virtualWindow = new BmsControllerSdlCaptureTest.FrameworkWindow();
            var id = virtualWindow.AttachJoystick(false);
            using var settings = virtualProfiles(virtualWindow, id, BmsLayoutVariant.Bme7K,
                [new(0, 0, BmsAction.Key1), new(0, 1, BmsAction.Key1), new(0, 2, BmsAction.IncreaseScrollSpeed)],
                [new(0, 0, BmsAction.Scratch)]);
            input.MaintainControllers(virtualWindow.Window, settings, true);
            try
            {
                void update() => input.UpdateSubTree();
                bool held(BmsAction action) => input.KeyBindingContainer.PressedActions.Contains(action);
                var parent = input.FindClosestParent<InputManager>()!;
                void key(Key button, bool pressed)
                {
                    parent.CurrentState.Keyboard.Keys.SetPressed(button, pressed);
                    new KeyboardKeyInput(button, pressed).Apply(input.CurrentState, input);
                }

                update();
                virtualWindow.SetAxis(id, 0, 400);
                update();
                Assert.That(held(BmsAction.Scratch), Is.False, "Initial displacement predates the baseline marker");
                virtualWindow.SetAxis(id, 0, 415);
                update();
                Assert.That(held(BmsAction.Scratch), Is.True);

                key(Key.Z, true);
                Assert.That(held(BmsAction.Key1), Is.True);
                var speed = Playfield.ScrollController.ScrollSpeedMultiplier;
                key(Key.Up, true);
                key(Key.Up, false);
                var increased = Playfield.ScrollController.ScrollSpeedMultiplier;
                Assert.That(increased, Is.GreaterThan(speed));
                key(Key.Down, true);
                key(Key.Down, false);
                Assert.That(Playfield.ScrollController.ScrollSpeedMultiplier, Is.EqualTo(speed));
                virtualWindow.SetButton(id, 2, true);
                update();
                update();
                Assert.That(Playfield.ScrollController.ScrollSpeedMultiplier, Is.EqualTo(increased));
                virtualWindow.SetButton(id, 2, false);
                update();

                virtualWindow.SetButton(id, 0, true);
                virtualWindow.SetButton(id, 1, true);
                update();
                key(Key.Z, false);
                Assert.That(held(BmsAction.Key1), Is.True);
                virtualWindow.SetButton(id, 0, false);
                update();
                Assert.That(held(BmsAction.Key1), Is.True);

                virtualWindow.DetachJoystick(id);
                update();
                Assert.That(held(BmsAction.Key1), Is.False);
                Assert.That(held(BmsAction.Scratch), Is.False);
                var replacement = virtualWindow.AttachJoystick(false);
                Assert.That(replacement, Is.Not.EqualTo(id));
                virtualWindow.SetButton(replacement, 1, true);
                update();
                Assert.That(held(BmsAction.Key1), Is.True);
                key(Key.Z, true);
                virtualWindow.SetButton(replacement, 1, false);
                update();
                Assert.That(held(BmsAction.Key1), Is.True);
                key(Key.Z, false);
                Assert.That(held(BmsAction.Key1), Is.False);

                virtualWindow.SetButton(replacement, 1, true);
                update();
                key(Key.Z, true);
                settings.SetValue(BmsRulesetSetting.ControllerSupportEnabled, false);
                input.MaintainControllers(virtualWindow.Window, settings, true);
                Assert.That(held(BmsAction.Key1), Is.True, "Disabling the pad releases only the pad source");
                key(Key.Z, false);
                Assert.That(held(BmsAction.Key1), Is.False);

                settings.SetValue(BmsRulesetSetting.ControllerSupportEnabled, true);
                input.MaintainControllers(virtualWindow.Window, settings, true);
                update();
                Assert.That(held(BmsAction.Key1), Is.False, "Arming ignores a button that was already held");
                virtualWindow.SetButton(replacement, 1, false);
                virtualWindow.SetButton(replacement, 1, true);
                update();
                Assert.That(held(BmsAction.Key1), Is.True);
                Assert.That(settings.TryUpdateControllerProfiles(current => current with
                {
                    Setups = [current.Setups.Single() with { Buttons = [new(0, 1, BmsAction.Key2)] }],
                }), Is.True);
                input.MaintainControllers(virtualWindow.Window, settings, true);
                update();
                Assert.That(held(BmsAction.Key1), Is.False);
                Assert.That(held(BmsAction.Key2), Is.False);
                virtualWindow.SetButton(replacement, 1, false);
                virtualWindow.SetButton(replacement, 1, true);
                update();
                Assert.That(held(BmsAction.Key2), Is.True);
                input.MaintainControllers(virtualWindow.Window, settings, false);
                Assert.That(held(BmsAction.Key2), Is.False);
            }
            finally
            {
                input.StopControllers();
            }
        });
    }

    [TestCase(1.0)]
    [TestCase(1.5)]
    public void VirtualDoublePlayPreservesInterleavedDeadlineAndButtonTimes(double rate)
    {
        if (!OperatingSystem.IsWindows())
            Assert.Ignore("The SDL fixture uses Windows native window binaries.");

        AddStep("load double play", () =>
        {
            longNoteMode = null;
            mineAtCheckpoint = false;
            layout = BmsLayoutVariant.Bme7KDouble;
            if (rate == 1.5)
                LoadPlayer([new BmsModDoubleTime()]);
            else
                LoadPlayer();
        });
        AddUntilStep("game ready", () => Player.IsLoaded && Player.LoadedBeatmapSuccessfully && Player.Alpha == 1);
        AddStep("attach recorder and freeze before any notes", () =>
        {
            Player.DrawableRuleset.SetRecordTarget(Player.Score);
            Player.GameplayClockContainer.Seek(2700);
            typeof(GameplayClockContainer).GetMethod("StopGameplayClock", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(Player.GameplayClockContainer, null);
        });
        AddUntilStep("recorder and closed frame ready", () => input.Recorder?.IsLoaded == true && Playfield.LastJudgementFrame == 2700);
        AddStep("dispatch two physical axes and a key from one SDL window", () =>
        {
            using var virtualWindow = new BmsControllerSdlCaptureTest.FrameworkWindow();
            var id = virtualWindow.AttachJoystick(false);
            virtualWindow.SetAxis(id, 0, 300);
            virtualWindow.SetAxis(id, 1, 400);
            using var settings = virtualProfiles(virtualWindow, id, BmsLayoutVariant.Bme7KDouble,
                [new(0, 3, BmsAction.Key3)], [new(0, 0, BmsAction.Scratch), new(0, 1, BmsAction.P2Scratch)]);

            var previousClock = input.Clock;
            var clock = new FramedClock(new ManualClock { CurrentTime = 2900, Rate = rate });
            clock.ProcessFrame();
            input.MaintainControllers(virtualWindow.Window, settings, true);
            try
            {
                input.UpdateSubTree();
                virtualWindow.Poll();
                input.UpdateSubTree();

                var start = SDL3.SDL_GetTicksNS() + 1_000_000;
                BmsControllerEvent axis(int offset, byte channel, short value) => new(BmsControllerEventKind.Axis,
                    (uint)id, start + (ulong)offset * 1_000_000, channel, value);
                BmsControllerEvent button(int offset, bool down) => new(BmsControllerEventKind.Button,
                    (uint)id, start + (ulong)offset * 1_000_000, 3, (short)(down ? 1 : 0));

                Thread.Sleep(80);
                input.Clock = clock;
                virtualWindow.PushTrace([axis(0, 0, 315), axis(10, 1, 415), button(65, true), button(66, false)]);
                input.UpdateSubTree();

                var transitions = Player.Score.Replay.Frames.OfType<BmsReplayFrame>()
                    .Where(frame => frame.Time is > 2700 and < 2900).ToArray();
                Assert.That(transitions.Select(frame => string.Join(",", frame.Actions.Order())),
                    Is.EqualTo(new[] { "Scratch", "Scratch,P2Scratch", "P2Scratch", "Key3,P2Scratch", "P2Scratch", "" }));
                Assert.That(transitions.Select(frame => frame.Time - transitions[0].Time),
                    Is.EqualTo(new[] { 0, 10 * rate, 60 * rate, 65 * rate, 66 * rate, 70 * rate }).Within(1e-8));
                Assert.That(input.AdjustedControllerActions, Is.Zero);
                TestContext.Out.WriteLine($"SDL-to-replay times at {rate}x: {string.Join('/', transitions.Select(frame => frame.Time))} ms.");
            }
            finally
            {
                var session = stopAndObserveCollection(input);
                input.Clock = previousClock;
                Assert.That(virtualWindow.UpdateSubscriptions, Is.Zero);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                Assert.That(session.IsAlive, Is.False);
            }
        });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference stopAndObserveCollection(BmsInputManager input)
    {
        var session = typeof(BmsInputManager).GetField("controllers", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(input);
        Assert.That(session, Is.TypeOf<BmsControllerGameplay>());
        input.StopControllers();
        return new WeakReference(session);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void VirtualPmsSendsAllButtonsToTheGameplayActionContainer(bool doublePlay)
    {
        if (!OperatingSystem.IsWindows())
            Assert.Ignore("The SDL fixture uses Windows native window binaries.");

        var variant = doublePlay ? BmsLayoutVariant.Pms9KDouble : BmsLayoutVariant.Pms9K;
        AddStep("load PMS player", () => { longNoteMode = null; mineAtCheckpoint = false; layout = variant; LoadPlayer(); });
        AddUntilStep("game ready", () => Player.IsLoaded && Player.LoadedBeatmapSuccessfully && Player.Alpha == 1);
        AddStep("press and release all PMS buttons on one device", () =>
        {
            BmsAction[] left = [BmsAction.PmsKey1, BmsAction.PmsKey2, BmsAction.PmsKey3, BmsAction.PmsKey4, BmsAction.PmsKey5,
                BmsAction.PmsKey6, BmsAction.PmsKey7, BmsAction.PmsKey8, BmsAction.PmsKey9];
            BmsAction[] right = [BmsAction.P2PmsKey1, BmsAction.P2PmsKey2, BmsAction.P2PmsKey3, BmsAction.P2PmsKey4,
                BmsAction.P2PmsKey5, BmsAction.P2PmsKey6, BmsAction.P2PmsKey7, BmsAction.P2PmsKey8, BmsAction.P2PmsKey9];
            BmsAction[] expected = doublePlay ? [.. left, .. right] : left;
            using var window = new BmsControllerSdlCaptureTest.FrameworkWindow();
            var id = window.AttachJoystick(false);
            using var settings = virtualProfiles(window, id, variant,
                expected.Select((action, i) => new BmsControllerButtonBinding(0, (byte)i, action)).ToArray(), []);
            input.MaintainControllers(window.Window, settings, true);
            try
            {
                input.UpdateSubTree();
                for (var i = 0; i < expected.Length; i++)
                    window.SetButton(id, i, true);
                input.UpdateSubTree();
                Assert.That(input.KeyBindingContainer.PressedActions.ToArray(), Is.EqualTo(expected));
                for (var i = expected.Length - 1; i >= 0; i--)
                    window.SetButton(id, i, false);
                input.UpdateSubTree();
                Assert.That(input.KeyBindingContainer.PressedActions.ToArray(), Is.Empty);
            }
            finally
            {
                input.StopControllers();
            }
        });
    }

    [TestCase(BmsLongNoteMode.LongNote, 8)]
    [TestCase(BmsLongNoteMode.ChargeNote, 33)]
    [TestCase(BmsLongNoteMode.HellChargeNote, 60)]
    public void TimedScratchLongNotesRoundTripAtDifferentUpdateIntervals(BmsLongNoteMode mode, int frameInterval)
    {
        AddStep("load a scratch long note", () =>
        {
            longNoteMode = mode;
            mineAtCheckpoint = false;
            layout = BmsLayoutVariant.Bme7K;
            LoadPlayer();
        });
        AddUntilStep("game ready", () => Player.IsLoaded && Player.LoadedBeatmapSuccessfully && Player.Alpha == 1);
        AddStep("attach recorder and freeze before the scratch", () =>
        {
            Player.DrawableRuleset.SetRecordTarget(Player.Score);
            Player.GameplayClockContainer.Seek(2980);
            typeof(GameplayClockContainer).GetMethod("StopGameplayClock", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(Player.GameplayClockContainer, null);
        });
        AddUntilStep("ready to receive input", () => input.Recorder?.IsLoaded == true && Playfield.LastJudgementFrame == 2980);
        AddStep("play one hold using the timed action path", () =>
        {
            var originalClock = input.Clock;
            var playfieldClock = Playfield.Clock;
            var manual = new ManualClock { CurrentTime = 2980, Rate = 1 };
            var clock = new FramedClock(manual);
            clock.ProcessFrame();
            input.Clock = Playfield.Clock = clock;
            try
            {
                for (var frame = 2980 + frameInterval; frame <= 3750; frame += frameInterval)
                {
                    manual.CurrentTime = frame;
                    clock.ProcessFrame();
                    if (frame - frameInterval < 3000 && frame >= 3000)
                        input.DispatchControllerAction(3_000_000_000, 3000, BmsAction.Scratch, true);
                    if (frame - frameInterval < 3600 && frame >= 3600)
                    {
                        input.DispatchControllerAction(3_600_000_000, 3600, BmsAction.Scratch, false);
                        if (mode != BmsLongNoteMode.LongNote)
                            input.DispatchControllerAction(3_600_000_000, 3600, BmsAction.ScratchReverse, true);
                    }
                    if (mode != BmsLongNoteMode.LongNote && frame - frameInterval < 3660 && frame >= 3660)
                        input.DispatchControllerAction(3_660_000_000, 3660, BmsAction.ScratchReverse, false);
                    Playfield.UpdateSubTree();
                }
                input.Recorder!.RecordFrame(false);
                var score = (BmsScoreProcessor)Player.ScoreProcessor;
                var endpoints = score.JudgementEvents.SelectMany(result => result.TimingObservations).ToArray();
                Assert.That(endpoints.Select(endpoint => endpoint.ActualTime), Is.EqualTo(new double[] { 3000, 3600 }));
                Assert.That(score.JudgementEvents.Select(result => result.Result), Is.All.EqualTo(HitResult.Perfect));
                Assert.That(input.AdjustedControllerActions, Is.Zero);

                var archived = BmsTestReplayArchive.RoundTrip(Player.Score);
                var replayed = BmsReplaySimulation.Run(Playfield.Beatmap, archived.Replay, archived.ScoreInfo);
                Assert.That(JsonSerializer.Serialize(replayed.Judgements), Is.EqualTo(JsonSerializer.Serialize(score.JudgementEvents)));
                Assert.That(JsonSerializer.Serialize(replayed.Gauges), Is.EqualTo(JsonSerializer.Serialize(
                    ((BmsHealthProcessor)Player.HealthProcessor).GaugeHistory)));
            }
            finally
            {
                Playfield.Clock = playfieldClock;
                input.Clock = originalClock;
            }
        });
    }

    private static BmsRulesetConfigManager virtualProfiles(BmsControllerSdlCaptureTest.FrameworkWindow window,
                                                         SDL_JoystickID id, BmsLayoutVariant variant,
                                                         BmsControllerButtonBinding[] buttons, BmsControllerScratchBinding[] scratch)
    {
        var settings = new BmsRulesetConfigManager(null, new BmsRuleset().RulesetInfo);
        var slot = new BmsControllerSlot(Guid.NewGuid(), Guid.NewGuid());
        BmsControllerDevice device;
        using (var probe = BmsControllerCapture.TryStart(window.Window))
            device = probe!.SnapshotDevices().Single(pad => pad.Id == (uint)id);
        var setup = new BmsControllerSetup(Guid.NewGuid(), variant, [slot], buttons, scratch);
        Assert.That(settings.TryUpdateControllerProfiles(_ => new(new()
        {
            [slot.ControllerId] = new("virtual pad", new()
            {
                [slot.FirmwareId] = new(new(device.Model),
                    scratch.Select(binding => new BmsControllerDisk(BmsControllerScratchKind.Analog,
                        (byte)binding.Disk, 65536, 720)).ToArray()),
            }),
        }, [setup], new() { [variant] = setup.Id })), Is.True);
        settings.SetValue(BmsRulesetSetting.ControllerSupportEnabled, true);
        return settings;
    }

    private BmsInputManager input => (BmsInputManager)((BmsDrawableRuleset)Player.DrawableRuleset).KeyBindingInputManager;
}
