using System.Text.Json;

namespace MusicSync;

/// One report of the receiver. Milliseconds for each frame on the graphics unit and on the processor of the drawing
/// thread, or 0 if unknown. Headroom: 0 is cool and 100 is severe throttling, or -1.
public sealed record ProjectorSample(double Graphics,double Processor,int Fps,int Target,int Width,int Steps,int Heat,int Headroom,bool Computed);

/// Everything for one preset. Level: the quality level of the projector. Reason: for the settings page.
public sealed record PresetPlan(RenderPlace Place,int Level,double Graphics,double Processor,string Reason);

/// Predicts how long a projector needs for a preset, and learns from what it really needed. The first numbers come from
/// 117 measurements on an rk3326 projector with a Mali-G31. Another device moves them by its own reports.
public sealed class ProjectorModel
{
    static readonly int[] Edges = [426,640,854,1280,1920];
    public const int Levels = 5;

    // Learned values. 1: as the reference projector.
    public double GraphicsScale { get; set; } = 1;
    public double ProcessorScale { get; set; } = .8;
    /// How much slower the warm projector was, for heat stages 0 to 3.
    public double[] HeatScale { get; set; } = [1,1.1,1.4,2];
    /// What single presets needed compared with the formula: graphics, processor.
    public Dictionary<string,double[]> Presets { get; set; } = [];
    /// The share of the time that the graphics unit can work without overheating, and the headroom at which heat begins.
    public double Sustained { get; set; } = .9;
    public double HotHeadroom { get; set; } = 100;
    public int Samples { get; set; }

    double load = .4, coolFor;
    int heat, headroom = -1;

    /// Milliseconds of graphics time for one effect step on the reference projector.
    public static double GraphicsWork(PresetCost cost,int width)
    {
        double length = width/426d, area = length*length;
        return area*(.6+cost.Pixel*.0075+cost.Fetches*.014+cost.Blur*.65+cost.Fill*.37)+length*cost.Lines*3.75;
    }
    // Once for each picture: the display buffer and the brightness limit.
    const double GraphicsBase = 3.3;
    // Sound once for each picture, the preset code for each step. Computed frames only need the graphics calls.
    static double ProcessorWork(PresetCost cost,double steps,bool computed) =>
        computed ? 3+2.5*steps : 5+4.4*steps+22*cost.Processor*steps;

    double[] Own(string id) => Presets.GetValueOrDefault(id) ?? [0,0];

    public (double Graphics,double Processor) Predict(string id,PresetCost cost,int width,double steps,bool computed,int stage)
    {
        var own = Own(id);
        // Without a measurement of this preset, leave room for the error of the formula.
        double g = own[0] > 0 ? own[0]*1.05 : 1.2, p = own[1] > 0 && !computed ? own[1]*1.05 : 1.15;
        return ((GraphicsBase+steps*GraphicsWork(cost,width))*GraphicsScale*g*HeatScale[Math.Clamp(stage,0,3)],
            ProcessorWork(cost,steps,computed)*ProcessorScale*p);
    }

    /// The share of a frame that new presets may use now. Lower near the temperature at which this projector gets hot.
    public double Budget => heat > 0 ? Math.Min(Sustained,.6) : headroom >= 0 && headroom >= HotHeadroom-8 ? Sustained : .9;

    /// resolution: the setting, 0 automatic or 1 to 6. limit: the width of the projector's own screen.
    /// kilobits: the video that this priority would send.
    public PresetPlan Choose(string id,PresetCost cost,int resolution,RenderPriority priority,int limit,int target,double effect,
        bool compute,bool stream,int kilobits)
    {
        double steps = Math.Clamp(Math.Round(effect/Math.Max(1,target)),1,4), frame = 1000d/Math.Max(1,target);
        double allowed = frame*Budget;
        int least = 0, most = 0;
        while (most+1 < Levels && Edges[most] < limit) most++;
        if (resolution > 0) least = most = Math.Min(resolution-1,Levels-1);
        else if (priority == RenderPriority.Picture) least = Math.Min(2,most);
        int Width(int level) => Math.Min(Edges[Math.Clamp(level,0,Levels-1)],limit);
        int level = -1;
        for (int i = most; i >= least && level < 0; i--)
            if (Predict(id,cost,Width(i),steps,false,heat).Graphics <= allowed) level = i;
        if (level >= 0)
        {
            var local = Predict(id,cost,Width(level),steps,false,heat);
            string Text(double g,double p) => $"{Width(level)} px, {g:F0} of {frame:F0} ms graphics, {p:F0} ms processor";
            // A new preset that nearly fits may try. Its time is then known.
            if (local.Processor <= frame*(Own(id)[1] > 0 ? .9 : 1.2)) return new(RenderPlace.Projector,level,local.Graphics,local.Processor,Text(local.Graphics,local.Processor));
            var remote = Predict(id,cost,Width(level),steps,true,heat);
            double traffic = cost.Bytes*steps*target*8/1000;
            if (compute && traffic < 18000 && !(stream && priority == RenderPriority.Network && traffic > kilobits))
                return new(RenderPlace.Computer,level,remote.Graphics,remote.Processor,Text(remote.Graphics,remote.Processor));
        }
        if (stream) return new(RenderPlace.Video,Math.Max(level,least),0,0,level < 0 ? "too much work for the projector's graphics" : "too much work for the projector's processor");
        var last = Predict(id,cost,Width(least),steps,compute,heat);
        return new(compute ? RenderPlace.Computer : RenderPlace.Projector,least,last.Graphics,last.Processor,"no better place is available");
    }

    /// The device clocks itself down while it is fast enough, so a frame in time only shows the most that a preset needs.
    /// A missed target shows the real time.
    static double Learn(double old,double ratio,bool missed,double rate)
    {
        if (!double.IsFinite(ratio) || ratio <= 0) return old;
        ratio = Math.Clamp(ratio,.1,20);
        if (!missed && ratio >= old) return old;
        return old*Math.Pow(ratio/old,rate);
    }

    /// Learns from about two seconds of one preset without a change. seconds: since the last report.
    public void Learn(string id,PresetCost cost,ProjectorSample sample,double effect,double seconds)
    {
        Warm(sample,seconds);
        if (sample.Fps <= 0 || sample.Target <= 0 || sample.Width < 16) return;
        bool missed = sample.Fps < sample.Target*.93;
        // Steps that the receiver leaves out are not in its times.
        double steps = Math.Clamp(Math.Round(effect/sample.Target),1,Math.Max(1,sample.Steps));
        var own = Presets.GetValueOrDefault(id) is { } kept ? [kept[0],kept[1]] : new double[2];
        int stage = Math.Clamp(sample.Heat,0,3);
        // A new device or a new temperature moves the common value, a single preset its own.
        double common = 1/(10d+Math.Min(Samples,190));
        if (sample.Graphics > 0)
        {
            double raw = sample.Graphics/(GraphicsBase+steps*GraphicsWork(cost,sample.Width));
            if (stage == 0) GraphicsScale = Learn(GraphicsScale,raw,missed,common*3);
            else HeatScale[stage] = Math.Clamp(Learn(HeatScale[stage],raw/GraphicsScale/(own[0] > 0 ? own[0] : 1),missed,common*3),1,6);
            double ratio = raw/GraphicsScale/HeatScale[stage];
            own[0] = own[0] == 0 ? Math.Clamp(missed ? ratio : Math.Min(1.2,ratio),.1,20) : Learn(own[0],ratio,missed,.5);
        }
        if (sample.Processor > 0)
        {
            double raw = sample.Processor/ProcessorWork(cost,steps,sample.Computed);
            if (!sample.Computed)
            {
                ProcessorScale = Learn(ProcessorScale,raw,missed,common*3);
                double ratio = raw/ProcessorScale;
                own[1] = own[1] == 0 ? Math.Clamp(missed ? ratio : Math.Min(1.15,ratio),.1,20) : Learn(own[1],ratio,missed,.5);
            }
        }
        // Late although both times fit: something that the times do not show.
        double frame = 1000d/sample.Target;
        if (missed && sample.Graphics < frame*.9 && sample.Processor < frame*.9 && !sample.Computed && own[0] > 0)
            own[0] = Math.Clamp(own[0]*frame/Math.Max(1,Math.Max(sample.Graphics,sample.Processor)),.1,20);
        if (own[0] > 0 || own[1] > 0) Presets[id] = own;
        Samples++;
    }

    /// Learns which load this projector can keep up at its place, with its fan and the temperature of the room.
    public void Warm(ProjectorSample sample,double seconds)
    {
        seconds = Math.Clamp(seconds,0,10);
        double busy = Math.Clamp(sample.Graphics*sample.Fps/1000,0,1);
        load += (busy-load)*(1-Math.Exp(-seconds/90)); // The case needs minutes to follow the load.
        if (sample.Headroom >= 0) headroom = sample.Headroom;
        if (sample.Heat > 0 && heat == 0 && busy > 0)
        {
            Sustained = Math.Clamp(Math.Min(Sustained,load*.92),.35,.9);
            if (headroom >= 0) HotHeadroom = Math.Clamp(HotHeadroom >= 100 ? headroom : Math.Min(HotHeadroom,headroom),40,100);
        }
        // Cool for five minutes at this load: it can do more than the last heat said.
        coolFor = sample.Heat == 0 && load >= Sustained*.9 ? coolFor+seconds : 0;
        if (coolFor > 300) { Sustained = Math.Min(.9,Sustained*1.05); coolFor = 0; }
        heat = Math.Clamp(sample.Heat,0,3);
    }

    /// Two seconds of video. The projector's graphics rest and its case cools.
    public void Rest(int stage) => Warm(new(0,0,0,0,0,1,stage,-1,false),2);

    public static Dictionary<string,ProjectorModel> Read(string path)
    {
        try
        {
            var all = JsonSerializer.Deserialize<Dictionary<string,ProjectorModel>>(File.ReadAllText(path)) ?? [];
            foreach (var (key,m) in all.ToArray()) if (!m.Valid) all.Remove(key);
            return all;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return []; }
    }
    bool Valid => HeatScale is { Length:4 } && Presets != null && Presets.Values.All(v => v is { Length:2 } && v.All(double.IsFinite)) &&
        GraphicsScale is > 0 and < 100 && ProcessorScale is > 0 and < 100 && Sustained is > 0 and <= 1;
}
