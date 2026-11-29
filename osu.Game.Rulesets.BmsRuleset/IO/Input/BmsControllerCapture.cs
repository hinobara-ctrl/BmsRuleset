using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using HarmonyLib;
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
}

internal readonly record struct BmsControllerEvent(BmsControllerEventKind Kind, uint? DeviceId, ulong TimestampNanoseconds, byte Channel = 0, short Value = 0);

internal readonly record struct BmsControllerDevice(uint Id, string Model, string? Name, string? Serial, string? Path);

internal sealed unsafe class BmsControllerCapture : IDisposable
{
    private const string harmony_id = "osu.Game.Rulesets.BmsRuleset.ControllerCapture";
    private static readonly Lock sessionGate = new();
    private static BmsControllerCapture? active;
    private static bool unavailable;

    private readonly IWindow window;
    private readonly bool sdl3;
    private readonly MethodInfo target;
    private readonly Harmony harmony = new(harmony_id);
    private readonly Lock queueGate = new();
    private readonly Queue<BmsControllerEvent> events;
    private readonly int capacity;
    private bool stopped;
    private bool faulted;
    private readonly Func<int, uint?> resolveSdl2DeviceIndex;
    private long droppedEvents;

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
            if (active != null || unavailable)
                return null;

            BmsControllerCapture? capture = null;
            try
            {
                var framework = typeof(IWindow).Assembly;
                var sdl3 = framework.GetType("osu.Framework.Platform.SDL3.SDL3Window")?.IsInstanceOfType(window) == true;
                var backend = sdl3 ? "SDL3" : "SDL2";
                var windowType = framework.GetType($"osu.Framework.Platform.{backend}.{backend}Window");

                if (windowType?.IsInstanceOfType(window) != true)
                    return null;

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
                // SDL event watches run before queue insertion. Observe the same events the window actually dispatches.
                capture.harmony.Patch(target, prefix: new HarmonyMethod(typeof(BmsControllerCapture), sdl3 ? nameof(observeSdl3) : nameof(observeSdl2)));
                window.Exited += capture.Dispose;
                Volatile.Write(ref active, capture);
                return capture;
            }
            catch (Exception exception)
            {
                capture?.unpatch();
                BmsLogger.Error(exception, "Failed to start BMS controller capture.");
                return null;
            }
        }
    }

    internal bool TryRead(out BmsControllerEvent input)
    {
        lock (queueGate)
            return events.TryDequeue(out input);
    }

    internal BmsControllerDevice[] SnapshotDevices()
    {
        lock (sessionGate)
        {
            try
            {
                return ReferenceEquals(active, this) && !IsFaulted ? sdl3 ? snapshotSdl3() : snapshotSdl2() : [];
            }
            catch (Exception exception)
            {
                fail(exception);
                return [];
            }
        }
    }

    public void Dispose()
    {
        lock (sessionGate)
        {
            if (!ReferenceEquals(active, this))
                return;

            Volatile.Write(ref active, null);
            lock (queueGate)
                stopped = true;

            window.Exited -= Dispose;
            unpatch();
        }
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
            events.Clear();
        }

        BmsLogger.Error(exception, "BMS controller capture stopped after an input error.");
    }

    private void enqueue(BmsControllerEvent? input)
    {
        if (!input.HasValue)
            return;

        lock (queueGate)
        {
            if (stopped || faulted)
                return;

            if (events.Count < capacity)
                events.Enqueue(input.Value);
            else
                Interlocked.Increment(ref droppedEvents);
        }
    }

    private static void observeSdl3(object __instance, in SDL_Event __0)
    {
        var capture = Volatile.Read(ref active);
        if (capture == null || capture.IsFaulted || !ReferenceEquals(capture.window, __instance))
            return;

        try
        {
            // An SDL gamepad can publish both representations of one physical edge.
            capture.enqueue(__0.Type switch
            {
                SDL_EventType.SDL_EVENT_JOYSTICK_ADDED => new(BmsControllerEventKind.Connected, (uint)__0.jdevice.which, __0.jdevice.timestamp),
                SDL_EventType.SDL_EVENT_JOYSTICK_REMOVED => new(BmsControllerEventKind.Disconnected, (uint)__0.jdevice.which, __0.jdevice.timestamp),
                SDL_EventType.SDL_EVENT_JOYSTICK_BUTTON_DOWN or SDL_EventType.SDL_EVENT_JOYSTICK_BUTTON_UP
                    => new(BmsControllerEventKind.Button, (uint)__0.jbutton.which, __0.jbutton.timestamp, __0.jbutton.button, __0.jbutton.down ? (short)1 : (short)0),
                SDL_EventType.SDL_EVENT_JOYSTICK_AXIS_MOTION => new(BmsControllerEventKind.Axis, (uint)__0.jaxis.which, __0.jaxis.timestamp, __0.jaxis.axis, __0.jaxis.value),
                _ => null,
            });
        }
        catch (Exception exception)
        {
            capture.fail(exception);
        }
    }

    private static void observeSdl2(object __instance, in Sdl2.SDL_Event __0)
    {
        var capture = Volatile.Read(ref active);
        if (capture == null || capture.IsFaulted || !ReferenceEquals(capture.window, __instance))
            return;

        try
        {
            // SDL2 uses an index for additions and a connection ID everywhere else.
            capture.enqueue(__0.type switch
            {
                Sdl2.SDL_EventType.SDL_JOYDEVICEADDED => new(BmsControllerEventKind.Connected, capture.resolveSdl2DeviceIndex(__0.jdevice.which), __0.jdevice.timestamp * 1_000_000UL),
                Sdl2.SDL_EventType.SDL_JOYDEVICEREMOVED => new(BmsControllerEventKind.Disconnected, (uint)__0.jdevice.which, __0.jdevice.timestamp * 1_000_000UL),
                Sdl2.SDL_EventType.SDL_JOYBUTTONDOWN or Sdl2.SDL_EventType.SDL_JOYBUTTONUP
                    => new(BmsControllerEventKind.Button, (uint)__0.jbutton.which, __0.jbutton.timestamp * 1_000_000UL, __0.jbutton.button, __0.jbutton.state),
                Sdl2.SDL_EventType.SDL_JOYAXISMOTION => new(BmsControllerEventKind.Axis, (uint)__0.jaxis.which, __0.jaxis.timestamp * 1_000_000UL, __0.jaxis.axis, __0.jaxis.axisValue),
                _ => null,
            });
        }
        catch (Exception exception)
        {
            capture.fail(exception);
        }
    }

    private static uint? resolveSdl2Index(int index)
    {
        var id = Sdl2.SDL_JoystickGetDeviceInstanceID(index);
        return id < 0 ? null : (uint)id;
    }

    private static BmsControllerDevice[] snapshotSdl3()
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
                var joystick = SDL_GetJoystickFromID(id);
                result[i] = new BmsControllerDevice((uint)id, model(SDL_GetJoystickGUIDForID(id)),
                    Marshal.PtrToStringUTF8((nint)Unsafe_SDL_GetJoystickNameForID(id)),
                    joystick == null ? null : Marshal.PtrToStringUTF8((nint)Unsafe_SDL_GetJoystickSerial(joystick)),
                    Marshal.PtrToStringUTF8((nint)Unsafe_SDL_GetJoystickPathForID(id)));
            }

            return result;
        }
        finally
        {
            SDL_UnlockJoysticks();
        }
    }

    private static BmsControllerDevice[] snapshotSdl2()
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

                var joystick = Sdl2.SDL_JoystickFromInstanceID(id);
                devices.Add(new BmsControllerDevice((uint)id, model(Sdl2.SDL_JoystickGetDeviceGUID(i)), Sdl2.SDL_JoystickNameForIndex(i),
                    joystick == 0 ? null : Sdl2.SDL_JoystickGetSerial(joystick), null));
            }

            return [.. devices];
        }
        finally
        {
            Sdl2.SDL_UnlockJoysticks();
        }
    }

    private static string model<T>(T guid) where T : unmanaged => Convert.ToHexString(new ReadOnlySpan<byte>(&guid, sizeof(T)));
}
