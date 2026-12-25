using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace MusicSync;

// Asset: the preset whose shaders the projector has ready, as this computer loaded it. Id names it in the frames.
// Steps: the most effect steps that the projector draws for one picture.
public sealed record SceneTarget(PresetAsset? Asset,ulong Id,int Width,int Height,int Fps,bool Live,int Steps = 4);

// Computes the frames of a preset: audio analysis, preset code, meshes, shapes and waves. The projector only draws them.
public sealed class ProjectorScene : IDisposable
{
    public const int Largest = 393216;
    const int Second = 2_500_000; // 20 Mbit/s

    [DllImport("MilkDropCore",CallingConvention=CallingConvention.Cdecl)]
    static extern IntPtr md_scene_create(uint seed);
    [DllImport("MilkDropCore",CallingConvention=CallingConvention.Cdecl)]
    static extern void md_scene_destroy(IntPtr scene);
    [DllImport("MilkDropCore",CallingConvention=CallingConvention.Cdecl)]
    static extern int md_scene_show(IntPtr scene,byte[] preset,int length,ulong id,double blend);
    [DllImport("MilkDropCore",CallingConvention=CallingConvention.Cdecl)]
    static extern void md_scene_title(IntPtr scene,uint caption,double seconds);
    [DllImport("MilkDropCore",CallingConvention=CallingConvention.Cdecl)]
    static extern int md_scene_render(IntPtr scene,float[] stereo,int width,int height,double rate,double now,double effect,int drawn,byte[] output,int capacity);

    [DllImport("MilkDropCore",CallingConvention=CallingConvention.Cdecl)]
    static extern int md_scene_version();
    // The projector must name the same one. 0: this computer cannot compute frames.
    public static int Version { get; } = ReadVersion();
    static int ReadVersion()
    {
        try { return md_scene_version(); }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { return 0; }
    }

    readonly CancellationTokenSource stop = new();
    readonly Projector receiver;
    readonly Func<float[],long,long> audio;
    readonly Thread worker;
    volatile PresetAsset? blocked;
    // The projector computes this preset: it failed here or draws too much for the network.
    public bool Blocks(PresetAsset? asset) => asset != null && blocked == asset;
    public bool Failed { get; private set; }

    // audio fills 2048 stereo frames that end at a time of Projector.Clock and returns the time they really end at,
    // or 0 when only the present is known.
    public ProjectorScene(Projector receiver,Func<float[],long,long> audio)
    {
        this.receiver = receiver;
        this.audio = audio;
        worker = new Thread(Run) { IsBackground = true, Name = "MusicSync projector scene" };
        worker.Start();
    }
    public void Dispose() => stop.Cancel();

    // FNV-1a, by which a frame names the caption it needs.
    public static uint Name(string caption)
    {
        uint hash = 2166136261;
        foreach (byte b in Encoding.UTF8.GetBytes(caption)) hash = (hash ^ b)*16777619;
        return hash;
    }

    void Run()
    {
        IntPtr scene = IntPtr.Zero;
        var cancel = stop.Token;
        try
        {
            scene = md_scene_create(0);
            var output = new byte[Largest];
            var samples = new float[4096];
            PresetAsset? shown = null;
            string caption = "";
            int line = -1;
            double next = 0, window = 0;
            long last = 0;
            int bytes = 0;
            // This preset needs more network than there is for all its steps.
            bool single = false;
            while (!cancel.IsCancellationRequested)
            {
                var state = receiver.State;
                if (receiver.Scene is not { Asset: {} asset } target || state.Scene == 0 || state.Mode != "milkdrop" || Blocks(asset))
                {
                    if (Blocks(receiver.Scene?.Asset)) shown = null;
                    if (cancel.WaitHandle.WaitOne(20)) break;
                    continue;
                }
                // Less than the lead, so that the mixer already has all the sound of the frame.
                long horizon = Projector.Clock + receiver.LeadMs - 60;
                double step = receiver.FrameMs(Math.Min(target.Fps,state.Effect));
                if (next < horizon-200 || next > horizon+500) next = horizon;
                if (next > horizon)
                {
                    if (cancel.WaitHandle.WaitOne(Math.Max(1,(int)(next-horizon)))) break;
                    continue;
                }
                long at = (long)Math.Round(next);
                next += step;
                if (state.Playing) { long known = audio(samples,at); if (known != 0 && Math.Abs(known-at) > 20) at = known; }
                else Array.Clear(samples);
                if (at <= last && last-at < 1000) continue;
                if (shown != asset)
                {
                    int length = BinaryPrimitives.ReadInt32BigEndian(asset.Bytes);
                    // The projector has the last preset only if it has drawn these frames until now.
                    bool blend = shown != null && target.Live && at-last < 500;
                    if (md_scene_show(scene,asset.Bytes[4..(4+length)],length,target.Id,blend ? state.Blend : 0) == 0) { blocked = asset; continue; }
                    shown = asset;
                    single = false;
                }
                if (state.Caption != caption || state.Line != line)
                {
                    (caption,line) = (state.Caption,state.Line);
                    md_scene_title(scene,caption == "" ? 0 : Name(caption),caption == "" ? 0 : state.CaptionSeconds);
                }
                int size = md_scene_render(scene,samples,target.Width,target.Height,Deck.Hz,at/1000d,state.Effect,single ? 1 : target.Steps,output,output.Length);
                if (at-window is < 0 or >= 1000) { window = at; bytes = 0; }
                if (size > 0 && (bytes += size) > Second && !single) { single = true; window = at; bytes = size; }
                if (size <= 0 || bytes > Second) { blocked = asset; continue; }
                last = at;
                receiver.SceneFrame(output[..size],at);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { Failed = true; }
        finally { if (scene != IntPtr.Zero) md_scene_destroy(scene); }
    }
}
