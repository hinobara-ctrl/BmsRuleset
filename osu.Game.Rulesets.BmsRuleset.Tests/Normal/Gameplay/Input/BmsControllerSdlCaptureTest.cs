#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using osu.Framework.Bindables;
using osu.Framework.Input;
using osu.Framework.Input.Handlers.Joystick;
using osu.Framework.Input.StateChanges;
using osu.Framework.Input.StateChanges.Events;
using osu.Framework.Input.States;
using osu.Framework.Platform;
using osu.Game.Rulesets.BmsRuleset.BmsParser;
using osu.Game.Rulesets.BmsRuleset.IO.Input;
using osu.Game.Rulesets.BmsRuleset.UI.Settings;
using SDL;
using Sdl2 = SDL2.SDL;
using static SDL.SDL3;

namespace osu.Game.Rulesets.BmsRuleset.Tests.Normal.Gameplay.Input;

[NonParallelizable]
public unsafe class BmsControllerSdlCaptureTest
{
    [SetUp]
    public void SetUp()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Ignore("This fixture exercises the native SDL binaries and framework windows used on Windows.");

        Assert.That(SDL_WasInit(SDL_InitFlags.SDL_INIT_JOYSTICK), Is.EqualTo((SDL_InitFlags)0));
        TestContext.Out.WriteLine($"SDL {SDL_GetVersion()} ({SDL_GetRevision()})");
    }

    [Test]
    public void TestCaptureRequiresAnExistingFrameworkWindow()
    {
        using var capture = BmsControllerCapture.TryStart(null);
        Assert.That(capture, Is.Null);
        Assert.That(SDL_WasInit(SDL_InitFlags.SDL_INIT_JOYSTICK), Is.EqualTo((SDL_InitFlags)0));
    }

    [Test]
    public void TestIdenticalVirtualDevicesPreserveRawEventsAndFrameworkInput()
    {
        using var client = new FrameworkWindow();
        using var capture = startCapture(client);
        var left = client.AttachJoystick();
        var right = client.AttachJoystick();
        Assert.That(left, Is.Not.EqualTo(right));
        Assert.That((bool)SDL_IsGamepad(left), Is.True);
        Assert.That((bool)SDL_IsGamepad(right), Is.True);
        var devices = capture.SnapshotDevices().Where(device => device.Id == (uint)left || device.Id == (uint)right).ToArray();
        Assert.That(devices.Select(device => device.Id), Is.EquivalentTo(new[] { (uint)left, (uint)right }));
        Assert.That(devices.Select(device => device.Model).Distinct().Count(), Is.EqualTo(1));
        Assert.That(read(capture).Select(input => (input.Kind, input.DeviceId)), Is.EqualTo(new[]
        {
            (BmsControllerEventKind.Connected, (uint?)(uint)left),
            (BmsControllerEventKind.Connected, (uint?)(uint)right),
        }));

        client.SetAxis(left, 0, 123);
        client.SetAxis(right, 0, -321);
        client.SetAxis(left, 1, short.MaxValue);
        client.SetAxis(left, 1, short.MinValue);
        client.SetButton(left, 0, true);
        client.SetButton(right, 0, true);
        client.SetButton(left, 0, false);
        client.SetButton(right, 0, false);

        var samples = read(capture);
        TestContext.Out.WriteLine(string.Join("; ", samples.Select(s => $"{s.Kind}:{s.DeviceId}:{s.Channel}:{s.Value}")));
        Assert.That(samples.Select(input => (input.Kind, input.DeviceId, input.Channel, input.Value)), Is.EqualTo(new[]
        {
            // SDL sends the initial position immediately before the first movement on each axis.
            (BmsControllerEventKind.Axis, (uint?)(uint)left, (byte)0, (short)0),
            (BmsControllerEventKind.Axis, (uint?)(uint)left, (byte)0, (short)123),
            (BmsControllerEventKind.Axis, (uint?)(uint)right, (byte)0, (short)0),
            (BmsControllerEventKind.Axis, (uint?)(uint)right, (byte)0, (short)-321),
            (BmsControllerEventKind.Axis, (uint?)(uint)left, (byte)1, (short)0),
            (BmsControllerEventKind.Axis, (uint?)(uint)left, (byte)1, short.MaxValue),
            (BmsControllerEventKind.Axis, (uint?)(uint)left, (byte)1, short.MinValue),
            (BmsControllerEventKind.Button, (uint?)(uint)left, (byte)0, (short)1),
            (BmsControllerEventKind.Button, (uint?)(uint)right, (byte)0, (short)1),
            (BmsControllerEventKind.Button, (uint?)(uint)left, (byte)0, (short)0),
            (BmsControllerEventKind.Button, (uint?)(uint)right, (byte)0, (short)0),
        }));
        Assert.That(samples.Select(input => input.TimestampNanoseconds), Is.Ordered);
        Assert.That(samples[0].TimestampNanoseconds, Is.Positive);
        Assert.That(capture.DroppedCaptureEvents, Is.Zero);

        var standardInputs = client.ReadStandardInput();
        var standardAxes = standardInputs.OfType<JoystickAxisInput>().SelectMany(input => input.Axes);
        Assert.That(standardAxes.Select(axis => axis.Value), Is.EqualTo(new[] { 0f, 0f, 0f, 0f, 0f, 1f, -1f }));
        Assert.That(standardInputs.OfType<JoystickButtonInput>().SelectMany(input => input.Entries)
                                  .Select(entry => entry.IsPressed), Is.EqualTo(new[] { true, true, false, false }));

        client.DetachJoystick(left);
        var replacement = client.AttachJoystick();
        Assert.That(replacement, Is.Not.EqualTo(left));
        Assert.That(read(capture).Where(input => input.Kind is BmsControllerEventKind.Connected or BmsControllerEventKind.Disconnected)
                              .Select(input => (input.Kind, input.DeviceId)), Is.EqualTo(new[]
        {
            (BmsControllerEventKind.Disconnected, (uint?)(uint)left),
            (BmsControllerEventKind.Connected, (uint?)(uint)replacement),
        }));

        capture.Dispose();
        capture.Dispose();
        client.ReadStandardInput();
        client.SetButton(replacement, 0, true);
        Assert.That(read(capture), Is.Empty);
        Assert.That(client.ReadStandardInput().OfType<JoystickButtonInput>().SelectMany(input => input.Entries)
                          .Select(entry => entry.IsPressed), Is.EqualTo(new[] { true }));
    }

    [Test]
    public void TestOneVirtualDeviceCanSupplyBothDoublePlaySides()
    {
        using var client = new FrameworkWindow();
        var device = client.AttachJoystick();
        using var capture = startCapture(client);
        var joystick = SDL_GetJoystickFromID(device);

        for (var button = 0; button < 14; button++)
            Assert.That((bool)SDL_SetJoystickVirtualButton(joystick, button, true), Is.True, SDL_GetError());

        Assert.That((bool)SDL_SetJoystickVirtualAxis(joystick, 0, -2000), Is.True, SDL_GetError());
        Assert.That((bool)SDL_SetJoystickVirtualAxis(joystick, 1, 1900), Is.True, SDL_GetError());
        client.Poll();

        var inputs = read(capture);
        Assert.That(inputs.Select(input => input.DeviceId).Distinct(), Is.EqualTo(new[] { (uint?)(uint)device }));
        Assert.That(inputs.Where(input => input.Kind == BmsControllerEventKind.Button && input.Value == 1)
                          .Select(input => input.Channel), Is.EqualTo(Enumerable.Range(0, 14).Select(i => (byte)i)));
        Assert.That(inputs.Where(input => input.Kind == BmsControllerEventKind.Axis && input.Value != 0)
                          .Select(input => (input.Channel, input.Value)), Is.EqualTo(new[] { ((byte)0, (short)-2000), ((byte)1, (short)1900) }));

        client.DetachJoystick(device);
        Assert.That(read(capture).Where(input => input.Kind == BmsControllerEventKind.Disconnected)
                              .Select(input => input.DeviceId), Is.EqualTo(new[] { (uint?)(uint)device }));
    }

    [TestCase(7, 1, TestName = "NativeSpDispatchDrainsAndReleasesCapture")]
    [TestCase(14, 2, TestName = "NativeDpDispatchDrainsAndReleasesCapture")]
    [TestCase(18, 0, TestName = "NativePmsDispatchDrainsAndReleasesCapture")]
    public void NativeDispatchDrainsAndReleasesCapture(int buttons, int disks)
    {
        using var window = new FrameworkWindow();
        var device = window.AttachJoystick(gamepad: false);
        window.ReadStandardInput();
        var subscribers = window.UpdateSubscriptions;
        var batch = new List<BmsControllerEvent>(2 * buttons + disks);
        const int frames = 96;
        int? conventionalCount = null;

        // The prime pass lets the native handler and the existing managed bridge settle before recording.
        foreach (var enabled in new[] { false, true, true, false })
        {
            using var capture = enabled ? startCapture(window) : null;
            Assert.That(window.UpdateSubscriptions, Is.EqualTo(subscribers + (enabled ? 1 : 0)));

            var totalInputs = 0;
            var maximumDepth = 0;
            var elapsed = new TimeSpan[frames];
            var age = new double[frames];
            long allocated = 0;
            for (var frame = -24; frame < frames; frame++)
            {
                var at = SDL_GetTicksNS();
                for (var button = 0; button < buttons; button++)
                {
                    pushButton(device, (byte)button, true);
                    pushButton(device, (byte)button, false);
                }
                for (var axis = 0; axis < disks; axis++)
                {
                    var sample = new SDL_Event { jaxis = new SDL_JoyAxisEvent
                    {
                        type = SDL_EventType.SDL_EVENT_JOYSTICK_AXIS_MOTION, which = device, axis = (byte)axis,
                        value = frame % 2 == 0 ? (short)320 : (short)-320,
                    } };
                    Assert.That((bool)SDL_PushEvent(&sample), Is.True, SDL_GetError());
                }

                var memory = GC.GetAllocatedBytesForCurrentThread();
                var start = Stopwatch.GetTimestamp();
                window.Poll();
                capture?.ReadDispatch(batch, out _, out _);
                if (frame >= 0)
                {
                    elapsed[frame] = Stopwatch.GetElapsedTime(start);
                    allocated += GC.GetAllocatedBytesForCurrentThread() - memory;
                    age[frame] = (SDL_GetTicksNS() - at) / 1_000_000.0;
                    totalInputs += window.ReadStandardInput().Count;
                }
                else
                    window.ReadStandardInput();

                if (enabled)
                {
                    Assert.That(batch, Has.Count.EqualTo(2 * buttons + disks));
                    maximumDepth = Math.Max(maximumDepth, batch.Count);
                    batch.Clear();
                }
            }

            conventionalCount ??= totalInputs;
            Assert.That(totalInputs, Is.EqualTo(conventionalCount));
            if (capture != null)
            {
                Assert.That(capture.DroppedCaptureEvents, Is.Zero);
                Assert.That(capture.TryRead(out _), Is.False);
            }
            capture?.Dispose();
            Assert.That(window.UpdateSubscriptions, Is.EqualTo(subscribers));

            Array.Sort(elapsed);
            Array.Sort(age);
            var perDispatch = 2 * buttons + disks;
            var sourceEvents = frames * perDispatch;
            TestContext.Out.WriteLine(FormattableString.Invariant(
                $"capture={enabled} events={sourceEvents} median_ns_per_event={elapsed[frames / 2].TotalNanoseconds / perDispatch:F1} mean_ns_per_event={elapsed.Sum(value => value.TotalNanoseconds) / sourceEvents:F1} bytes_per_event={(double)allocated / sourceEvents:F1} p95_queue_to_drain_ms={age[91]:F3} max_depth={maximumDepth} conventional={totalInputs} update_subscribers_after={window.UpdateSubscriptions}"));
        }
    }

    [TestCase(4)]
    [TestCase(16)]
    public void TestConcurrentProducersAndBoundedTraceLoss(int capacity)
    {
        using var client = new FrameworkWindow();
        var left = client.AttachJoystick();
        var right = client.AttachJoystick();
        using var capture = startCapture(client, capacity);
        using var ready = new Barrier(2);
        var producers = new[] { (left, 4), (right, 12) }.Select(producer => Task.Factory.StartNew(() =>
        {
            if (!ready.SignalAndWait(TimeSpan.FromSeconds(5)))
                throw new TimeoutException();

            for (var i = producer.Item2; i < producer.Item2 + 8; i++)
                pushButton(producer.Item1, (byte)i, true);
        }, TaskCreationOptions.LongRunning)).ToArray();
        Task.WaitAll(producers);
        Assert.That(read(capture), Is.Empty);
        client.Poll();

        var observed = read(capture);
        Assert.That(observed, Has.Count.EqualTo(capacity));
        Assert.That(capture.DroppedCaptureEvents, Is.EqualTo(16 - capacity));
        foreach (var group in observed.GroupBy(input => input.DeviceId))
            Assert.That(group.Select(input => input.Channel), Is.EqualTo(Enumerable.Range(group.Key == (uint)left ? 4 : 12, group.Count()).Select(i => (byte)i)));

        var standard = client.ReadStandardInput().OfType<JoystickButtonInput>().SelectMany(input => input.Entries).ToArray();
        Assert.That(standard, Has.Length.EqualTo(16));
        Assert.That(observed.Select(input => JoystickButton.FirstButton + input.Channel), Is.EqualTo(standard.Take(capacity).Select(entry => entry.Button)));
    }

    [Test]
    public void TestObservesDirectQueueInsertionInDispatchOrder()
    {
        using var client = new FrameworkWindow();
        var device = client.AttachJoystick();
        using var capture = startCapture(client);
        var inserted = createButton(device, 4, true);

        Assert.That(SDL_PeepEvents(&inserted, 1, SDL_EventAction.SDL_ADDEVENT, 0, 0), Is.EqualTo(1));
        pushButton(device, 4, false);
        client.Poll();

        Assert.That(client.ReadStandardInput().OfType<JoystickButtonInput>().SelectMany(input => input.Entries)
                          .Select(entry => entry.IsPressed), Is.EqualTo(new[] { true, false }));
        Assert.That(read(capture).Select(input => input.Value), Is.EqualTo(new short[] { 1, 0 }));
        Assert.That(capture.DroppedCaptureEvents, Is.Zero);

    }

    [Test]
    public void TestCaptureOmitsVirtualDeviceEventRejectedBySdlQueue()
    {
        using var client = new FrameworkWindow();
        var device = client.AttachJoystick();
        using var capture = startCapture(client);

        var filler = new SDL_Event[65536];
        for (var i = 0; i < filler.Length; i++)
            filler[i].common.type = (uint)SDL_EventType.SDL_EVENT_USER;

        Assert.That(SDL_PeepEvents(filler, SDL_EventAction.SDL_ADDEVENT, SDL_EventType.SDL_EVENT_FIRST, SDL_EventType.SDL_EVENT_LAST),
            Is.InRange(65500, 65535));

        client.SetButton(device, 0, true);

        Assert.That(read(capture), Is.Empty);
        Assert.That(client.ReadStandardInput().OfType<JoystickButtonInput>(), Is.Empty);
        Assert.That(capture.DroppedCaptureEvents, Is.Zero);

    }

    [Test]
    public void TestSdl2ResolvesAddedIndexAndKeepsRawValuesForIdenticalDevices()
    {
        using var client = new FrameworkWindow(sdl3: false);
        var first = client.AttachSdl2Joystick();
        using var capture = startCapture(client);
        var second = client.AttachSdl2Joystick();

        var devices = capture.SnapshotDevices().Where(device => device.Id == first || device.Id == second).ToArray();
        Assert.That(devices.Select(device => device.Id), Is.EquivalentTo(new[] { (uint)first, (uint)second }));
        Assert.That(devices.Select(device => device.Model).Distinct().Count(), Is.EqualTo(1));
        Assert.That(read(capture).Select(input => (input.Kind, input.DeviceId)), Is.EqualTo(new[]
        {
            (BmsControllerEventKind.Connected, (uint?)second),
        }));

        var firstHandle = Sdl2.SDL_JoystickFromInstanceID(first);
        var secondHandle = Sdl2.SDL_JoystickFromInstanceID(second);
        Assert.That(Sdl2.SDL_JoystickSetVirtualAxis(firstHandle, 0, 1200), Is.Zero, Sdl2.SDL_GetError());
        client.Poll();
        Assert.That(Sdl2.SDL_JoystickSetVirtualAxis(secondHandle, 0, -1234), Is.Zero, Sdl2.SDL_GetError());
        client.Poll();
        Assert.That(Sdl2.SDL_JoystickSetVirtualButton(firstHandle, 0, 1), Is.Zero, Sdl2.SDL_GetError());
        Sdl2.SDL_JoystickUpdate();
        Assert.That(Sdl2.SDL_HasEvent(Sdl2.SDL_EventType.SDL_JOYBUTTONDOWN), Is.EqualTo(Sdl2.SDL_bool.SDL_TRUE));
        Assert.That(Sdl2.SDL_HasEvent(Sdl2.SDL_EventType.SDL_CONTROLLERBUTTONDOWN), Is.EqualTo(Sdl2.SDL_bool.SDL_TRUE));
        client.Poll();

        var inputs = read(capture).Where(input => input.Value != 0).ToArray();
        Assert.That(inputs.Select(input => (input.Kind, input.DeviceId, input.Channel, input.Value)), Is.EqualTo(new[]
        {
            (BmsControllerEventKind.Axis, (uint?)first, (byte)0, (short)1200),
            (BmsControllerEventKind.Axis, (uint?)second, (byte)0, (short)-1234),
            (BmsControllerEventKind.Button, (uint?)first, (byte)0, (short)1),
        }));
        Assert.That(inputs.All(input => input.TimestampNanoseconds % 1_000_000 == 0), Is.True);

        var normalInputs = client.ReadStandardInput();
        var normalAxes = normalInputs.OfType<JoystickAxisInput>().SelectMany(input => input.Axes).ToArray();
        Assert.That(normalAxes.Select(axis => axis.Value), Is.Not.Empty.And.All.Zero);
        Assert.That(normalInputs.OfType<JoystickButtonInput>().SelectMany(input => input.Entries)
                              .Select(entry => entry.IsPressed), Is.EqualTo(new[] { true }));

        client.DetachSdl2Joystick(first);
        var replacement = client.AttachSdl2Joystick();
        Assert.That(replacement, Is.Not.EqualTo(first));
        Assert.That(read(capture).Where(input => input.Kind is BmsControllerEventKind.Connected or BmsControllerEventKind.Disconnected)
                                 .Select(input => (input.Kind, input.DeviceId)), Is.EqualTo(new[]
        {
            (BmsControllerEventKind.Disconnected, (uint?)first),
            (BmsControllerEventKind.Connected, (uint?)replacement),
        }));
        Assert.That(capture.SnapshotDevices().Select(device => device.Id), Does.Not.Contain((uint)first));
    }

    [Test]
    public void TestWindowExitDisposesCapture()
    {
        using var client = new FrameworkWindow();
        using var capture = startCapture(client);
        Assert.That(BmsControllerCapture.TryStart(client.Window), Is.Null);

        client.Window.Run();

        Assert.That(capture.SnapshotDevices(), Is.Empty);
        Assert.That(BmsControllerCapture.TryStart(client.Window), Is.Null);
        Assert.That(SDL_WasInit(SDL_InitFlags.SDL_INIT_JOYSTICK), Is.EqualTo((SDL_InitFlags)0));
    }

    [Test]
    public void TestJsonTraceCanBeReplayedThroughSdlDispatch()
    {
        using var client = new FrameworkWindow();
        var device = client.AttachJoystick();
        using var capture = startCapture(client);

        pushButton(device, 4, true);
        client.SetAxis(device, 1, -2048);
        pushButton(device, 4, false);
        client.Poll();
        var captured = read(capture);
        var json = JsonSerializer.Serialize(captured);
        TestContext.Out.WriteLine(json);
        var replay = JsonSerializer.Deserialize<BmsControllerEvent[]>(json)!;

        foreach (var input in replay)
        {
            var native = input.Kind == BmsControllerEventKind.Axis
                ? new SDL_Event
                {
                    jaxis = new SDL_JoyAxisEvent
                    {
                        type = SDL_EventType.SDL_EVENT_JOYSTICK_AXIS_MOTION,
                        which = device,
                        axis = input.Channel,
                        value = input.Value,
                    },
                }
                : createButton(device, input.Channel, input.Value != 0);
            native.common.timestamp = input.TimestampNanoseconds;
            Assert.That((bool)SDL_PushEvent(&native), Is.True, SDL_GetError());
        }

        client.Poll();
        Assert.That(read(capture), Is.EqualTo(captured));
        Assert.That(captured.Select(input => input.Value), Is.EqualTo(new short[] { 1, 0, -2048, 0 }));
    }

    [TestCase(BmsLayoutVariant.Pms9K, 9)]
    [TestCase(BmsLayoutVariant.Pms9KDouble, 18)]
    public void TestGenericJoystickFeedsDigitalPmsProfiles(BmsLayoutVariant variant, int buttons)
    {
        using var client = new FrameworkWindow();
        using var capture = startCapture(client);
        var id = client.AttachJoystick(gamepad: false);
        Assert.That((bool)SDL_IsGamepad(id), Is.False);

        var device = capture.SnapshotDevices().Single(item => item.Id == (uint)id);
        var session = new BmsControllerBindings(variant, new([new(device.Model, device.Serial, device.Path)], []));
        session.UpdateDevices([device]);

        client.SetAxis(id, 0, 1234);
        Assert.That(read(capture).Where(input => input.Kind == BmsControllerEventKind.Axis && input.Value != 0).Select(input => (input.Channel, input.Value)),
            Is.EqualTo(new[] { ((byte)0, (short)1234) }));

        var joystick = SDL_GetJoystickFromID(id);
        for (var button = 0; button < buttons; button++)
            Assert.That((bool)SDL_SetJoystickVirtualButton(joystick, button, true), Is.True, SDL_GetError());
        client.Poll();

        var presses = read(capture);
        Assert.That(presses.Select(press => press.Channel), Is.EqualTo(Enumerable.Range(0, buttons).Select(button => (byte)button)));
        var expected = Enumerable.Range(0, buttons).Select(button => button < 9 ? BmsAction.PmsKey1 + button : BmsAction.P2PmsKey1 + (button - 9)).ToArray();
        foreach (var press in presses)
            Assert.That(session.TryRegisterButton(expected[press.Channel], press), Is.True);

        Assert.That(presses.Select(press => session.TranslateButton(press)), Is.EqualTo(expected.Select(action => (action, true))));

        for (var button = 0; button < buttons; button++)
            Assert.That((bool)SDL_SetJoystickVirtualButton(joystick, button, false), Is.True, SDL_GetError());
        client.Poll();

        Assert.That(read(capture).Select(release => session.TranslateButton(release)), Is.EqualTo(expected.Select(action => (action, false))));
    }

    [Test]
    public void TestCaptureFailureDoesNotInterruptFrameworkEvents()
    {
        using var client = new FrameworkWindow(sdl3: false);
        using var capture = BmsControllerCapture.TryStart(client.Window,
            resolveSdl2DeviceIndex: _ => throw new EntryPointNotFoundException("Simulated SDL2 lookup failure."));
        Assert.That(capture, Is.Not.Null);

        var device = client.AttachSdl2Joystick();
        Assert.That(capture!.IsFaulted, Is.True);
        Assert.That(capture.SnapshotDevices(), Is.Empty);

        var joystick = Sdl2.SDL_JoystickFromInstanceID(device);
        Assert.That(Sdl2.SDL_JoystickSetVirtualButton(joystick, 0, 1), Is.Zero, Sdl2.SDL_GetError());
        client.Poll();
        Assert.That(client.ReadStandardInput().OfType<JoystickButtonInput>().SelectMany(input => input.Entries).Select(entry => entry.IsPressed),
            Is.EqualTo(new[] { true }));
        Assert.That(read(capture), Is.Empty);

        capture.Dispose();
        using var restarted = startCapture(client);
        Assert.That(Sdl2.SDL_JoystickSetVirtualButton(joystick, 0, 0), Is.Zero, Sdl2.SDL_GetError());
        client.Poll();
        Assert.That(read(restarted).Select(input => (input.Kind, input.Value)), Is.EqualTo(new[] { (BmsControllerEventKind.Button, (short)0) }));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void TestAxisBaselineWaitsForNativeDispatchAndRetainsTheFirstLaterSample(bool sdl3)
    {
        using var client = new FrameworkWindow(sdl3);
        using var capture = startCapture(client);
        var id = sdl3 ? (uint)client.AttachJoystick(gamepad: false) : (uint)client.AttachSdl2Joystick();
        client.QueueAxis(id, 0, 1000);
        Assert.That(capture.TryRequestAxisBaseline(id, 0), Is.True);
        Assert.That(capture.TryRequestAxisBaseline(id, 0), Is.True);

        // The handle has advanced, but the queue can still contain the earlier zero and the move to 1000.
        client.RaiseUpdate();
        Assert.That(read(capture).Select(input => input.Kind), Is.EqualTo(new[] { BmsControllerEventKind.Connected }));

        client.Poll();
        var beforeArming = read(capture);
        Assert.That(beforeArming.Select(input => (input.Kind, input.Value)), Is.EqualTo(new[]
        {
            (BmsControllerEventKind.Axis, (short)0),
            (BmsControllerEventKind.Axis, (short)1000),
            (BmsControllerEventKind.AxisBaseline, (short)1000),
        }));

        var processor = new BmsAnalogScratchProcessor(65536, 144, 0, BmsAction.Scratch);
        var transitions = new List<BmsScratchTransition>();
        var baseline = beforeArming[^1];
        processor.Reset(baseline.TimestampNanoseconds, baseline.Value, transitions);
        client.QueueAxis(id, 0, 1207);
        client.Poll();

        var movement = read(capture).Single();
        Assert.That(movement.Value - baseline.Value, Is.EqualTo(207));
        Assert.That(capture.TryGetTimestamp(movement, capture.GetMonotonicTimeNanoseconds(), out var timestamp), Is.True);
        processor.Sample(timestamp, movement.Value, transitions);
        Assert.That(transitions, Is.EqualTo(new[] { new BmsScratchTransition(timestamp, BmsAction.Scratch, true) }));
    }

    [Test]
    public void SustainedAxisTrafficDrainsWhileTheNextNativeBatchIsPending()
    {
        using var client = new FrameworkWindow();
        using var capture = startCapture(client, capacity: 32);
        var id = (uint)client.AttachJoystick(gamepad: false);
        client.SetAxis((SDL_JoystickID)id, 0, 1000);
        Assert.That(capture.TryRequestAxisBaseline(id, 0), Is.True);
        client.Poll();
        var received = new List<BmsControllerEvent>();
        capture.ReadDispatch(received, out _, out var beforePending);
        Assert.That(received.Last().Kind, Is.EqualTo(BmsControllerEventKind.AxisBaseline));
        received.Clear();

        const int frames = 512;
        bool eachFrameDrained = true;
        client.QueueAxis(id, 0, 1001);
        for (var frame = 1; frame <= frames; frame++)
        {
            client.PollNative();
            client.QueueAxis(id, 0, (short)(1001 + frame));
            client.RaiseUpdate();

            var before = received.Count;
            var sampledTime = capture.ReadDispatch(received, out _, out var closedThrough);
            Assert.That(closedThrough, Is.EqualTo(beforePending), "An undispatched sample can precede a deadline.");
            eachFrameDrained &= received.Count == before + 1;
            foreach (var sample in received.Skip(before))
                Assert.That(capture.TryGetTimestamp(sample, sampledTime, out _), Is.True);
        }
        client.Poll();
        capture.ReadDispatch(received, out var dropped, out var drainedThrough);

        Assert.Multiple(() =>
        {
            Assert.That(eachFrameDrained, Is.True, "A dispatched sample must be available before the next native batch empties.");
            Assert.That(dropped, Is.Zero);
            Assert.That(received.Select(input => input.Value), Is.EqualTo(Enumerable.Range(1001, frames + 1).Select(value => (short)value)));
            Assert.That(received.Select(input => input.TimestampNanoseconds), Is.Ordered);
            Assert.That(drainedThrough, Is.GreaterThanOrEqualTo(received.Last().TimestampNanoseconds));
        });
    }

    [TestCase(true, true)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    [TestCase(false, false)]
    public void InitialAxisBaselineWaitsForAQuietDispatchBoundaryUnderSustainedTraffic(bool sdl3, bool sameAxis)
    {
        using var client = new FrameworkWindow(sdl3);
        using var capture = startCapture(client, capacity: 32);
        var id = sdl3 ? (uint)client.AttachJoystick(gamepad: false) : (uint)client.AttachSdl2Joystick();
        client.QueueAxis(id, 0, 1000);
        client.QueueAxis(id, 1, 2000);
        client.Poll();
        var batch = new List<BmsControllerEvent>();
        capture.ReadDispatch(batch, out _, out var originalBoundary);

        const int frames = 256;
        var axis = sameAxis ? (byte)0 : (byte)1;
        var initialTraffic = sameAxis ? 1000 : 2000;
        client.QueueAxis(id, axis, (short)(initialTraffic + 21));
        Assert.That(capture.TryRequestAxisBaseline(id, 0), Is.True);
        for (var frame = 1; frame <= frames; frame++)
        {
            client.PollNative();
            client.QueueAxis(id, axis, (short)(initialTraffic + (frame + 1) * 21));
            client.RaiseUpdate();
            batch.Clear();
            capture.ReadDispatch(batch, out var dropped, out var closedThrough);
            Assert.That(closedThrough, Is.EqualTo(originalBoundary));
            Assert.That(dropped, Is.Zero);
            Assert.That(batch.Select(input => (input.Kind, input.Channel, input.Value)), Is.EqualTo(new[]
            {
                (BmsControllerEventKind.Axis, axis, (short)(initialTraffic + frame * 21)),
            }));
        }

        // The last native sample is still delivered before the snapshot when the dispatch frontier can finally close.
        client.Poll();
        batch.Clear();
        capture.ReadDispatch(batch, out var finalDrops, out var closedBoundary);
        var lastTrafficValue = (short)(initialTraffic + (frames + 1) * 21);
        var expectedPosition = sameAxis ? lastTrafficValue : (short)1000;
        Assert.That(finalDrops, Is.Zero);
        Assert.That(closedBoundary, Is.GreaterThan(originalBoundary));
        Assert.That(batch.Select(input => (input.Kind, input.Channel, input.Value)), Is.EqualTo(new[]
        {
            (BmsControllerEventKind.Axis, axis, lastTrafficValue),
            (BmsControllerEventKind.AxisBaseline, (byte)0, expectedPosition),
        }));

        var processor = new BmsAnalogScratchProcessor(65536, 720, 50, BmsAction.Scratch);
        var transitions = new List<BmsScratchTransition>();
        var baseline = batch[1];
        processor.Reset(baseline.TimestampNanoseconds, baseline.Value, transitions);
        Assert.That(transitions, Is.Empty);
        client.QueueAxis(id, 0, (short)(expectedPosition + 21));
        client.Poll();
        batch.Clear();
        var dispatch = capture.ReadDispatch(batch, out _, out _);
        var firstMovement = batch.Single();
        Assert.That(capture.TryGetTimestamp(firstMovement, dispatch, out var timestamp), Is.True);
        processor.Sample(timestamp, firstMovement.Value, transitions);
        Assert.That(transitions, Is.EqualTo(new[] { new BmsScratchTransition(timestamp, BmsAction.Scratch, true) }));
    }

    [Test]
    public void TestUnavailableAxisBaselineUsesTheFirstActualPositionWithoutActivation()
    {
        using var client = new FrameworkWindow();
        using var capture = startCapture(client);
        var device = client.AttachJoystick(gamepad: false);
        client.DetachJoystick(device);
        read(capture);

        Assert.That(capture.TryRequestAxisBaseline((uint)device, 0), Is.True);
        client.Poll();
        var baseline = read(capture).Single();
        Assert.That(baseline.Kind, Is.EqualTo(BmsControllerEventKind.AxisBaselineMissing));

        var processor = new BmsAnalogScratchProcessor(65536, 144, 0, BmsAction.Scratch);
        var transitions = new List<BmsScratchTransition>();
        processor.Reset(baseline.TimestampNanoseconds, null, transitions);
        var replacement = client.AttachJoystick(gamepad: false);
        client.SetAxis(replacement, 0, 1000);
        var samples = read(capture).Where(input => input.Kind == BmsControllerEventKind.Axis).ToArray();
        processor.Sample(samples[0].TimestampNanoseconds, samples[0].Value, transitions);
        Assert.That(transitions, Is.Empty);
        processor.Sample(samples[1].TimestampNanoseconds, samples[1].Value, transitions);
        Assert.That(transitions, Has.Count.EqualTo(1));
    }

    [Test]
    public void TestQueueOverflowAllowsBothDisksToRearmAfterTheStalePrefix()
    {
        using var client = new FrameworkWindow();
        using var capture = startCapture(client, capacity: 4);
        var device = (uint)client.AttachJoystick(gamepad: false);
        read(capture);
        client.QueueAxis(device, 0, 1000);
        client.QueueAxis(device, 1, 3000);
        client.Poll();
        read(capture);

        var left = new BmsAnalogScratchProcessor(65536, 144, 0, BmsAction.Scratch);
        var right = new BmsAnalogScratchProcessor(65536, 144, 0, BmsAction.P2Scratch);
        var transitions = new List<BmsScratchTransition>();
        left.Reset(0, 999, transitions);
        right.Reset(0, 2999, transitions);
        left.Sample(1, 1000, transitions);
        right.Sample(1, 3000, transitions);

        for (var value = 1001; value <= 1006; value++)
        {
            client.QueueAxis(device, 0, (short)value);
            client.Poll();
        }

        Assert.That(capture.DroppedCaptureEvents, Is.EqualTo(2));
        left.Reset(2, null, transitions);
        right.Reset(2, null, transitions);
        Assert.That(transitions.Skip(2), Is.EqualTo(new[]
        {
            new BmsScratchTransition(2, BmsAction.Scratch, false),
            new BmsScratchTransition(2, BmsAction.P2Scratch, false),
        }));

        Assert.That(capture.TryRequestAxisBaseline(device, 0), Is.True);
        Assert.That(capture.TryRequestAxisBaseline(device, 1), Is.True);
        client.Poll();
        Assert.That(read(capture).Select(input => input.Value), Is.EqualTo(new short[] { 1001, 1002, 1003, 1004 }));
        Assert.That(capture.DroppedCaptureEvents, Is.EqualTo(2));
        client.Poll();

        var baselines = read(capture);
        Assert.That(baselines.Select(input => (input.Kind, input.Channel, input.Value)), Is.EquivalentTo(new[]
        {
            (BmsControllerEventKind.AxisBaseline, (byte)0, (short)1006),
            (BmsControllerEventKind.AxisBaseline, (byte)1, (short)3000),
        }));
        left.Reset(3, baselines.Single(input => input.Channel == 0).Value, transitions);
        right.Reset(3, baselines.Single(input => input.Channel == 1).Value, transitions);
        Assert.That(transitions, Has.Count.EqualTo(4));
        left.Sample(4, 1007, transitions);
        Assert.That(transitions.Skip(4), Is.EqualTo(new[] { new BmsScratchTransition(4, BmsAction.Scratch, true) }));
    }

    [Test]
    public void TestSdl2DispatchPreservesNativeTimestampWrapAndEqualTimestampOrder()
    {
        using var client = new FrameworkWindow(sdl3: false);
        var device = client.AttachSdl2Joystick();
        using var capture = startCapture(client);

        Sdl2.SDL_Event[] events =
        [
            axis(1100, 0xfffffff0),
            axis(1200, 0x00000010),
            axis(1300, 0x00000010),
        ];

        fixed (Sdl2.SDL_Event* buffer = events)
        {
            Assert.That(Sdl2.SDL_PeepEvents(buffer, events.Length, Sdl2.SDL_eventaction.SDL_ADDEVENT,
                Sdl2.SDL_EventType.SDL_FIRSTEVENT, Sdl2.SDL_EventType.SDL_LASTEVENT), Is.EqualTo(3));
        }
        client.Poll();

        var trace = read(capture);
        Assert.That(trace.Select(input => input.Value), Is.EqualTo(new short[] { 1100, 1200, 1300 }));
        Assert.That(trace.Select(input => input.TimestampNanoseconds), Is.EqualTo(
            new[] { 0xfffffff0UL * 1_000_000, 16UL * 1_000_000, 16UL * 1_000_000 }));
        const ulong postWrap = 0x1_00000010UL * 1_000_000;
        var extended = trace.Select(input =>
        {
            Assert.That(capture.TryGetTimestamp(input, postWrap, out var timestamp), Is.True);
            return timestamp;
        }).ToArray();
        Assert.That(extended, Is.EqualTo(new[] { 0xfffffff0UL * 1_000_000, postWrap, postWrap }));
        Assert.That(extended[1] - extended[0], Is.EqualTo(32_000_000));
        Assert.That(capture.TryGetTimestamp(trace[1] with { TimestampNanoseconds = 17_000_000 }, postWrap, out _), Is.False);

        var processor = new BmsAnalogScratchProcessor(65536, 144, 0, BmsAction.Scratch);
        var transitions = new List<BmsScratchTransition>();
        processor.Reset(extended[0], 1000, transitions);
        for (var i = 0; i < trace.Count; i++)
            processor.Sample(extended[i], trace[i].Value, transitions);
        processor.Advance(postWrap + 60_000_000, transitions);
        Assert.That(transitions, Is.EqualTo(new[]
        {
            new BmsScratchTransition(extended[0], BmsAction.Scratch, true),
            new BmsScratchTransition(postWrap + 60_000_000, BmsAction.Scratch, false),
        }));

        Sdl2.SDL_Event axis(short value, uint timestamp) => new()
        {
            jaxis = new Sdl2.SDL_JoyAxisEvent
            {
                type = Sdl2.SDL_EventType.SDL_JOYAXISMOTION,
                which = device,
                axis = 0,
                axisValue = value,
                timestamp = timestamp,
            },
        };
    }

    [TestCase(true, true, TestName = "Sdl3GamepadReleaseSurvivesClosingAssignment")]
    [TestCase(true, false, TestName = "Sdl3RawReleaseSurvivesClosingAssignment")]
    [TestCase(false, true, TestName = "Sdl2GamepadReleaseSurvivesClosingAssignment")]
    public void AssignmentSuppressesOnlyItsOwnPressAndRelease(bool sdl3, bool mapped)
    {
        using var window = new FrameworkWindow(sdl3);
        uint attach() => sdl3 ? (uint)window.AttachJoystick(mapped) : (uint)window.AttachSdl2Joystick();
        void button(uint id, int index, bool down) => window.SetButton(id, index, down);
        var assigning = attach();
        var playing = attach();
        using var capture = startCapture(window);
        const int index = 0;

        var state = new InputState();
        var handler = new IgnoredStateChanges();
        button(playing, index, true);
        var otherDown = window.ReadStandardInput().OfType<JoystickButtonInput>().Single();
        otherDown.Apply(state, handler);
        var sharedButton = otherDown.Entries.Single().Button;
        Assert.That(state.Joystick.Buttons.IsPressed(sharedButton), Is.True);

        Assert.That(capture.TryBeginAssignment(assigning), Is.True);
        button(assigning, index, true);
        Assert.That(window.ReadStandardInput().OfType<JoystickButtonInput>(), Is.Empty);
        Assert.That(read(capture).Where(input => input.Kind == BmsControllerEventKind.Button)
            .Select(input => (input.DeviceId, input.Isolated)), Is.EqualTo(new[] { ((uint?)playing, false), ((uint?)assigning, true) }));

        // Close the panel while the captured button remains pressed, then reopen it without waiting for the release.
        capture.Dispose();
        using var reopened = startCapture(window);
        button(assigning, index, false);
        foreach (var conventional in window.ReadStandardInput().OfType<JoystickButtonInput>())
            conventional.Apply(state, handler);
        Assert.That(state.Joystick.Buttons.IsPressed(sharedButton), Is.True);
        Assert.That(read(reopened).Single(input => input.Kind == BmsControllerEventKind.Button).Isolated, Is.True);

        button(playing, index, false);
        var otherUp = window.ReadStandardInput().OfType<JoystickButtonInput>().Single();
        otherUp.Apply(state, handler);
        Assert.That(state.Joystick.Buttons.IsPressed(sharedButton), Is.False);
        button(assigning, index, true);
        Assert.That(window.ReadStandardInput().OfType<JoystickButtonInput>().Single().Entries.Single().IsPressed, Is.True);

        // A press accepted before assignment must still receive its release.
        Assert.That(reopened.TryBeginAssignment(assigning), Is.True);
        button(assigning, index, false);
        Assert.That(window.ReadStandardInput().OfType<JoystickButtonInput>().Single().Entries.Single().IsPressed, Is.False);
        button(assigning, index, true);
        Assert.That(window.ReadStandardInput().OfType<JoystickButtonInput>(), Is.Empty);
        reopened.EndAssignment();
        button(assigning, index, false);
        Assert.That(window.ReadStandardInput().OfType<JoystickButtonInput>(), Is.Empty);
    }

    [Test]
    public void AssignmentWillNotInterceptABeforeStartQueuedPress()
    {
        using var window = new FrameworkWindow();
        var device = window.AttachJoystick(gamepad: false);
        using var capture = startCapture(window);

        pushButton(device, 3, true);
        Assert.That(capture.TryBeginAssignment((uint)device), Is.False);
        window.Poll();

        Assert.That(read(capture).Single().Isolated, Is.False);
        Assert.That(window.ReadStandardInput().OfType<JoystickButtonInput>().Single().Entries.Single().IsPressed, Is.True);
        Assert.That(capture.TryBeginAssignment((uint)device), Is.True);
    }

    [Test]
    public void AssignmentCloseAndDisconnectOnlyDrainPreviouslySuppressedControls()
    {
        using var window = new FrameworkWindow();
        var assigning = (uint)window.AttachJoystick();
        var playing = (uint)window.AttachJoystick();
        using var capture = startCapture(window);

        Assert.That(capture.TryBeginAssignment(assigning), Is.True);
        window.SetButton(assigning, 0, true);
        capture.EndAssignment();
        Assert.That(capture.TryBeginAssignment(assigning), Is.True);
        window.SetButton(assigning, 1, true);
        capture.EndAssignment();
        Assert.That(window.ReadStandardInput().OfType<JoystickButtonInput>(), Is.Empty);

        window.SetButton(playing, 0, true);
        Assert.That(window.ReadStandardInput().OfType<JoystickButtonInput>().Single().Entries.Single().IsPressed, Is.True);
        window.SetButton(assigning, 0, false);
        window.SetButton(assigning, 1, false);
        Assert.That(window.ReadStandardInput().OfType<JoystickButtonInput>(), Is.Empty);
        Assert.That(read(capture).Where(input => input.Isolated).Select(input => (input.Channel, input.Value)),
            Is.EqualTo(new (byte, short)[] { (0, 1), (1, 1), (0, 0), (1, 0) }));

        Assert.That(capture.TryBeginAssignment(assigning), Is.True);
        window.SetButton(assigning, 0, true);
        window.DetachJoystick((SDL_JoystickID)assigning);
        capture.Dispose();
        var replacement = (uint)window.AttachJoystick();
        Assert.That(replacement, Is.Not.EqualTo(assigning));
        using var reopened = startCapture(window);
        window.ReadStandardInput();
        window.SetButton(replacement, 0, true);
        window.SetButton(replacement, 0, false);
        Assert.That(window.ReadStandardInput().OfType<JoystickButtonInput>().SelectMany(edge => edge.Entries).Select(entry => entry.IsPressed),
            Is.EqualTo(new[] { true, false }));
    }

    [Test]
    public void FocusLossStopsSelectingControlsAndCompletesOnlySuppressedPresses()
    {
        using var window = new FrameworkWindow();
        var assigning = (uint)window.AttachJoystick();
        var playing = (uint)window.AttachJoystick();
        using var capture = startCapture(window);
        var focus = (Bindable<bool>)window.Window.IsActive;
        focus.Value = true;
        Assert.That(capture.TryBeginAssignment(assigning), Is.True);
        window.SetButton(assigning, 0, true);
        Assert.That(window.ReadStandardInput().OfType<JoystickButtonInput>(), Is.Empty);
        focus.Value = false;
        window.SetButton(assigning, 1, true);
        window.SetButton(playing, 0, true);
        window.SetButton(assigning, 0, false);
        Assert.That(window.ReadStandardInput().OfType<JoystickButtonInput>().SelectMany(input => input.Entries).Select(entry => entry.IsPressed),
            Is.EqualTo(new[] { true, true }));
        window.SetButton(assigning, 1, false);
        window.SetButton(playing, 0, false);
        Assert.That(window.ReadStandardInput().OfType<JoystickButtonInput>().SelectMany(input => input.Entries).Select(entry => entry.IsPressed),
            Is.EqualTo(new[] { false, false }));
    }

    [Test]
    public void AxisCalibrationSuppressesOnlyTheSelectedDevicesSelectedAxis()
    {
        using var window = new FrameworkWindow();
        var selected = window.AttachJoystick();
        var other = window.AttachJoystick();
        using var capture = startCapture(window);
        Assert.That(capture.TryBeginAssignment((uint)selected, axis: true, channel: 0), Is.True);
        window.SetAxis(selected, 0, 17000);
        Assert.That(read(capture).Last().Isolated, Is.True);
        Assert.That(window.ReadStandardInput().OfType<JoystickAxisInput>(), Is.Empty);
        window.SetAxis(other, 0, 19000);
        Assert.That(window.ReadStandardInput().OfType<JoystickAxisInput>(), Is.Not.Empty);
        window.SetAxis(selected, 1, 18000);
        Assert.That(window.ReadStandardInput().OfType<JoystickAxisInput>(), Is.Not.Empty);
        window.SetAxis(selected, 0, 0);
        Assert.That(window.ReadStandardInput().OfType<JoystickAxisInput>(), Is.Empty);
        capture.EndAssignment();
        window.SetAxis(selected, 0, 10000);
        Assert.That(window.ReadStandardInput().OfType<JoystickAxisInput>(), Is.Not.Empty);
    }

    [TestCase((short)0, true, true)]
    [TestCase((short)16001, true, false)]
    [TestCase((short)-12345, true, false)]
    [TestCase(short.MaxValue, false, false)]
    [TestCase((short)1, false, false)]
    public void CalibrationStartDistinguishesZeroFromValidAbsolutePositions(short initial, bool mapped, bool canIsolate)
    {
        using var window = new FrameworkWindow();
        var device = window.AttachJoystick(gamepad: mapped);
        using var capture = startCapture(window);

        window.SetAxis(device, 0, initial);
        Assert.That(SDL_GetJoystickAxis(SDL_GetJoystickFromID(device), 0), Is.EqualTo(initial));
        _ = read(capture);
        window.ReadStandardInput();
        Assert.That(capture.TryBeginAssignment((uint)device, axis: true, channel: 0), Is.EqualTo(canIsolate));

        // All of these positions lie on a quantization grid that has no exact zero.
        short[] grid = [7999, 15999, 31999, -31999, -15999, -1];
        foreach (var position in grid)
            window.SetAxis(device, 0, position);
        var samples = read(capture).Where(input => input.Value != 0).ToArray();
        Assert.That(samples.Select(input => input.Value), Is.EqualTo(grid));
        Assert.That(samples.Select(input => input.Isolated), Is.All.EqualTo(canIsolate));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ForwardingAnArbitraryStartCalibrationToTheClientChangesTheSharedDirection(bool anotherDeviceStillHolds)
    {
        using var window = new FrameworkWindow();
        var selected = window.AttachJoystick();
        var other = window.AttachJoystick();
        using var capture = startCapture(window);
        var state = new InputState();
        var handler = new IgnoredStateChanges();

        window.SetAxis(selected, 0, 20000);
        var nativeAxis = window.ReadStandardInput().OfType<JoystickAxisInput>().Last();
        nativeAxis.Apply(state, handler);
        if (anotherDeviceStillHolds)
        {
            window.SetAxis(other, 0, 25000);
            foreach (var input in window.ReadStandardInput())
                input.Apply(state, handler);
        }

        var axis = nativeAxis.Axes.Single().Source;
        var direction = JoystickButton.FirstAxisPositive + (int)axis;
        Assert.That(state.Joystick.Buttons.IsPressed(direction), Is.True);
        Assert.That(capture.TryBeginAssignment((uint)selected, axis: true, channel: 0), Is.False);
        Assert.That(capture.InspectAxisKeys((uint)selected, 0), Has.Length.EqualTo(2));

        window.SetAxis(selected, 0, 0);
        foreach (var input in window.ReadStandardInput())
            input.Apply(state, handler);
        Assert.That(read(capture).Last().Value, Is.Zero);
        Assert.That(state.Joystick.Buttons.IsPressed(direction), Is.False);
        Assert.That(SDL_GetJoystickAxis(SDL_GetJoystickFromID(other), 0), Is.EqualTo(anotherDeviceStillHolds ? 25000 : 0));
    }

    [Test]
    public void DiagnosticTraceLabelsNativeRoutesAndDoesNotChangeTheBmsQueue()
    {
        using var window = new FrameworkWindow();
        var pad = window.AttachJoystick(hats: 1);
        using var capture = startCapture(window, capacity: 4);
        Assert.That(capture.Trace, Is.Null);
        capture.Trace = new BmsControllerTrace();
        _ = capture.SnapshotDevices();

        Assert.That((bool)SDL_SetJoystickVirtualHat(SDL_GetJoystickFromID(pad), 0, 1), Is.True, SDL_GetError());
        SDL_UpdateJoysticks();
        window.Poll();
        window.SetButton(pad, 0, true);
        for (var i = 1; i <= 12; i++)
            window.SetAxis(pad, 0, (short)(i * 100));

        var actual = read(capture);
        Assert.That(actual.Any(input => input.Kind == BmsControllerEventKind.Hat), Is.False);
        Assert.That(actual.Count(input => input.Kind == BmsControllerEventKind.Button && input.Value == 1), Is.EqualTo(1));
        var trace = capture.Trace.Export();
        Assert.That(trace, Does.Contain("vid=ABCD pid=CAFE handle=open axes=2 buttons=24 hats=1"));
        Assert.That(trace, Does.Contain($"Joystick Hat id={(uint)pad} control=0 value=1 hat-unsupported"));
        Assert.That(trace, Does.Contain($"Joystick Button id={(uint)pad} control=0 value=1 queued"));
        Assert.That(trace, Does.Contain($"Gamepad Button id={(uint)pad} control=0 value=1 gamepad-mirror"));
        Assert.That(trace, Does.Contain("queue-full"));

        for (var i = 1; i <= 300; i++)
            window.SetAxis(pad, 0, (short)(-i * 10));
        capture.Trace.Record("assignment outcome");
        Assert.That(capture.Trace.Export().Split('\n'), Has.Length.LessThanOrEqualTo(258));
        Assert.That(capture.Trace.Export(), Does.Contain("assignment outcome"));
        Assert.That(capture.Trace.Export(), Does.Not.Contain("omitted=0"));
    }

    [TestCase((short)16001)]
    [TestCase((short)-16001)]
    [TestCase((short)32765)]
    public void RawObservationMeasuresACompleteQuantizedTurnFromAnyPosition(short initial)
    {
        using var window = new FrameworkWindow();
        var device = window.AttachJoystick(gamepad: false);
        using var capture = startCapture(window);

        window.SetAxis(device, 0, initial);
        _ = read(capture);
        for (var i = 1; i <= 8; i++)
            window.SetAxis(device, 0, unchecked((short)(initial + 8192 * i)));

        var turn = read(capture).Where(input => input.Kind == BmsControllerEventKind.Axis).ToArray();
        Assert.That(turn.Length, Is.EqualTo(8));
        Assert.That(turn.All(input => input.DeviceId == (uint)device && input.Value != 0 && !input.Isolated), Is.True);
        Assert.That(BmsControllerDeviceSettings.MeasureCalibration([initial, .. turn.Select(input => input.Value)], 65536),
            Is.EqualTo((65536, 65536)));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void NeutralAxisAfterCalibrationOnlyCompletesASuppressedMotion(bool newMotion)
    {
        using var window = new FrameworkWindow();
        var selected = window.AttachJoystick();
        var other = window.AttachJoystick();
        using var capture = startCapture(window);
        var state = new InputState();
        var handler = new IgnoredStateChanges();

        window.SetAxis(other, 0, 20000);
        var conventional = window.ReadStandardInput().OfType<JoystickAxisInput>().Last();
        conventional.Apply(state, handler);
        var axis = conventional.Axes.Single().Source;
        var direction = JoystickButton.FirstAxisPositive + (int)axis;
        Assert.That(state.Joystick.Buttons.IsPressed(direction), Is.True);

        Assert.That(capture.TryBeginAssignment((uint)selected, axis: true, channel: 0), Is.True);
        window.SetAxis(selected, 0, 18000);
        Assert.That(window.ReadStandardInput().OfType<JoystickAxisInput>(), Is.Empty);
        capture.EndAssignment();

        if (newMotion)
        {
            window.SetAxis(selected, 0, 23000);
            window.ReadStandardInput().OfType<JoystickAxisInput>().Single().Apply(state, handler);
            Assert.That(state.Joystick.Buttons.IsPressed(direction), Is.True);
        }

        window.SetAxis(selected, 0, 0);
        var resets = window.ReadStandardInput().OfType<JoystickAxisInput>().ToArray();
        Assert.That(resets, Has.Length.EqualTo(newMotion ? 1 : 0));
        foreach (var reset in resets)
            reset.Apply(state, handler);
        Assert.That(state.Joystick.Buttons.IsPressed(direction), Is.EqualTo(!newMotion));
    }

    private sealed class IgnoredStateChanges : IInputStateChangeHandler
    {
        public void HandleInputStateChange(InputStateChangeEvent inputStateChange) { }
    }

    private static BmsControllerCapture startCapture(FrameworkWindow client, int capacity = 4096)
    {
        var capture = BmsControllerCapture.TryStart(client.Window, capacity);
        Assert.That(capture, Is.Not.Null, SDL_GetError());
        return capture!;
    }

    private static List<BmsControllerEvent> read(BmsControllerCapture capture)
    {
        var result = new List<BmsControllerEvent>();
        while (capture.TryRead(out var input))
            result.Add(input);
        return result;
    }

    private static SDL_Event createButton(SDL_JoystickID id, byte index, bool pressed) => new()
    {
        jbutton = new SDL_JoyButtonEvent
        {
            type = pressed ? SDL_EventType.SDL_EVENT_JOYSTICK_BUTTON_DOWN : SDL_EventType.SDL_EVENT_JOYSTICK_BUTTON_UP,
            which = id,
            button = index,
            down = pressed,
        },
    };

    private static void pushButton(SDL_JoystickID id, byte index, bool pressed)
    {
        var input = createButton(id, index, pressed);
        if (!SDL_PushEvent(&input))
            throw new InvalidOperationException(SDL_GetError());
    }

    // Use the framework's real SDL constructor, queue consumer and input handler with no rendered window.
    internal sealed class FrameworkWindow : IDisposable
    {
        private readonly HeadlessGameHost host = new();
        private readonly JoystickHandler standardHandler = new();
        private readonly IWindow window;
        private readonly MethodInfo poll;
        private readonly FieldInfo update;
        private readonly List<SDL_JoystickID> connected = [];
        private readonly List<int> connectedSdl2 = [];
        private readonly bool sdl3;
        private readonly string? previousSdl2Hint;

        public FrameworkWindow(bool sdl3 = true)
        {
            this.sdl3 = sdl3;
            var backend = sdl3 ? "SDL3" : "SDL2";
            var type = typeof(IWindow).Assembly.GetType($"osu.Framework.Platform.{backend}.{backend}DesktopWindow", throwOnError: true)!;
            window = (IWindow)Activator.CreateInstance(type, GraphicsSurfaceType.OpenGL, nameof(BmsControllerSdlCaptureTest))!;
            poll = type.BaseType!.GetMethod("pollSDLEvents", BindingFlags.Instance | BindingFlags.NonPublic)!;
            update = type.BaseType!.GetField(nameof(IWindow.Update), BindingFlags.Instance | BindingFlags.NonPublic)!;

            typeof(GameHost).GetProperty(nameof(GameHost.Window))!.SetValue(host, window);
            Assert.That(standardHandler.Initialize(host), Is.True);
            if (sdl3)
                Assert.That((bool)SDL_SetHint(SDL_HINT_JOYSTICK_ALLOW_BACKGROUND_EVENTS, "1"), Is.True, SDL_GetError());
            else
            {
                previousSdl2Hint = Sdl2.SDL_GetHint(Sdl2.SDL_HINT_JOYSTICK_ALLOW_BACKGROUND_EVENTS);
                Assert.That(Sdl2.SDL_SetHint(Sdl2.SDL_HINT_JOYSTICK_ALLOW_BACKGROUND_EVENTS, "1"), Is.EqualTo(Sdl2.SDL_bool.SDL_TRUE));
                TestContext.Out.WriteLine(Sdl2.SDL_GetRevision());
            }
            Poll();
        }

        public IWindow Window => window;
        public JoystickHandler StandardHandler => standardHandler;

        public int UpdateSubscriptions => (update.GetValue(window) as Action)?.GetInvocationList().Length ?? 0;

        public void Poll()
        {
            PollNative();
            RaiseUpdate();
        }

        public void PollNative() => poll.Invoke(window, null);

        public void PushTrace(IEnumerable<BmsControllerEvent> batch)
        {
            foreach (var input in batch)
            {
                var id = (SDL_JoystickID)input.DeviceId!.Value;
                var native = input.Kind == BmsControllerEventKind.Axis
                    ? new SDL_Event { jaxis = new SDL_JoyAxisEvent
                      {
                          type = SDL_EventType.SDL_EVENT_JOYSTICK_AXIS_MOTION, which = id, axis = input.Channel, value = input.Value,
                      } }
                    : createButton(id, input.Channel, input.Value != 0);
                native.common.timestamp = input.TimestampNanoseconds;
                Assert.That((bool)SDL_PushEvent(&native), Is.True, SDL_GetError());
            }

            Poll();
        }

        public void RaiseUpdate() => (update.GetValue(window) as Action)?.Invoke();

        public SDL_JoystickID AttachJoystick(bool gamepad = true, int buttons = 24, int hats = 0)
        {
            var description = new SDL_VirtualJoystickDesc
            {
                version = (uint)sizeof(SDL_VirtualJoystickDesc),
                type = (ushort)(gamepad ? SDL_JoystickType.SDL_JOYSTICK_TYPE_GAMEPAD : SDL_JoystickType.SDL_JOYSTICK_TYPE_UNKNOWN),
                vendor_id = 0xabcd,
                product_id = 0xcafe,
                naxes = 2,
                nbuttons = (ushort)buttons,
                nhats = (ushort)hats,
                axis_mask = gamepad ? 3u : 0,
                button_mask = gamepad ? 1u : 0,
            };
            var id = SDL_AttachVirtualJoystick(&description);
            Assert.That((uint)id, Is.Not.Zero, SDL_GetError());
            connected.Add(id);
            Poll();
            Assert.That(SDL_GetJoystickFromID(id) != null, Is.True, SDL_GetError());
            return id;
        }

        public void DetachJoystick(SDL_JoystickID id)
        {
            Assert.That((bool)SDL_DetachVirtualJoystick(id), Is.True, SDL_GetError());
            connected.Remove(id);
            Poll();
        }

        public int AttachSdl2Joystick()
        {
            var index = Sdl2.SDL_JoystickAttachVirtual((int)Sdl2.SDL_JoystickType.SDL_JOYSTICK_TYPE_GAMECONTROLLER, 2, 16, 0);
            Assert.That(index, Is.GreaterThanOrEqualTo(0), Sdl2.SDL_GetError());
            var id = Sdl2.SDL_JoystickGetDeviceInstanceID(index);
            Assert.That(id, Is.GreaterThanOrEqualTo(0));
            connectedSdl2.Add(id);
            Poll();
            return id;
        }

        public void DetachSdl2Joystick(int id)
        {
            var index = Enumerable.Range(0, Sdl2.SDL_NumJoysticks()).Single(i => Sdl2.SDL_JoystickGetDeviceInstanceID(i) == id);
            Assert.That(Sdl2.SDL_JoystickDetachVirtual(index), Is.Zero, Sdl2.SDL_GetError());
            connectedSdl2.Remove(id);
            Poll();
        }

        public void QueueAxis(uint device, int axis, short value)
        {
            if (sdl3)
            {
                Assert.That((bool)SDL_SetJoystickVirtualAxis(SDL_GetJoystickFromID((SDL_JoystickID)device), axis, value), Is.True, SDL_GetError());
                SDL_UpdateJoysticks();
            }
            else
            {
                Assert.That(Sdl2.SDL_JoystickSetVirtualAxis(Sdl2.SDL_JoystickFromInstanceID((int)device), axis, value), Is.Zero, Sdl2.SDL_GetError());
                Sdl2.SDL_JoystickUpdate();
            }
        }

        public void SetAxis(SDL_JoystickID id, int axis, short value)
        {
            Assert.That((bool)SDL_SetJoystickVirtualAxis(SDL_GetJoystickFromID(id), axis, value), Is.True, SDL_GetError());
            Poll();
        }

        public void SetButton(SDL_JoystickID id, int button, bool down)
        {
            Assert.That((bool)SDL_SetJoystickVirtualButton(SDL_GetJoystickFromID(id), button, down), Is.True, SDL_GetError());
            Poll();
        }

        public void SetButton(uint id, int button, bool down)
        {
            if (sdl3)
                SetButton((SDL_JoystickID)id, button, down);
            else
            {
                Assert.That(Sdl2.SDL_JoystickSetVirtualButton(Sdl2.SDL_JoystickFromInstanceID((int)id), button, down ? (byte)1 : (byte)0),
                    Is.Zero, Sdl2.SDL_GetError());
                Poll();
            }
        }

        public List<IInput> ReadStandardInput()
        {
            var inputs = new List<IInput>();
            standardHandler.CollectPendingInputs(inputs);
            return inputs;
        }

        public void Dispose()
        {
            foreach (var id in connected.ToArray())
                DetachJoystick(id);

            foreach (var id in connectedSdl2.ToArray())
                DetachSdl2Joystick(id);

            if (sdl3)
                SDL_ResetHint(SDL_HINT_JOYSTICK_ALLOW_BACKGROUND_EVENTS);
            else
                Sdl2.SDL_SetHint(Sdl2.SDL_HINT_JOYSTICK_ALLOW_BACKGROUND_EVENTS, previousSdl2Hint);
            standardHandler.Dispose();
            typeof(GameHost).GetProperty(nameof(GameHost.Window))!.SetValue(host, null);
            window.Dispose();
            host.Dispose();
        }
    }
}
