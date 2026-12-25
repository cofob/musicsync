using MusicSync;

static class ProjectorAutoTest
{
    static void Check(bool ok,string what) { if (!ok) throw new Exception("Automatic place: "+what); }
    static PresetReport Report(string id,bool heavy = false,int fps = 30,int heat = 0) => new(id,false,heavy,fps,30,426,heat,"");

    public static void Run()
    {
        var auto = new ProjectorAuto();
        auto.Update("a",null,true,true,0);
        Check(auto.Place == RenderPlace.Projector,"start on the projector");
        Check(!auto.Report(Report("a",true),true,true,1000),"wait after a change");
        Check(!auto.Report(Report("b",true),true,true,3000),"report of another preset");
        Check(!auto.Report(Report("a"),true,true,3000) && auto.Place == RenderPlace.Projector,"stay while fast");
        Check(auto.Report(Report("a",true),true,true,3000) && auto.Place == RenderPlace.Computer && auto.Learned,"compute on the PC");
        Check(auto.Report(Report("a",true),true,true,6000) && auto.Place == RenderPlace.Video && auto.Width == 854,"then stream");
        Check(!auto.CanMove(true,true,6000),"nothing after video");
        // The next preset starts over, a known one does not.
        auto.Update("b",null,true,true,10000);
        Check(auto.Place == RenderPlace.Projector,"new preset");
        auto.Update("a",RenderPlace.Video,true,true,20000);
        Check(auto.Place == RenderPlace.Video && auto.Learned,"known preset");
        // A slow network gets smaller videos and then none for five minutes.
        for (int i = 0; i < 2; i++) Check(!auto.Video(854,12,0,0,true,26000),"one bad report");
        Check(!auto.Video(854,30,0,0,true,26000) && !auto.Video(854,12,0,0,true,26000) && !auto.Video(854,15,0,2,true,26000),"good report or heat between");
        for (int i = 0; i < 2; i++) Check(!auto.Video(854,12,0,0,true,28000),"bad reports");
        Check(auto.Video(854,12,0,0,true,28000) && auto.Width == 640 && auto.Place == RenderPlace.Video,"smaller video");
        auto.Update("a",RenderPlace.Video,true,true,29000);
        Check(auto.Width == 640,"small video stays");
        for (int i = 0; i < 2; i++) auto.Video(640,12,0,0,true,40000);
        Check(auto.Video(640,12,0,0,true,40000) && auto.Place == RenderPlace.Computer,"no video on a slow network");
        Check(!auto.CanMove(true,true,41000) && auto.CanMove(true,true,341000),"video again later");
        // Heat passes and says nothing about the preset.
        auto.Reset();
        auto.Update("c",null,true,true,0);
        Check(auto.Report(Report("c",heat:1),true,true,5000) && auto.Place == RenderPlace.Computer && !auto.Learned,"heat");
        auto.Update("c",null,true,true,124000);
        Check(auto.Place == RenderPlace.Computer,"cooling");
        auto.Update("c",null,true,true,126000);
        Check(auto.Place == RenderPlace.Projector,"back after the heat");
        auto.Update("slideshow",null,true,true,127000);
        Check(auto.Report(Report("slideshow",true,3),true,true,129500) && auto.Place == RenderPlace.Video && auto.Learned,"straight to video");
        auto.Update("c",null,true,true,127500);
        // Lost frames, and receivers without these abilities.
        auto.Report(Report("c",true),true,true,130000);
        for (int i = 0; i < 2; i++) Check(!auto.Report(Report("c",fps:15),true,true,140000),"few late frames");
        Check(auto.Report(Report("c",fps:15),true,true,140000) && auto.Place == RenderPlace.Video && !auto.Learned,"late frames");
        auto.Reset();
        auto.Update("d",null,false,true,0);
        Check(auto.Report(Report("d",true),false,true,5000) && auto.Place == RenderPlace.Video,"no computed frames");
        auto.Reset();
        auto.Update("d",null,false,false,0);
        Check(!auto.Report(Report("d",true),false,false,5000) && auto.Place == RenderPlace.Projector,"projector only");
        auto.Update("e",RenderPlace.Video,true,false,6000);
        Check(auto.Place == RenderPlace.Computer,"known video without an encoder");
        // Priorities and the resolution setting.
        Check(auto.Configure(0,RenderPriority.Picture) && !auto.Configure(0,RenderPriority.Picture),"settings");
        auto.Update("f",null,true,true,0);
        Check(auto.Floor == 2 && auto.Width == 1280,"picture quality");
        auto.Configure(3,RenderPriority.Picture);
        auto.Update("f",null,true,true,0);
        Check(auto.Floor == 0 && auto.Width == 854,"fixed resolution");
        auto.Configure(0,RenderPriority.Network);
        auto.Update("f",RenderPlace.Computer,true,true,0);
        Check(!auto.Traffic(9000,true,true,1000) && !auto.Traffic(2000,true,true,6000) && auto.Traffic(9000,true,true,6000) &&
            auto.Place == RenderPlace.Video && auto.Width == 640,"network");
        auto.Configure(0,RenderPriority.Computer);
        auto.Update("f",RenderPlace.Computer,true,true,0);
        Check(!auto.Traffic(9000,true,true,6000),"PC load ignores the network");
    }
}
