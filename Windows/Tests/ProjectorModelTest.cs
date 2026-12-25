using MusicSync;

static class ProjectorModelTest
{
    static void Check(bool ok,string what) { if (!ok) throw new Exception("Projector model: "+what); }

    public static void Run()
    {
        // The metric of shader text: loops, calls, unused functions.
        var plain = PresetCost.Shader("float a(float x){return x*x;} float unused(float x){return sin(x)*cos(x);} void main(){ c = a(1.0)+a(2.0); }");
        Check(plain.Fetches == 0 && plain.Work is > 2 and < 8,"plain shader");
        var loop = PresetCost.Shader("uniform sampler2D s; // a * b\nvoid main(){ for (int i = 0; i < 12; i += 2) { c += texture(s,uv*0.5); } }");
        Check(loop.Fetches == 6 && loop.Work > 12,"loop");
        Check(PresetCost.Shader("void main(){ for (int i = 0; i < 4; i++) for (int k = 0; k < 3; k++) c += texture(s,uv); }").Fetches == 12,"nested loops");

        // The measurement reads the geometry of the native library. A square with a radius of half the height covers a known part.
        var text = System.Text.Encoding.UTF8.GetBytes("[preset00]\nfDecay=0.9\nfWaveAlpha=0\nshapecode_0_enabled=1\nshapecode_0_sides=4\n"+
            "shapecode_0_rad=0.5\nshapecode_0_a=1\nshapecode_0_a2=1\nshapecode_0_border_a=0\n");
        var bytes = new byte[text.Length+4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes,text.Length);
        text.CopyTo(bytes,4);
        var shape = PresetCost.Measure(new("shape",bytes)) ?? throw new Exception("Projector model: no measurement");
        Check(shape.Fill is > .05 and < 1 && shape.Bytes > 0,$"area of a shape {shape.Fill}");

        PresetCost light = new(30,3,0,0,0,.05,3000), heavy = new(1100,24,2,0,0,.1,4000), busy = new(100,5,0,0,0,2.4,20000), huge = new(100,5,0,0,0,2.4,90000);
        PresetPlan Plan(ProjectorModel m,PresetCost c,RenderPriority p = RenderPriority.Balanced,int resolution = 0,bool compute = true,bool stream = true) =>
            m.Choose("x",c,resolution,p,1280,30,60,compute,stream,1200);
        var model = new ProjectorModel();
        var easy = Plan(model,light);
        Check(easy.Place == RenderPlace.Projector && easy.Level >= 1,"light preset gets more pixels");
        Check(Plan(model,heavy,resolution:4).Place == RenderPlace.Video,"heavy shader at 1280");
        Check(Plan(model,busy).Place == RenderPlace.Computer,"preset code on the PC");
        Check(Plan(model,busy,RenderPriority.Network).Place == RenderPlace.Video,"less network");
        Check(Plan(model,huge).Place == RenderPlace.Video,"too much data");
        Check(Plan(model,busy,compute:false,stream:false).Place == RenderPlace.Projector,"nowhere else");
        Check(Plan(model,light,RenderPriority.Picture).Level >= 2 || Plan(model,light,RenderPriority.Picture).Place == RenderPlace.Video,"picture floor");

        // A projector three times slower. Only missed frames can show that, because an idle device clocks down.
        ProjectorSample Sample(double g,int fps,int heat = 0,int headroom = 50) => new(g,8,fps,30,426,4,heat,headroom,false);
        double expected = model.Predict("a",light,426,2,false,0).Graphics;
        for (int i = 0; i < 20; i++) model.Learn("a",light,Sample(expected*3,30),60,2);
        Check(model.GraphicsScale == 1,"slow clock is not slow hardware");
        for (int i = 0; i < 60; i++) model.Learn(i%2 == 0 ? "a" : "b",light,Sample(60,14),60,2);
        Check(model.GraphicsScale > 2 && model.Predict("a",light,426,2,false,0).Graphics is > 45 and < 80,"slow projector");
        Check(model.Predict("new",light,426,2,false,0).Graphics > expected*2,"new presets know it too");
        for (int i = 0; i < 200; i++) model.Learn(i%2 == 0 ? "a" : "b",light,Sample(6,30),60,2);
        Check(model.Predict("a",light,426,2,false,0).Graphics < 12,"and back");

        // Heat after a constant load lowers what new presets may use near that temperature.
        var warm = new ProjectorModel();
        for (int i = 0; i < 120; i++) warm.Warm(Sample(24,30,0,70),2);
        warm.Warm(Sample(24,30,1,80),2);
        Check(warm.Sustained is > .5 and < .75 && warm.HotHeadroom == 80 && warm.Budget <= .6,"heat");
        warm.Warm(Sample(10,30,0,76),2);
        Check(warm.Budget == warm.Sustained,"still near that temperature");
        warm.Warm(Sample(10,30,0,55),2);
        Check(warm.Budget == .9,"cool");
        double kept = warm.Sustained;
        for (int i = 0; i < 100; i++) warm.Rest(0);
        warm.Rest(1);
        Check(warm.Sustained == kept,"heat during video says nothing about drawing");
        string file = Path.GetTempFileName();
        File.WriteAllText(file,System.Text.Json.JsonSerializer.Serialize(new Dictionary<string,ProjectorModel> { ["p"] = warm }));
        Check(ProjectorModel.Read(file)["p"].Sustained == warm.Sustained,"saved");
        File.WriteAllText(file,"{\"p\":{\"HeatScale\":[1]}}");
        Check(ProjectorModel.Read(file).Count == 0,"damaged file");
        File.Delete(file);

        // The plan decides at the start and when it comes late, but not after the preset has moved.
        var auto = new ProjectorAuto();
        var video = new PresetPlan(RenderPlace.Video,1,0,0,"too much work");
        auto.Update("a",null,true,true,0,video);
        Check(auto.Place == RenderPlace.Video && auto.Level == 1,"planned place");
        auto.Update("b",null,true,true,1000);
        auto.Update("b",null,true,true,2000,video);
        Check(auto.Place == RenderPlace.Video,"late plan");
        auto.Update("c",RenderPlace.Video,true,true,3000,video with { Place = RenderPlace.Projector });
        Check(auto.Place == RenderPlace.Projector,"plan before the old experience");
        auto.Report(new("c",false,true,20,30,426,0,""),true,true,6000);
        auto.Update("c",null,true,true,7000,video with { Place = RenderPlace.Projector });
        Check(auto.Place == RenderPlace.Computer,"moved preset stays");
        Check(auto.Report(new("c",true,false,0,30,426,0,""),true,true,9000) && auto.Place == RenderPlace.Video,"failed preset");

        // Bitrate.
        var rate = new VideoRate();
        Check(rate.Kilobits(6000,640,RenderPriority.Network) == 6000 && rate.Kilobits(0,640,RenderPriority.Network) == 1200 &&
            rate.Kilobits(0,1280,RenderPriority.Picture) == 14000,"bitrate settings");
        Check(!rate.Report(12,0,0,0,10000) && rate.Report(12,0,0,0,12000) && rate.Kilobits(0,1280,RenderPriority.Balanced) == 4900,"lower bitrate");
        Check(!rate.Report(30,0,0,0,20000) && rate.Report(30,0,0,0,140000) && rate.Kilobits(0,1280,RenderPriority.Balanced) == 7000,"higher again");
        for (int i = 0; i < 12; i++) rate.Report(10,0,0,0,200000+i*6000);
        Check(rate.Exhausted,"lowest bitrate");
        rate.Reset();
        for (int i = 0; i < 3; i++) Check(!rate.Report(10,0,0,8000,i*6000),"fixed bitrate stays");
        Check(rate.Exhausted,"fixed bitrate too high");
    }
}
