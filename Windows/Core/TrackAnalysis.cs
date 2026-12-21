using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MusicSync;

public record Mood(double Arousal,double Valence,double Tension)
{
    [JsonIgnore]
    public bool Valid => Arousal is >= 0 and <= 1 && Valence is >= 0 and <= 1 && Tension is >= 0 and <= 1;
}

// Mirrors Swift SongAnalysis. The sample rate and maximum duration also
// match the Apple PCM reader. The song cache is local to each server.
public record TrackAnalysis(double Duration,double SoundStart,double SoundEnd,double IntroEnd,double OutroStart,
    double Bpm,double Downbeat,double BeatStrength,double[] Sections,Mood? Mood,Mood[] PartMoods)
{
    public const int Rate = 11025, MaxSeconds = 1200;
    public const int Version = 3;
    [DllImport("MusicSyncCore", EntryPoint="ms_analysis_v1", CallingConvention=CallingConvention.Cdecl)]
    static extern nint AnalyzeMono(float[] samples,int count);
    [DllImport("MusicSyncCore", EntryPoint="ms_free_v1", CallingConvention=CallingConvention.Cdecl)]
    static extern void Free(nint pointer);
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [JsonIgnore]
    public bool Valid => Duration is > 0 and <= MaxSeconds && SoundStart >= 0 && SoundEnd >= SoundStart &&
        SoundEnd <= Duration+1 && Bpm is >= 70 and <= 180 && BeatStrength is >= 0 and <= 1 &&
        Sections is { Length: <= 16 } && Sections.SequenceEqual(Sections.Order()) &&
        Sections.All(t => t >= 0 && t <= Duration) && PartMoods != null &&
        (Mood == null ? PartMoods.Length == 0 : Mood.Valid && PartMoods.Length == Sections.Length+1 &&
            PartMoods.All(m => m?.Valid == true));

    [JsonIgnore]
    public double[] Mixing => [Duration,SoundStart,SoundEnd,IntroEnd,OutroStart,Bpm,Downbeat,BeatStrength];

    public int Part(double time) => Array.FindLastIndex(Sections,start => start <= time)+1;
    public double[]? Target(double time)
    {
        if (Mood == null) return null;
        var part = PartMoods[Part(time)];
        return [part.Arousal,part.Valence,part.Tension,Mood.Arousal,Mood.Valence,Mood.Tension];
    }

    public static TrackAnalysis? FromMono(float[] mono)
    {
        if (mono.Length == 0 || mono.Length > Rate*MaxSeconds) return null;
        var pointer = AnalyzeMono(mono,mono.Length);
        if (pointer == 0) return null;
        try
        {
            var analysis = JsonSerializer.Deserialize<TrackAnalysis>(Marshal.PtrToStringUTF8(pointer)!,Json);
            return analysis?.Valid == true ? analysis : null;
        }
        finally { Free(pointer); }
    }

    public static async Task<TrackAnalysis?> FromFile(string path,CancellationToken cancel)
    {
        var mono = await Deck.ReadAudio(path,1,Rate,MaxSeconds*Rate*sizeof(float),cancel).ConfigureAwait(false);
        cancel.ThrowIfCancellationRequested();
        return FromMono(mono);
    }

    public static TrackAnalysis? Read(string path)
    {
        try
        {
            if (new FileInfo(path) is not { Exists:true, Length: <= 16384 }) return null;
            var result = JsonSerializer.Deserialize<TrackAnalysis>(File.ReadAllText(path),Json);
            return result?.Valid == true ? result : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
}
