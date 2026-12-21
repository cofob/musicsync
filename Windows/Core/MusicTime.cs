using System.Globalization;

namespace MusicSync;

public static class MusicTime
{
    static int Whole(double seconds) => double.IsFinite(seconds) ? (int)Math.Clamp(seconds,0,1e9) : 0;

    public static string Clock(double seconds)
    {
        int value = Whole(seconds);
        int minutes = value/60%60;
        return value >= 3600 ? $"{value/3600}:{minutes:00}:{value%60:00}" : $"{minutes}:{value%60:00}";
    }

    public static string Spoken(double seconds)
    {
        int value = Whole(seconds);
        var parts = new List<string>(3);
        void Add(int count,string unit)
        {
            if (count > 0) parts.Add(count+" "+unit+(count == 1 ? "" : "s"));
        }
        Add(value/3600,"hour");
        Add(value/60%60,"minute");
        Add(value%60,"second");
        return parts.Count > 0 ? string.Join(", ",parts) : "0 seconds";
    }

    public static string Total(long seconds)
    {
        long minutes = Math.Max(0,seconds)/60 + (seconds%60 >= 30 ? 1 : 0);
        return minutes >= 60 ? $"{minutes/60:N0} hr {minutes%60} min" : $"{minutes:N0} min";
    }

    public static string Day(string? iso) =>
        iso is { Length: >= 10 } && DateOnly.TryParseExact(iso.AsSpan(0,10),"yyyy-MM-dd",
            CultureInfo.InvariantCulture,DateTimeStyles.None,out var date) ? date.ToShortDateString() : "";
}
