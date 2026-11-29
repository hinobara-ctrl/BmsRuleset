#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using osu.Framework.Input;
using osu.Framework.Input.Handlers.Joystick;
using osu.Framework.Input.StateChanges;
using osu.Framework.Platform;
using osu.Game.Rulesets.BmsRuleset.BmsParser;
using osu.Game.Rulesets.BmsRuleset.IO.Input;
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
    private sealed class FrameworkWindow : IDisposable
    {
        private readonly HeadlessGameHost host = new();
        private readonly JoystickHandler standardHandler = new();
        private readonly IWindow window;
        private readonly MethodInfo poll;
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

        public void Poll() => poll.Invoke(window, null);

        public SDL_JoystickID AttachJoystick(bool gamepad = true)
        {
            var description = new SDL_VirtualJoystickDesc
            {
                version = (uint)sizeof(SDL_VirtualJoystickDesc),
                type = (ushort)(gamepad ? SDL_JoystickType.SDL_JOYSTICK_TYPE_GAMEPAD : SDL_JoystickType.SDL_JOYSTICK_TYPE_UNKNOWN),
                vendor_id = 0xabcd,
                product_id = 0xcafe,
                naxes = 2,
                nbuttons = 24,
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
