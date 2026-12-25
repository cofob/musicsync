using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace MusicSync;

/// The work of one effect step, measured on this computer before the projector sees the preset.
/// Pixel: shader work for each pixel of the canvas, in arithmetic operations. Fetches: texture reads for each pixel.
/// Fill: how many times shapes cover the canvas. Lines: the pixels of all lines at 426 px, in canvases. A larger canvas
/// has longer lines, but not wider ones.
/// Processor: milliseconds of this computer for the sound, the preset code and the meshes. Bytes: a computed step on the network.
public sealed record PresetCost(double Pixel,double Fetches,int Blur,double Fill,double Lines,double Processor,double Bytes)
{
    // MDFrame and MDDraw of MilkDropABI.h.
    [StructLayout(LayoutKind.Sequential)]
    struct Output { public IntPtr User, Mesh, Blur, Geometry, Title, Vectors, Step; }
    [StructLayout(LayoutKind.Sequential)]
    struct Draw { public int Primitive, First, Count, Additive, Sampling; public float OffsetX, OffsetY, PointSize; }
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    unsafe delegate void Geometry(IntPtr user,float* vertices,int count,uint* indices,int indexCount,Draw* draws,int drawCount);
    [DllImport("MilkDropCore",CallingConvention=CallingConvention.Cdecl)]
    static extern int md_scene_draw(byte[] packet,int length,int width,int height,ref Output output);
    [DllImport("MilkDropCore",CallingConvention=CallingConvention.Cdecl)]
    static extern IntPtr md_scene_create(uint seed);
    [DllImport("MilkDropCore",CallingConvention=CallingConvention.Cdecl)]
    static extern void md_scene_destroy(IntPtr scene);
    [DllImport("MilkDropCore",CallingConvention=CallingConvention.Cdecl)]
    static extern int md_scene_show(IntPtr scene,byte[] preset,int length,ulong id,double blend);
    [DllImport("MilkDropCore",CallingConvention=CallingConvention.Cdecl)]
    static extern int md_scene_render(IntPtr scene,float[] stereo,int width,int height,double rate,double now,double effect,int drawn,byte[] output,int capacity);

    /// Null if this computer cannot run the preset. Takes some ten milliseconds.
    public static PresetCost? Measure(PresetAsset asset)
    {
        try
        {
            if (GlesPreset.Translate(asset) is not var (stages,_)) return null;
            var warp = Shader(stages[0]);
            var comp = Shader(stages[1]);
            int blur = 0;
            for (int level = 1; level <= 3; level++)
                if (stages.Any(s => s.Contains($"md_tex{level}_",StringComparison.Ordinal))) blur = level;
            if (Simulate(asset) is not var (time,bytes,fill,lines)) return null;
            return new(warp.Work+comp.Work,warp.Fetches+comp.Fetches,blur,fill,lines,time,bytes);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { return null; }
    }

    const int Lists = 1, Strips = 2, Triangles = 3, Fans = 4, Stride = 8; // Floats of one vertex: position, texture and color.
    const int Width = 426, Height = 240;

    static unsafe (double Time,double Bytes,double Fill,double Lines)? Simulate(PresetAsset asset)
    {
        double fill = 0, lines = 0;
        // Positions run from -1 to 1. Parts outside the canvas cost nothing.
        Geometry geometry = (_,vertices,count,indices,indexCount,draws,drawCount) =>
        {
            for (int d = 0; d < drawCount; d++)
            {
                var draw = draws[d];
                // The corners of fans are shared, so First and Count are indices there.
                bool shared = draw.Primitive == Fans;
                if (draw.First < 0 || draw.Count < 0 || draw.First+draw.Count > (shared ? indexCount : count)) continue;
                int size = draw.Primitive is Triangles or Fans ? 3 : draw.Primitive is Lists or Strips ? 2 : int.MaxValue;
                for (int i = draw.First; size <= draw.First+draw.Count-i; i += draw.Primitive == Strips ? 1 : size)
                {
                    long At(int n) => (shared ? indices[i+n] : i+n)*(long)Stride;
                    float X(int n) => Math.Clamp(vertices[At(n)],-1,1);
                    float Y(int n) => Math.Clamp(vertices[At(n)+1],-1,1);
                    if (size == 2)
                    {
                        double x = (X(1)-X(0))*Width/2, y = (Y(1)-Y(0))*Height/2, length = Math.Sqrt(x*x+y*y);
                        if (double.IsFinite(length)) lines += length/(Width*Height);
                        continue;
                    }
                    double area = Math.Abs((X(1)-X(0))*(Y(2)-Y(0))-(X(2)-X(0))*(Y(1)-Y(0)))/8;
                    if (double.IsFinite(area)) fill += area;
                }
            }
        };
        var callbacks = new Output { Geometry = Marshal.GetFunctionPointerForDelegate(geometry) };
        var scene = md_scene_create(1);
        if (scene == IntPtr.Zero) return null;
        try
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(asset.Bytes);
            if (md_scene_show(scene,asset.Bytes[4..(4+length)],length,1,0) == 0) return null;
            const int frames = 48, skipped = 16;
            var random = new Random(1);
            var output = new byte[ProjectorScene.Largest];
            var stereo = new float[4096];
            var times = new List<double>();
            double bytes = 0;
            for (int i = 0; i < frames; i++)
            {
                // Noise with two beats per second, so that waves and beats take their usual time.
                float level = i%15 < 4 ? .7f : .15f;
                for (int n = 0; n < stereo.Length; n++) stereo[n] = (random.NextSingle()*2-1)*level;
                long start = Stopwatch.GetTimestamp();
                int size = md_scene_render(scene,stereo,Width,Height,44100,10+i/30d,30,1,output,output.Length);
                if (size < 0) return null;
                if (i < skipped) continue;
                times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                bytes += size;
                if (size > 0) md_scene_draw(output,size,Width,Height,ref callbacks);
            }
            times.Sort();
            return (times[times.Count/2],bytes/times.Count,fill/times.Count,lines/times.Count);
        }
        finally { md_scene_destroy(scene); GC.KeepAlive(geometry); }
    }

    // Shader text

    static readonly Regex Comments = new(@"//[^\n]*|/\*.*?\*/",RegexOptions.Singleline | RegexOptions.NonBacktracking);
    static readonly Regex Token = new(@"[A-Za-z_]\w*|\d+\.?\d*(?:[eE][+-]?\d+)?|\.\d+(?:[eE][+-]?\d+)?|[-+*/<>=!]=|\+\+|--|&&|\|\||\S",RegexOptions.NonBacktracking);

    /// Work and texture reads of one call of main(). Loops count with their bounds, and calls with the work of the function.
    public static (double Work,double Fetches) Shader(string source)
    {
        // Macros are only names and constants here, so that the text without those lines keeps the structure.
        var lines = Comments.Replace(source," ").Split('\n').Where(l => !l.TrimStart().StartsWith('#'));
        var tokens = Token.Matches(string.Join('\n',lines)).Select(m => m.Value).ToArray();
        var bodies = new Dictionary<string,(int From,int To)>();
        for (int i = 0, depth = 0; i < tokens.Length; i++)
        {
            if (tokens[i] == "{") depth++;
            else if (tokens[i] == "}") depth--;
            else if (depth == 0 && tokens[i] == "(" && i > 0 && char.IsLetter(tokens[i-1][0]))
            {
                int close = Close(tokens,i);
                if (close+1 < tokens.Length && tokens[close+1] == "{") bodies[tokens[i-1]] = (close+1,Close(tokens,close+1));
                i = close;
            }
        }
        var known = new Dictionary<string,(double,double)>();
        (double Work,double Fetches) Function(string name)
        {
            if (known.TryGetValue(name,out var result)) return result;
            known[name] = (0,0); // GLSL has no recursion.
            return known[name] = Block(bodies[name].From,bodies[name].To);
        }
        (double Work,double Fetches) Block(int from,int to)
        {
            double work = 0, fetches = 0;
            for (int i = from; i < to; i++)
            {
                string t = tokens[i];
                if (t is "for" or "while" && i+1 < to && tokens[i+1] == "(")
                {
                    int close = Close(tokens,i+1), end = Statement(tokens,close+1);
                    if (end < 0 || end > to) end = to;
                    var inner = Block(close+1,end);
                    double times = Turns(tokens,i+1,close);
                    work += times*(inner.Work+2);
                    fetches += times*inner.Fetches;
                    i = end;
                }
                else if (t is "texture" or "textureLod") { fetches++; work++; }
                else if (i+1 < to && tokens[i+1] == "(" && bodies.ContainsKey(t))
                {
                    var call = Function(t);
                    work += call.Work+1;
                    fetches += call.Fetches;
                }
                else work += t switch {
                    "+" or "-" or "*" or "+=" or "-=" or "*=" or "?" or "<" or ">" or "<=" or ">=" or "==" => 1,
                    "/" or "/=" or "sqrt" or "inversesqrt" or "mod" or "fract" or "floor" or "clamp" or "mix" or "dot" or "smoothstep" => 2,
                    "length" or "normalize" or "distance" or "exp" or "exp2" or "log" or "log2" or "reflect" => 4,
                    "sin" or "cos" or "pow" => 6,
                    "tan" or "atan" or "asin" or "acos" or "tanh" => 10,
                    _ => 0
                };
            }
            return (work,fetches);
        }
        return bodies.ContainsKey("main") ? Function("main") : (0,0);
    }

    // The last token of the statement that starts here.
    static int Statement(string[] tokens,int from)
    {
        if (from >= tokens.Length) return -1;
        if (tokens[from] == "{") return Close(tokens,from);
        return tokens[from] is "for" or "while" or "if" && from+1 < tokens.Length && tokens[from+1] == "("
            ? Statement(tokens,Close(tokens,from+1)+1) : Array.IndexOf(tokens,";",from);
    }

    static int Close(string[] tokens,int open)
    {
        for (int i = open, depth = 0; i < tokens.Length; i++)
        {
            if (tokens[i] is "(" or "{") depth++;
            else if (tokens[i] is ")" or "}" && --depth == 0) return i;
        }
        return tokens.Length-1;
    }

    // for (int i = 0; i < 12; i += 2) runs 6 times. Other loops get a guess.
    static double Turns(string[] tokens,int open,int close)
    {
        const double unknown = 8;
        double Number(int i) => i > open && i < close && double.TryParse(tokens[i],System.Globalization.CultureInfo.InvariantCulture,out double v) ? v : double.NaN;
        int first = Array.IndexOf(tokens,";",open,close-open);
        if (first < 0) return unknown;
        double start = Number(first-1), limit = double.NaN, step = 1;
        for (int i = open; i < close; i++)
        {
            if (tokens[i] is "<" or "<=" or ">" or ">=") for (int k = i+1; k < close && double.IsNaN(limit); k++) limit = Number(k);
            if (tokens[i] is "+=" or "-=") for (int k = i+1; k < close; k++) if (Number(k) is var s && s > 0) { step = s; break; }
        }
        double turns = Math.Abs(limit-start)/step;
        return double.IsNaN(turns) ? unknown : Math.Clamp(turns,1,256);
    }
}
