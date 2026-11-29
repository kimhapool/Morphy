using System.Text.Json.Serialization;
using System.Windows.Input;

namespace Morphy;

internal enum ShelfShortcut { CtrlW, CtrlAltW, Off }

internal readonly record struct ShelfBinding(uint Modifiers, uint Key)
{
    internal static readonly ShelfBinding Default = new(2, 0x57);
    internal static readonly ShelfBinding Alternate = new(3, 0x57);
    internal static readonly ShelfBinding Disabled = new(0, 0);

    [JsonIgnore]
    public bool IsDisabled => this == Disabled;
    [JsonIgnore]
    public bool IsValid => IsDisabled || Modifiers is > 0 and <= 7 && (Modifiers & 3) != 0 &&
        (Key is >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5a or >= 0x70 and <= 0x7a);

    [JsonIgnore]
    public string Label
    {
        get
        {
            if (IsDisabled) return "사용 안 함";
            var control = (Modifiers & 2) != 0 ? "Ctrl+" : "";
            var alt = (Modifiers & 1) != 0 ? "Alt+" : "";
            var shift = (Modifiers & 4) != 0 ? "Shift+" : "";
            var key = Key >= 0x70 ? $"F{Key - 0x6f}" : ((char)Key).ToString();
            return control + alt + shift + key;
        }
    }

    public static ShelfBinding FromKey(Key key, ModifierKeys modifiers) =>
        new((uint)modifiers, (uint)KeyInterop.VirtualKeyFromKey(key));
}
