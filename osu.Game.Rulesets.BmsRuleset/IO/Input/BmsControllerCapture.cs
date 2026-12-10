using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using HarmonyLib;
using osu.Framework.Bindables;
using osu.Framework.Input.Bindings;
using osu.Framework.Platform;
using SDL;
using Sdl2 = SDL2.SDL;
using static SDL.SDL3;

namespace osu.Game.Rulesets.BmsRuleset.IO.Input;

internal enum BmsControllerEventKind
{
    Connected,
    Disconnected,
    Button,
    Axis,
    AxisBaseline,
    AxisBaselineMissing,
    Hat,
}

internal readonly record struct BmsControllerEvent(BmsControllerEventKind Kind, uint? DeviceId, ulong TimestampNanoseconds, byte Channel = 0, short Value = 0, bool Isolated = false);

internal readonly record struct BmsControllerDevice(uint Id, string Model, string? Name, string? Serial, string? Path,
                                                    int? Axes = null, int? Buttons = null);

internal sealed unsafe class BmsControllerCapture : IDisposable
{
    private const ulong nanoseconds_per_millisecond = 1_000_000;
    private const string harmony_id = "osu.Game.Rulesets.BmsRuleset.ControllerCapture";
    private static readonly Lock sessionGate = new();
    private static BmsControllerCapture? active;
    private static bool unavailable;

    private readonly IWindow window;
    private readonly bool sdl3;
    private readonly MethodInfo target;
    private readonly Harmony harmony = new(harmony_id);
    private static readonly Lock queueGate = new();
    private readonly HashSet<(uint Device, bool Gamepad, bool Axis, byte Channel)> pendingReleases = [];
    private BmsControllerAssignment? assignment;
    private readonly Queue<BmsControllerEvent> events;
    private readonly HashSet<(uint Device, byte Axis)> axisBaselines = [];
    private readonly int capacity;
    private bool stopped;
    private bool faulted;
    private readonly Func<int, uint?> resolveSdl2DeviceIndex;
    private long droppedEvents;
    internal volatile BmsControllerTrace? Trace;
    internal string Backend => sdl3 ? "SDL3" : "SDL2";
    private int dispatchedCount;
    private ulong dispatchTime;
    private ulong closedDispatchTime;

    private BmsControllerCapture(IWindow window, bool sdl3, MethodInfo target, int capacity, Func<int, uint?>? resolveSdl2DeviceIndex)
    {
        this.window = window;
        this.sdl3 = sdl3;
        this.target = target;
        this.capacity = capacity;
        this.resolveSdl2DeviceIndex = resolveSdl2DeviceIndex ?? resolveSdl2Index;
        events = new Queue<BmsControllerEvent>(capacity);
    }

    // SDL may discard events before dispatch. This counter measures only capture queue overflow.
    internal long DroppedCaptureEvents => Interlocked.Read(ref droppedEvents);

    internal bool IsFaulted => Volatile.Read(ref faulted);

    internal static BmsControllerCapture? TryStart(IWindow? window, int capacity = 4096, Func<int, uint?>? resolveSdl2DeviceIndex = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);

        if (window == null)
            return null;

        lock (sessionGate)
        {
            if (unavailable || active is { } owner && (!owner.stopped || !ReferenceEquals(owner.window, window)))
                return null;

            BmsControllerCapture? capture = null;
            try
            {
                if (getWindowType(window, out var sdl3) is not { } windowType)
                    return null;

                var backend = sdl3 ? "SDL3" : "SDL2";
                var initialized = sdl3 ? SDL_WasInit(SDL_InitFlags.SDL_INIT_JOYSTICK) != 0 : Sdl2.SDL_WasInit(Sdl2.SDL_INIT_JOYSTICK) != 0;
                if (!initialized)
                    return null;

                var target = AccessTools.DeclaredMethod(windowType, "HandleEvent", [sdl3 ? typeof(SDL_Event) : typeof(Sdl2.SDL_Event)]);
                if (target == null || target.ReturnType != typeof(void))
                {
                    BmsLogger.Log($"BMS controller capture unavailable: {backend} event dispatch signature differs.");
                    return null;
                }

                capture = new BmsControllerCapture(window, sdl3, target, capacity, resolveSdl2DeviceIndex);
                var previous = active;
                if (previous == null)
                {
                    // Observe the events the window really dispatches, including when an assignment intercepts them.
                    capture.harmony.Patch(target, prefix: new HarmonyMethod(typeof(BmsControllerCapture), sdl3 ? nameof(observeSdl3) : nameof(observeSdl2)));
                }

                lock (queueGate)
                {
                    if (previous != null)
                    {
                        capture.pendingReleases.UnionWith(previous.pendingReleases);
                        previous.pendingReleases.Clear();
                        previous.detach();
                    }
                    window.Update += capture.completeDispatch;
                    window.Exited += capture.exit;
                    window.IsActive.ValueChanged += capture.focusChanged;
                    Volatile.Write(ref active, capture);
                }
                return capture;
            }
            catch (Exception exception)
            {
                if (active == null)
                    capture?.unpatch();
                BmsLogger.Error(exception, "Failed to start BMS controller capture.");
                return null;
            }
        }
    }

    internal bool TryBeginAssignment(uint device, bool axis = false, byte? channel = null) =>
        prepareAssignment(device, axis, channel, activate: true) != null;

    internal InputKey[] InspectAxisKeys(uint device, byte channel) =>
        prepareAssignment(device, axis: true, channel, activate: false)?.ConventionalKeys(channel, sdl3) ?? [];

    private BmsControllerAssignment? prepareAssignment(uint device, bool axis, byte? channel, bool activate)
    {
        lock (sessionGate)
        {
            if (!ReferenceEquals(active, this) || stopped || IsFaulted)
                return null;

            try
            {
                if (sdl3)
                    SDL_LockJoysticks();
                else
                    Sdl2.SDL_LockJoysticks();
                try
                {
                    // Do not take ownership of an edge queued before the assignment started.
                    var next = activate && hasPendingJoystickEvents() ? null
                        : BmsControllerAssignment.Create(sdl3, device, axis, channel, requireNeutral: activate);
                    if (activate)
                        lock (queueGate)
                            assignment = next;
                    return next;
                }
                finally
                {
                    if (sdl3)
                        SDL_UnlockJoysticks();
                    else
                        Sdl2.SDL_UnlockJoysticks();
                }
            }
            catch (Exception exception)
            {
                if (activate)
                    EndAssignment();
                BmsLogger.Error(exception, "Failed to prepare the BMS controller assignment.");
                return null;
            }
        }
    }

    internal InputKey[] GetAssignmentKeys(byte channel)
    {
        lock (queueGate)
            return assignment?.ConventionalKeys(channel, sdl3) ?? [];
    }

    internal void EndAssignment()
    {
        lock (queueGate)
            assignment = null;
    }

    private void focusChanged(ValueChangedEvent<bool> state)
    {
        if (!state.NewValue)
            EndAssignment();
    }

    internal bool TryRead(out BmsControllerEvent input)
    {
        lock (queueGate)
        {
            if (!events.TryDequeue(out input))
                return false;
            if (dispatchedCount > 0)
                dispatchedCount--;
            return true;
        }
    }

    internal ulong ReadDispatch(List<BmsControllerEvent> batch, out long dropped, out ulong closedThrough)
    {
        lock (queueGate)
        {
            dropped = droppedEvents;
            closedThrough = closedDispatchTime;
            while (dispatchedCount > 0)
            {
                batch.Add(events.Dequeue());
                dispatchedCount--;
            }
            return dispatchTime;
        }
    }

    private static Type? getWindowType(IWindow? window, out bool sdl3)
    {
        var framework = typeof(IWindow).Assembly;
        var type = framework.GetType("osu.Framework.Platform.SDL3.SDL3Window");
        sdl3 = type?.IsInstanceOfType(window) == true;
        if (sdl3)
            return type;
        type = framework.GetType("osu.Framework.Platform.SDL2.SDL2Window");
        return type?.IsInstanceOfType(window) == true ? type : null;
    }

    internal static BmsControllerDevice[] ConnectedDevices(IWindow? window)
    {
        try
        {
            if (getWindowType(window, out var isSdl3) == null)
                return [];
            return isSdl3
                ? SDL_WasInit(SDL_InitFlags.SDL_INIT_JOYSTICK) != 0 ? snapshotSdl3() : []
                : Sdl2.SDL_WasInit(Sdl2.SDL_INIT_JOYSTICK) != 0 ? snapshotSdl2() : [];
        }
        catch (Exception exception)
        {
            BmsLogger.Error(exception, "BMS controller enumeration failed.");
            return [];
        }
    }

    internal BmsControllerDevice[] SnapshotDevices()
    {
        lock (sessionGate)
        {
            try
            {
                return ReferenceEquals(active, this) && !IsFaulted ? sdl3 ? snapshotSdl3(Trace) : snapshotSdl2(Trace) : [];
            }
            catch (Exception exception)
            {
                fail(exception);
                return [];
            }
        }
    }

    internal bool TryRequestAxisBaseline(uint device, byte axis)
    {
        lock (sessionGate)
        {
            if (!ReferenceEquals(active, this) || IsFaulted)
                return false;

            var request = (device, axis);
            if (axisBaselines.Contains(request))
                return true;
            if (axisBaselines.Count == capacity)
                return false;


            axisBaselines.Add(request);
            return true;
        }
    }

    internal ulong GetMonotonicTimeNanoseconds() => sdl3 ? SDL_GetTicksNS() : Sdl2.SDL_GetTicks64() * nanoseconds_per_millisecond;

    internal bool TryGetTimestamp(in BmsControllerEvent input, ulong through, out ulong timestamp)
    {
        timestamp = input.TimestampNanoseconds;
        if (sdl3 || input.Kind is BmsControllerEventKind.AxisBaseline or BmsControllerEventKind.AxisBaselineMissing)
            return timestamp <= through;

        // SDL2's event timestamp wraps, but the clock sampled at the end of dispatch is 64-bit.
        var now = through / nanoseconds_per_millisecond;
        var age = unchecked((uint)now - (uint)(timestamp / nanoseconds_per_millisecond));
        if (age > now || age > int.MaxValue)
            return false;

        timestamp = (now - age) * nanoseconds_per_millisecond;
        return true;
    }

    private void completeDispatch()
    {
        lock (sessionGate)
        {
            if (stopped)
            {
                lock (queueGate)
                    if (pendingReleases.Count == 0)
                        finish();
                return;
            }

            if (IsFaulted || !ReferenceEquals(active, this))
            {
                cancelAxisBaselines();
                return;
            }

            try
            {
                if (sdl3)
                    SDL_LockJoysticks();
                else
                    Sdl2.SDL_LockJoysticks();

                try
                {
                    // Update runs after the window drains its dispatch batch. Check for fresh native
                    // joystick events while producers are locked so the snapshot cannot overtake them.
                    var time = GetMonotonicTimeNanoseconds();
                    var pending = hasPendingJoystickEvents();
                    lock (queueGate)
                    {
                        dispatchTime = time;
                        dispatchedCount = events.Count;
                        // Pending input can delay deadlines and the native snapshot, but not events already dispatched.
                        if (pending)
                            return;

                        // SDL2 may reuse the current millisecond for a sample in the next dispatch.
                        closedDispatchTime = sdl3 ? time : time >= nanoseconds_per_millisecond ? time - 1 : 0;
                        if (axisBaselines.Count > capacity - events.Count)
                            return;

                        foreach (var (device, axis) in axisBaselines)
                        {
                            var position = readAxisBaseline(device, axis);
                            var kind = position.HasValue ? BmsControllerEventKind.AxisBaseline : BmsControllerEventKind.AxisBaselineMissing;
                            events.Enqueue(new(kind, device, time, axis, position.GetValueOrDefault()));
                        }
                        dispatchedCount = events.Count;
                    }
                }
                finally
                {
                    if (sdl3)
                        SDL_UnlockJoysticks();
                    else
                        Sdl2.SDL_UnlockJoysticks();
                }
            }
            catch (Exception exception)
            {
                fail(exception);
            }

            cancelAxisBaselines();
        }
    }

    private bool hasPendingJoystickEvents() => sdl3
        ? (bool)SDL_HasEvents((uint)SDL_EventType.SDL_EVENT_JOYSTICK_AXIS_MOTION, (uint)SDL_EventType.SDL_EVENT_JOYSTICK_REMOVED)
        : Sdl2.SDL_HasEvents(Sdl2.SDL_EventType.SDL_JOYAXISMOTION, Sdl2.SDL_EventType.SDL_JOYDEVICEREMOVED) == Sdl2.SDL_bool.SDL_TRUE;

    private short? readAxisBaseline(uint device, byte axis)
    {
        if (sdl3)
        {
            var joystick = SDL_GetJoystickFromID((SDL_JoystickID)device);
            short initial;
            return joystick != null && SDL_JoystickConnected(joystick) && SDL_GetJoystickAxisInitialState(joystick, axis, &initial)
                ? SDL_GetJoystickAxis(joystick, axis) : null;
        }

        var handle = Sdl2.SDL_JoystickFromInstanceID((int)device);
        return handle != 0 && Sdl2.SDL_JoystickGetAttached(handle) == Sdl2.SDL_bool.SDL_TRUE
            && Sdl2.SDL_JoystickGetAxisInitialState(handle, axis, out _) == Sdl2.SDL_bool.SDL_TRUE
            ? Sdl2.SDL_JoystickGetAxis(handle, axis) : null;
    }

    private void cancelAxisBaselines() => axisBaselines.Clear();

    public void Dispose()
    {
        lock (sessionGate)
        {
            if (!ReferenceEquals(active, this))
                return;

            lock (queueGate)
            {
                stopped = true;
                assignment = null;
                events.Clear();
                dispatchedCount = 0;
                cancelAxisBaselines();
                if (pendingReleases.Count == 0)
                    finish();
            }
        }
    }

    private void exit()
    {
        lock (sessionGate)
        lock (queueGate)
        {
            pendingReleases.Clear();
            Dispose();
        }
    }

    private void detach()
    {
        window.Update -= completeDispatch;
        window.Exited -= exit;
        window.IsActive.ValueChanged -= focusChanged;
    }

    private void finish()
    {
        if (!ReferenceEquals(active, this))
            return;
        Volatile.Write(ref active, null);
        detach();
        unpatch();
    }

    private void unpatch()
    {
        try
        {
            harmony.Unpatch(target, HarmonyPatchType.Prefix, harmony_id);
        }
        catch (Exception exception)
        {
            unavailable = true;
            BmsLogger.Error(exception, "Failed to remove BMS controller capture.");
        }
    }

    private void fail(Exception exception)
    {
        lock (queueGate)
        {
            if (faulted)
                return;

            // Keep the prefix inert until the owner disposes it outside the running dispatch.
            Volatile.Write(ref faulted, true);
            assignment = null;
            events.Clear();
            dispatchedCount = 0;
        }

        BmsLogger.Error(exception, "BMS controller capture stopped after an input error.");
    }

    private void invalidateDevice(uint id)
    {
        pendingReleases.RemoveWhere(edge => edge.Device == id);
        if (assignment?.Device == id)
            assignment = null;
    }

    private static bool dispatch(object window, BmsControllerEvent input, bool gamepad = false, bool remapped = false)
    {
        lock (queueGate)
        {
            var capture = Volatile.Read(ref active);
            if (capture == null || !ReferenceEquals(capture.window, window))
                return true;

            var suppress = false;
            if (input.DeviceId is { } id)
            {
                if (input.Kind == BmsControllerEventKind.Disconnected || remapped)
                    capture.invalidateDevice(id);
                else if (input.Kind is BmsControllerEventKind.Button or BmsControllerEventKind.Axis)
                {
                    var axis = input.Kind == BmsControllerEventKind.Axis;
                    var key = (id, gamepad, axis, input.Channel);
                    var selected = capture.assignment?.Select(id, axis, input.Channel, gamepad, input.Value) == true;
                    if (input.Value == 0)
                        suppress = capture.pendingReleases.Remove(key) || (axis && selected);
                    else if (selected)
                    {
                        capture.pendingReleases.Add(key);
                        suppress = true;
                    }
                    else
                        capture.pendingReleases.Remove(key);
                }
            }

            var running = !capture.stopped && !capture.IsFaulted;
            var eligible = !gamepad && !remapped && input.Kind != BmsControllerEventKind.Hat && running;
            var full = eligible && capture.events.Count >= capture.capacity;
            if (full)
                Interlocked.Increment(ref capture.droppedEvents);
            else if (eligible)
                capture.events.Enqueue(input with { Isolated = suppress });

            if (capture.Trace is { AcceptsEvents: true } trace)
            {
                var reason = !running ? "capture-inactive" : remapped ? "remapped" : gamepad ? "gamepad-mirror"
                    : input.Kind == BmsControllerEventKind.Hat ? "hat-unsupported" : full ? "queue-full" : "queued";
                trace.Record($"{input.TimestampNanoseconds} {(gamepad || remapped ? "Gamepad" : "Joystick")} {input.Kind} id={input.DeviceId} control={input.Channel} value={input.Value} {reason} suppressed={suppress}");
            }
            return !suppress;
        }
    }

    private static bool observeSdl3(object __instance, in SDL_Event __0)
    {
        var capture = Volatile.Read(ref active);
        if (capture == null || !ReferenceEquals(capture.window, __instance))
            return true;

        try
        {
            return __0.Type switch
            {
                SDL_EventType.SDL_EVENT_JOYSTICK_ADDED => dispatch(__instance, new(BmsControllerEventKind.Connected, (uint)__0.jdevice.which, __0.jdevice.timestamp)),
                SDL_EventType.SDL_EVENT_JOYSTICK_REMOVED => dispatch(__instance, new(BmsControllerEventKind.Disconnected, (uint)__0.jdevice.which, __0.jdevice.timestamp)),
                SDL_EventType.SDL_EVENT_JOYSTICK_BUTTON_DOWN or SDL_EventType.SDL_EVENT_JOYSTICK_BUTTON_UP
                    => dispatch(__instance, new(BmsControllerEventKind.Button, (uint)__0.jbutton.which, __0.jbutton.timestamp, __0.jbutton.button, __0.jbutton.down ? (short)1 : (short)0)),
                SDL_EventType.SDL_EVENT_JOYSTICK_AXIS_MOTION
                    => dispatch(__instance, new(BmsControllerEventKind.Axis, (uint)__0.jaxis.which, __0.jaxis.timestamp, __0.jaxis.axis, __0.jaxis.value)),
                SDL_EventType.SDL_EVENT_JOYSTICK_HAT_MOTION when capture.Trace != null
                    => dispatch(__instance, new(BmsControllerEventKind.Hat, (uint)__0.jhat.which, __0.jhat.timestamp, __0.jhat.hat, __0.jhat.value)),
                SDL_EventType.SDL_EVENT_GAMEPAD_BUTTON_DOWN or SDL_EventType.SDL_EVENT_GAMEPAD_BUTTON_UP
                    => dispatch(__instance, new(BmsControllerEventKind.Button, (uint)__0.gbutton.which, __0.gbutton.timestamp, __0.gbutton.button, __0.gbutton.down ? (short)1 : (short)0), gamepad: true),
                SDL_EventType.SDL_EVENT_GAMEPAD_AXIS_MOTION
                    => dispatch(__instance, new(BmsControllerEventKind.Axis, (uint)__0.gaxis.which, __0.gaxis.timestamp, __0.gaxis.axis, __0.gaxis.value), gamepad: true),
                SDL_EventType.SDL_EVENT_GAMEPAD_REMAPPED => dispatch(__instance, new(BmsControllerEventKind.Connected, (uint)__0.gdevice.which, __0.gdevice.timestamp), remapped: true),
                _ => true,
            };
        }
        catch (Exception exception)
        {
            capture.fail(exception);
            return true;
        }
    }

    private static bool observeSdl2(object __instance, in Sdl2.SDL_Event __0)
    {
        var capture = Volatile.Read(ref active);
        if (capture == null || !ReferenceEquals(capture.window, __instance))
            return true;

        try
        {
            return __0.type switch
            {
                Sdl2.SDL_EventType.SDL_JOYDEVICEADDED => dispatch(__instance, new(BmsControllerEventKind.Connected, capture.IsFaulted ? null : capture.resolveSdl2DeviceIndex(__0.jdevice.which), __0.jdevice.timestamp * nanoseconds_per_millisecond)),
                Sdl2.SDL_EventType.SDL_JOYDEVICEREMOVED => dispatch(__instance, new(BmsControllerEventKind.Disconnected, (uint)__0.jdevice.which, __0.jdevice.timestamp * nanoseconds_per_millisecond)),
                Sdl2.SDL_EventType.SDL_JOYBUTTONDOWN or Sdl2.SDL_EventType.SDL_JOYBUTTONUP
                    => dispatch(__instance, new(BmsControllerEventKind.Button, (uint)__0.jbutton.which, __0.jbutton.timestamp * nanoseconds_per_millisecond, __0.jbutton.button, __0.jbutton.state)),
                Sdl2.SDL_EventType.SDL_JOYAXISMOTION
                    => dispatch(__instance, new(BmsControllerEventKind.Axis, (uint)__0.jaxis.which, __0.jaxis.timestamp * nanoseconds_per_millisecond, __0.jaxis.axis, __0.jaxis.axisValue)),
                Sdl2.SDL_EventType.SDL_JOYHATMOTION when capture.Trace != null
                    => dispatch(__instance, new(BmsControllerEventKind.Hat, (uint)__0.jhat.which, __0.jhat.timestamp * nanoseconds_per_millisecond, __0.jhat.hat, __0.jhat.hatValue)),
                Sdl2.SDL_EventType.SDL_CONTROLLERBUTTONDOWN or Sdl2.SDL_EventType.SDL_CONTROLLERBUTTONUP
                    => dispatch(__instance, new(BmsControllerEventKind.Button, (uint)__0.cbutton.which, __0.cbutton.timestamp * nanoseconds_per_millisecond, __0.cbutton.button, __0.cbutton.state), gamepad: true),
                Sdl2.SDL_EventType.SDL_CONTROLLERAXISMOTION
                    => dispatch(__instance, new(BmsControllerEventKind.Axis, (uint)__0.caxis.which, __0.caxis.timestamp * nanoseconds_per_millisecond, __0.caxis.axis, __0.caxis.axisValue), gamepad: true),
                Sdl2.SDL_EventType.SDL_CONTROLLERDEVICEREMAPPED => dispatch(__instance, new(BmsControllerEventKind.Connected, (uint)__0.cdevice.which, __0.cdevice.timestamp * nanoseconds_per_millisecond), remapped: true),
                _ => true,
            };
        }
        catch (Exception exception)
        {
            capture.fail(exception);
            return true;
        }
    }

    private static uint? resolveSdl2Index(int index)
    {
        var id = Sdl2.SDL_JoystickGetDeviceInstanceID(index);
        return id < 0 ? null : (uint)id;
    }

    private static BmsControllerDevice[] snapshotSdl3(BmsControllerTrace? trace = null)
    {
        SDL_LockJoysticks();
        try
        {
            using var ids = SDL_GetJoysticks();
            if (ids == null)
                return [];

            var result = new BmsControllerDevice[ids.Count];
            for (var i = 0; i < result.Length; i++)
            {
                var id = ids[i];
                if (trace != null)
                    SDL_ClearError();
                var joystick = SDL_GetJoystickFromID(id);
                var lookupError = trace != null && joystick == null ? SDL_GetError() : null;
                result[i] = new BmsControllerDevice((uint)id, model(SDL_GetJoystickGUIDForID(id)),
                    Marshal.PtrToStringUTF8((nint)Unsafe_SDL_GetJoystickNameForID(id)),
                    joystick == null ? null : Marshal.PtrToStringUTF8((nint)Unsafe_SDL_GetJoystickSerial(joystick)),
                    Marshal.PtrToStringUTF8((nint)Unsafe_SDL_GetJoystickPathForID(id)),
                    joystick == null ? null : SDL_GetNumJoystickAxes(joystick), joystick == null ? null : SDL_GetNumJoystickButtons(joystick));
                if (trace != null)
                    logDevice(trace, result[i], SDL_GetJoystickVendorForID(id), SDL_GetJoystickProductForID(id),
                        joystick == null ? null : SDL_GetNumJoystickHats(joystick), lookupError);
            }

            return result;
        }
        finally
        {
            SDL_UnlockJoysticks();
        }
    }

    private static BmsControllerDevice[] snapshotSdl2(BmsControllerTrace? trace = null)
    {
        Sdl2.SDL_LockJoysticks();
        try
        {
            var count = Sdl2.SDL_NumJoysticks();
            var devices = new List<BmsControllerDevice>(Math.Max(0, count));
            for (var i = 0; i < count; i++)
            {
                var id = Sdl2.SDL_JoystickGetDeviceInstanceID(i);
                if (id < 0)
                    continue;

                if (trace != null)
                    Sdl2.SDL_ClearError();
                var joystick = Sdl2.SDL_JoystickFromInstanceID(id);
                var lookupError = trace != null && joystick == 0 ? Sdl2.SDL_GetError() : null;
                devices.Add(new BmsControllerDevice((uint)id, model(Sdl2.SDL_JoystickGetDeviceGUID(i)), Sdl2.SDL_JoystickNameForIndex(i),
                    joystick == 0 ? null : Sdl2.SDL_JoystickGetSerial(joystick), null,
                    joystick == 0 ? null : Sdl2.SDL_JoystickNumAxes(joystick), joystick == 0 ? null : Sdl2.SDL_JoystickNumButtons(joystick)));
                if (trace != null)
                    logDevice(trace, devices[^1], Sdl2.SDL_JoystickGetDeviceVendor(i), Sdl2.SDL_JoystickGetDeviceProduct(i),
                        joystick == 0 ? null : Sdl2.SDL_JoystickNumHats(joystick), lookupError);
            }

            return [.. devices];
        }
        finally
        {
            Sdl2.SDL_UnlockJoysticks();
        }
    }

    private static void logDevice(BmsControllerTrace trace, BmsControllerDevice device, ushort vendor, ushort product, int? hats, string? lookupError)
        => trace.Record($"device id={device.Id} name={device.Name} guid={device.Model} vid={vendor:X4} pid={product:X4} "
                        + $"handle={(hats.HasValue ? "open" : "missing")} axes={device.Axes} buttons={device.Buttons} hats={hats} lookupError={lookupError}");

    private static string model<T>(T guid) where T : unmanaged => Convert.ToHexString(new ReadOnlySpan<byte>(&guid, sizeof(T)));
}
