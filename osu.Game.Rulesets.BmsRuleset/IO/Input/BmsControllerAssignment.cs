using System.Collections.Generic;
using System.Linq;
using osu.Framework.Input;
using osu.Framework.Input.Bindings;
using osu.Framework.Platform.SDL2;
using osu.Framework.Platform.SDL3;
using SDL;
using Sdl2 = SDL2.SDL;
using static SDL.SDL3;

namespace osu.Game.Rulesets.BmsRuleset.IO.Input;

internal sealed unsafe class BmsControllerAssignment(uint device, bool axis, byte? channel, bool requireNeutral)
{
    internal uint Device { get; } = device;
    private byte? selected = channel;
    private readonly Dictionary<byte, byte> mapped = [];
    private readonly HashSet<byte> previouslyHeld = [];

    internal bool Select(uint id, bool isAxis, byte index, bool gamepad, short value)
    {
        if (id != Device || isAxis != axis || (gamepad && !mapped.TryGetValue(index, out index)))
            return false;

        if (previouslyHeld.Contains(index))
        {
            if (!gamepad && value == 0)
                previouslyHeld.Remove(index);
            return false;
        }

        if (selected == null && value != 0)
            selected = index;
        return selected == index;
    }

    internal InputKey[] ConventionalKeys(byte raw, bool sdl3)
    {
        var outputs = mapped.Where(pair => pair.Value == raw).Select(pair => pair.Key).ToArray();
        if (!axis)
            return outputs.Length == 0 ? [KeyCombination.FromJoystickButton(JoystickButton.FirstButton + raw)]
                : outputs.Select(output => KeyCombination.FromJoystickButton(sdl3 ? ((SDL_GamepadButton)output).ToJoystickButton()
                    : ((Sdl2.SDL_GameControllerButton)output).ToJoystickButton())).ToArray();
        var axes = outputs.Length == 0 ? [(int)JoystickAxisSource.Axis1 + raw] : outputs.Select(output => sdl3
            ? (int)((SDL_GamepadAxis)output).ToJoystickAxisSource() : (int)((Sdl2.SDL_GameControllerAxis)output).ToJoystickAxisSource()).ToArray();
        return axes.SelectMany(index => new[]
        {
            KeyCombination.FromJoystickButton(JoystickButton.FirstAxisNegative + index),
            KeyCombination.FromJoystickButton(JoystickButton.FirstAxisPositive + index),
        }).ToArray();
    }

    internal static BmsControllerAssignment? Create(bool sdl3, uint id, bool axis, byte? channel, bool requireNeutral)
    {
        if (axis && channel == null)
            return null;

        var assignment = new BmsControllerAssignment(id, axis, channel, requireNeutral);
        return (sdl3 ? assignment.loadSdl3(axis, channel) : assignment.loadSdl2(axis, channel)) ? assignment : null;
    }

    private bool loadSdl3(bool isAxis, byte? channel)
    {
        var id = (SDL_JoystickID)Device;
        var joystick = SDL_GetJoystickFromID(id);
        if (joystick == null || !SDL_JoystickConnected(joystick))
            return false;
        if (isAxis)
        {
            if (channel is not { } index || index >= SDL_GetNumJoystickAxes(joystick) || requireNeutral && SDL_GetJoystickAxis(joystick, index) != 0)
                return false;
        }
        else
        {
            for (var i = 0; i < SDL_GetNumJoystickButtons(joystick) && i <= byte.MaxValue; i++)
                if (SDL_GetJoystickButton(joystick, i)) previouslyHeld.Add((byte)i);
        }

        if (!SDL_IsGamepad(id))
            return true;
        var gamepad = SDL_GetGamepadFromID(id);
        if (gamepad == null)
            return false;
        using var bindings = SDL_GetGamepadBindings(gamepad);
        if (bindings == null)
            return false;

        var inputType = isAxis ? SDL_GamepadBindingType.SDL_GAMEPAD_BINDTYPE_AXIS : SDL_GamepadBindingType.SDL_GAMEPAD_BINDTYPE_BUTTON;
        for (var i = 0; i < bindings.Count; i++)
        {
            var binding = bindings[i];
            if (binding.input_type != inputType)
                continue;
            var raw = isAxis ? binding.input.axis.axis : binding.input.button;
            if (channel != null && channel != raw)
                continue;
            if (binding.output_type != inputType)
                return false;
            var output = isAxis ? (int)binding.output.axis.axis : (int)binding.output.button;
            if (isAxis && requireNeutral && SDL_GetGamepadAxis(gamepad, binding.output.axis.axis) != 0)
                return false;
            if (!addMapping(output, raw))
                return false;
        }

        // A shared output can also be driven by a different raw control. Its SDL event cannot identify that control.
        for (var i = 0; i < bindings.Count; i++)
        {
            var binding = bindings[i];
            if (binding.output_type != inputType)
                continue;
            var output = isAxis ? (byte)binding.output.axis.axis : (byte)binding.output.button;
            var raw = isAxis ? binding.input.axis.axis : binding.input.button;
            if (mapped.TryGetValue(output, out var chosen) && (binding.input_type != inputType || raw != chosen))
                return false;
        }

        return true;
    }

    private bool loadSdl2(bool isAxis, byte? channel)
    {
        var joystick = Sdl2.SDL_JoystickFromInstanceID((int)Device);
        if (joystick == 0 || Sdl2.SDL_JoystickGetAttached(joystick) != Sdl2.SDL_bool.SDL_TRUE)
            return false;
        if (isAxis)
        {
            if (channel is not { } index || index >= Sdl2.SDL_JoystickNumAxes(joystick) || requireNeutral && Sdl2.SDL_JoystickGetAxis(joystick, index) != 0)
                return false;
        }
        else
        {
            for (var i = 0; i < Sdl2.SDL_JoystickNumButtons(joystick) && i <= byte.MaxValue; i++)
                if (Sdl2.SDL_JoystickGetButton(joystick, i) != 0) previouslyHeld.Add((byte)i);
        }

        var gamepad = Sdl2.SDL_GameControllerFromInstanceID((int)Device);
        if (gamepad == 0)
            return true;

        var type = isAxis ? Sdl2.SDL_GameControllerBindType.SDL_CONTROLLER_BINDTYPE_AXIS : Sdl2.SDL_GameControllerBindType.SDL_CONTROLLER_BINDTYPE_BUTTON;
        for (var i = 0; i < (int)Sdl2.SDL_GameControllerButton.SDL_CONTROLLER_BUTTON_MAX; i++)
        {
            var binding = Sdl2.SDL_GameControllerGetBindForButton(gamepad, (Sdl2.SDL_GameControllerButton)i);
            if (binding.bindType == type && (channel == null || channel == binding.value.button)
                && (isAxis || !addMapping(i, binding.value.button)))
                return false;
        }
        for (var i = 0; i < (int)Sdl2.SDL_GameControllerAxis.SDL_CONTROLLER_AXIS_MAX; i++)
        {
            var binding = Sdl2.SDL_GameControllerGetBindForAxis(gamepad, (Sdl2.SDL_GameControllerAxis)i);
            if (binding.bindType == type && (channel == null || channel == binding.value.axis)
                && (!isAxis || requireNeutral && Sdl2.SDL_GameControllerGetAxis(gamepad, (Sdl2.SDL_GameControllerAxis)i) != 0 || !addMapping(i, binding.value.axis)))
                return false;
        }

        return true;
    }

    private bool addMapping(int output, int raw) =>
        output is >= 0 and <= byte.MaxValue && raw is >= 0 and <= byte.MaxValue
        && (mapped.TryAdd((byte)output, (byte)raw) || mapped[(byte)output] == raw);
}
