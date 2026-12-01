using System.Text.Json;

namespace DeskBridge.Agent.Core.Input;

/// <summary>
/// Turns a <c>client:input</c> payload into an <see cref="InputCommand"/>. Mouse field names and coordinate
/// conventions follow the controller's <c>RemoteInputEvent</c>; keyboard input is the three messages of the
/// keyboard spec (<c>docs/specs/keyboard-input.md</c>): key event, text input and chord.
/// </summary>
/// <remarks>
/// Never throws. Returns null for unsupported event types, malformed payloads, values of the wrong type, and
/// unknown key codes or key names (the caller logs those once through <see cref="IgnoredInputLog"/>).
/// </remarks>
public static class InputParser
{
    public static InputCommand? Parse(JsonElement payload)
    {
        if (payload.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        if (!payload.TryGetProperty("type", out JsonElement typeElement) ||
            typeElement.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return typeElement.GetString() switch
        {
            "mousemove" => ParseMouseMove(payload),
            "click" => ParseClick(payload),
            "mousedown" => ParseButtonState(payload, isDown: true),
            "mouseup" => ParseButtonState(payload, isDown: false),
            "scroll" => ParseScroll(payload),
            "text" => ParseText(payload),
            "key" => ParseKeyEvent(payload),
            "chord" => ParseChord(payload),
            "monitor" => ParseMonitor(payload),
            _ => null,
        };
    }

    private static InputCommand? ParseMouseMove(JsonElement obj)
    {
        if (IsTrue(obj, "relative"))
        {
            if (!TryRequiredNumber(obj, "dx", out double dx) || !TryRequiredNumber(obj, "dy", out double dy))
            {
                return null;
            }
            if (!TryToInt(dx, out int rx) || !TryToInt(dy, out int ry))
            {
                return null;
            }
            return new MouseMoveRelative(rx, ry);
        }

        if (!TryRequiredNumber(obj, "x", out double x) || !TryRequiredNumber(obj, "y", out double y))
        {
            return null;
        }
        return new MouseMoveAbsolute(x, y);
    }

    private static InputCommand? ParseMonitor(JsonElement obj)
    {
        if (!obj.TryGetProperty("index", out JsonElement element) ||
            element.ValueKind != JsonValueKind.Number ||
            !element.TryGetInt32(out int index) || index < 0)
        {
            return null;
        }
        return new SelectMonitor(index);
    }

    private static InputCommand? ParseClick(JsonElement obj)
    {
        if (!TryOptionalString(obj, "button", out string? buttonName))
        {
            return null;
        }
        // Missing button means left, as in the PowerShell agent. "middle" is accepted because the
        // TypeScript RemoteInputEvent type allows it, even though the PowerShell agent sends left.
        MouseButton? button = buttonName switch
        {
            null => MouseButton.Left,
            "left" => MouseButton.Left,
            "right" => MouseButton.Right,
            "middle" => MouseButton.Middle,
            _ => null,
        };
        if (button is null)
        {
            return null;
        }

        // The PowerShell agent moves only when both x and y are present, and clicks either way.
        if (!TryOptionalNumber(obj, "x", out double? x) || !TryOptionalNumber(obj, "y", out double? y))
        {
            return null;
        }
        MouseMoveAbsolute? moveTo = x is { } px && y is { } py ? new MouseMoveAbsolute(px, py) : null;

        return new MouseClick(button.Value, IsTrue(obj, "double"), moveTo);
    }

    private static InputCommand? ParseButtonState(JsonElement obj, bool isDown)
    {
        if (!TryOptionalString(obj, "button", out string? buttonName))
        {
            return null;
        }
        // Mirrors the TypeScript RemoteInputEvent type, which allows only left and right here.
        MouseButton? button = buttonName switch
        {
            "left" => MouseButton.Left,
            "right" => MouseButton.Right,
            _ => null,
        };
        return button is { } b ? new MouseButtonState(b, isDown) : null;
    }

    private static InputCommand? ParseScroll(JsonElement obj)
    {
        if (!TryOptionalNumber(obj, "deltaX", out double? dx) || !TryOptionalNumber(obj, "deltaY", out double? dy))
        {
            return null;
        }
        if (dx is null && dy is null)
        {
            return null;
        }
        return new Scroll(dx ?? 0, dy ?? 0);
    }

    private static InputCommand? ParseText(JsonElement obj)
    {
        if (!TryRequiredString(obj, "text", out string? text))
        {
            return null;
        }
        return new TypeText(text);
    }

    /// <summary><c>{ type: 'key', code, down }</c>: both fields required, <c>down</c> a boolean.</summary>
    private static InputCommand? ParseKeyEvent(JsonElement obj)
    {
        if (!TryRequiredString(obj, "code", out string code) || !KeyCodes.TryGet(code, out PhysicalKey key))
        {
            return null;
        }
        if (!obj.TryGetProperty("down", out JsonElement down) ||
            down.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            return null;
        }
        return new KeyEvent(code, key, down.ValueKind == JsonValueKind.True);
    }

    /// <summary>
    /// <c>{ type: 'chord', modifiers, key }</c>. <c>key</c> is a named key (<see cref="NamedKeys"/>) or one
    /// character; <c>modifiers</c> may be missing, null or empty. Win+L and Ctrl+Shift+Esc become their special
    /// commands, as they do from key events.
    /// </summary>
    private static InputCommand? ParseChord(JsonElement obj)
    {
        if (!TryRequiredString(obj, "key", out string keyName) || !TryParseModifiers(obj, out Modifiers modifiers))
        {
            return null;
        }
        ChordKey? key = ChordKeyFromName(keyName);
        if (key is not { } k)
        {
            return null;
        }
        if (modifiers.HasFlag(Modifiers.Win) && k.IsCharacter && k.Character is 'l' or 'L')
        {
            return new LockWorkstation();
        }
        if (k.VirtualKey == NamedKeys.VkEscape && modifiers.HasFlag(Modifiers.Ctrl | Modifiers.Shift))
        {
            return new OpenTaskManager();
        }
        return new Chord(modifiers, k);
    }

    private static ChordKey? ChordKeyFromName(string name)
    {
        if (name.Length == 1)
        {
            char c = name[0];
            return c switch
            {
                ' ' => ChordKey.Named(NamedKeys.VkSpace),
                '\n' or '\r' => ChordKey.Named(NamedKeys.VkReturn),
                '\t' => ChordKey.Named(NamedKeys.VkTab),
                // A lone surrogate half or another control character has no key.
                _ when char.IsSurrogate(c) || char.IsControl(c) => null,
                _ => ChordKey.ForCharacter(c),
            };
        }
        return NamedKeys.TryGetVirtualKey(name, out ushort vk) ? ChordKey.Named(vk) : null;
    }

    private static Modifiers ModifierFromName(string name) => name.ToLowerInvariant() switch
    {
        "ctrl" or "control" => Modifiers.Ctrl,
        "alt" => Modifiers.Alt,
        "shift" => Modifiers.Shift,
        "win" or "meta" or "cmd" => Modifiers.Win,
        _ => Modifiers.None,
    };

    private static bool TryParseModifiers(JsonElement obj, out Modifiers modifiers)
    {
        modifiers = Modifiers.None;
        if (!obj.TryGetProperty("modifiers", out JsonElement list) || list.ValueKind == JsonValueKind.Null)
        {
            return true;
        }
        if (list.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (JsonElement item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                return false;
            }
            Modifiers flag = ModifierFromName(item.GetString()!);
            if (flag == Modifiers.None)
            {
                return false;
            }
            modifiers |= flag;
        }
        return true;
    }

    private static bool IsTrue(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.True;

    /// <summary>Missing or null yields null with success. A present value of the wrong type fails.</summary>
    private static bool TryOptionalNumber(JsonElement obj, string name, out double? value)
    {
        value = null;
        if (!obj.TryGetProperty(name, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetDouble(out double number) || !double.IsFinite(number))
        {
            return false;
        }
        value = number;
        return true;
    }

    private static bool TryRequiredNumber(JsonElement obj, string name, out double value)
    {
        value = 0;
        if (!TryOptionalNumber(obj, name, out double? number) || number is not { } n)
        {
            return false;
        }
        value = n;
        return true;
    }

    private static bool TryOptionalString(JsonElement obj, string name, out string? value)
    {
        value = null;
        if (!obj.TryGetProperty(name, out JsonElement element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }
        if (element.ValueKind != JsonValueKind.String)
        {
            return false;
        }
        value = element.GetString();
        return value is not null;
    }

    private static bool TryRequiredString(JsonElement obj, string name, out string value)
    {
        value = string.Empty;
        if (!TryOptionalString(obj, name, out string? s) || s is null)
        {
            return false;
        }
        value = s;
        return true;
    }

    private static bool TryToInt(double value, out int result)
    {
        double rounded = Math.Round(value);
        if (rounded < int.MinValue || rounded > int.MaxValue)
        {
            result = 0;
            return false;
        }
        result = (int)rounded;
        return true;
    }
}
