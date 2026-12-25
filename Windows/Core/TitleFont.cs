namespace MusicSync;

/// How lyrics or announcements look. The default leaves every visualizer its own font.
public sealed record TitleFont(string Family = "",int Size = 100,TitleLook Look = TitleLook.Standard)
{
    public static readonly int[] Sizes = [50,60,70,80,90,100,115,130,150,175,200];
    public static readonly string[] Looks = ["Default","Regular","Bold","Italic","Bold italic"];
    public bool Custom => this != Standard;
    public static readonly TitleFont Standard = new();
    /// Without a chosen look, MilkDrop is italic and the other visualizers are bold.
    public bool Italic(bool milkdrop) => Look is TitleLook.Italic or TitleLook.BoldItalic || Look == TitleLook.Standard && milkdrop;
    public bool Bold(bool milkdrop) => Look is TitleLook.Bold or TitleLook.BoldItalic || Look == TitleLook.Standard && !milkdrop;

    public static TitleFont Normalize(TitleFont? font) => font == null ? Standard : new(
        font.Family is { Length: <= 100 } family ? family : "",Sizes.Contains(font.Size) ? font.Size : 100,
        Enum.IsDefined(font.Look) ? font.Look : TitleLook.Standard);
}

public enum TitleLook { Standard, Regular, Bold, Italic, BoldItalic }
