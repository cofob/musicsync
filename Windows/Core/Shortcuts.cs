using System.Text.Json.Serialization;

namespace MusicSync;

public readonly record struct KeyChord(int Key,int Modifiers)
{
    public const int Alt = 1, Control = 2, Shift = 4;
    public static bool Modifier(int key) => key is 16 or 17 or 18 or 91 or 92 or >= 160 and <= 165;
    [JsonIgnore] public bool Valid =>
        Key is >= 8 and < 255 && !Modifier(Key) && Key != 123 && (Modifiers & ~7) == 0 &&
        ((Modifiers & (Alt|Control)) != 0 || Key is >= 112 and <= 135) &&
        !(Key == 115 && Modifiers == Alt) && !(Key == 9 && (Modifiers & Alt) != 0) &&
        !(Key == 46 && (Modifiers & (Alt|Control)) == (Alt|Control));
}

public static class Shortcuts
{
    public static readonly Dictionary<string,string> Titles = new()
    {
        ["play"] = "Play or pause",["next"] = "Next song",["previous"] = "Previous song",
        ["favorite"] = "Favorite current song",["louder"] = "Volume up",["quieter"] = "Volume down",["show"] = "Show or hide MusicSync"
    };

    public static Dictionary<string,KeyChord> Defaults() => new()
    {
        ["previous"] = new(0x25,3),["play"] = new(0x20,3),["next"] = new(0x27,3)
    };

    public static string? Assign(Dictionary<string,KeyChord> keys,string command,KeyChord? value)
    {
        if (!Titles.ContainsKey(command)) throw new ArgumentOutOfRangeException(nameof(command));
        if (value is not { } chord) { keys.Remove(command); return null; }
        if (!chord.Valid) throw new ArgumentException("Use Ctrl, Alt or a function key. F12 is reserved by Windows.");
        string? moved = keys.FirstOrDefault(pair => pair.Value == chord && pair.Key != command).Key;
        if (moved != null) keys.Remove(moved);
        keys[command] = chord;
        return moved;
    }
}
