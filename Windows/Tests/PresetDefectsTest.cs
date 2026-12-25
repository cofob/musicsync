using MusicSync;
using System.Security.Cryptography;

static class PresetDefectsTest
{
    static void Check(bool success,string error) { if (!success) throw new Exception(error); }

    public static void Run(string root)
    {
        var folder = Directory.CreateDirectory(Path.Combine(root,"Defects")).FullName;
        string Preset(string name,string text)
        {
            var path = Path.Combine(folder,name+".milk");
            File.WriteAllText(path,text);
            return path;
        }
        string Digest(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)))[..16];
        var title = new string('x',160);
        var broken = Preset("Star Wreck","damaged");
        var packed = Preset("00012 - "+title[..145],"blank");
        var same = Preset("00077 - star wreck","healthy");
        var other = Preset("Aurora","damaged");
        var list = Path.Combine(folder,"BrokenPresets.json");
        File.WriteAllText(list,$$"""
            {"version":1,"presets":{"{{Digest(broken)}}":{"name":"Star Wreck","reasons":["code","image","later"]},
            "{{Digest(packed)}}":{"name":"{{title}}","reasons":["blank"]} } }
            """);
        var defects = new PresetDefects(list);
        Check(defects.Suspect(broken) && defects.Suspect(packed) && defects.Suspect(same) && !defects.Suspect(other),
            "Listed names stay hidden before the files are read");
        foreach (var file in new[] { broken,packed,same,other }) defects.Check(file);
        Check(defects.Reason(broken) == "Part of its code is damaged · It needs an image that is not included" &&
            defects.Reason(packed) == "It shows an empty picture" && defects.Suspect(packed),"Damaged presets and their reasons");
        Check(!defects.Suspect(same) && defects.Reason(same) == null,"A different file with a listed name");
        File.WriteAllText(broken,"repaired preset");
        defects.Check(broken);
        Check(!defects.Suspect(broken),"Repaired preset");
        defects.Check(Path.Combine(folder,"missing","Star Wreck.milk"));
        foreach (var text in new[] { "","{","[]","null","{\"presets\":null}","{\"presets\":{\"a\":null}}" })
        {
            File.WriteAllText(list,text);
            Check(!new PresetDefects(list).Suspect(broken),"Unreadable list");
        }
        Check(!new PresetDefects(list+".missing").Suspect(broken),"Missing list");
        var settings = Path.Combine(folder,"preferences.json");
        File.WriteAllText(settings,"""{"MilkDropCompat":3}""");
        Check(UserPreferences.Read(settings) is { MilkDropCompat:0,ShowBrokenPresets:false },"Visualizer defaults");
        UserPreferences.Write(settings,new UserPreferences { MilkDropCompat = 2,ShowBrokenPresets = true });
        Check(UserPreferences.Read(settings) is { MilkDropCompat:2,ShowBrokenPresets:true },"Visualizer choices");
        foreach (var (saved,wanted) in new[] { ("{}",0),("""{"RenderProfile":2}""",2),("""{"RenderProfile":3}""",0),("""{"RenderProfile":-1}""",0) })
        {
            File.WriteAllText(Path.Combine(folder,"projector.json"),saved);
            Check(ProjectorPreferences.Read(folder).RenderProfile == wanted,"Render profile of the projector "+saved);
        }
    }
}
