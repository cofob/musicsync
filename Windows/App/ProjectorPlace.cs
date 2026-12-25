namespace MusicSync;

// Where the presets of the projector are computed and drawn.
sealed partial class MainWindow
{
    ProjectorCosts? costs;
    Dictionary<string,ProjectorModel>? models;
    long modelsSaved;
    static string ModelPath => Path.Combine(Root,"projector-model.json");
    /// What this app has learned about a projector.
    ProjectorModel Model(ProjectorLink link)
    {
        models ??= ProjectorModel.Read(ModelPath);
        string key = (link.Display.Receiver.Length > 0 ? link.Display.Receiver : "new")+ModeKey;
        if (!models.TryGetValue(key,out var model)) models[key] = model = new();
        return model;
    }
    void SaveModels()
    {
        if (models == null) return;
        modelsSaved = Environment.TickCount64;
        try { UserPreferences.Write(ModelPath,models); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Smoke.Trace("Projector model · "+e.Message); }
    }

    PresetPlan? PlanPlace(ProjectorLink link,PresetAsset asset,bool compute,bool stream)
    {
        if (costs == null)
        {
            costs = new(Root);
            presetFiles ??= MilkDrop.EligiblePresets(prefs);
            costs.Prepare(presetFiles,file => PresetAsset.Load(file,MilkDrop.UserPresets,ProjectorTexture));
        }
        if (costs.Find(asset.Id) is not { } cost) { costs.Ask(asset); return null; }
        var priority = (RenderPriority)Math.Clamp(projection.Priority,0,3);
        return Model(link).Choose(asset.Id,cost,quality,priority,link.Screen,link.Display.Scene?.Fps ?? 30,prefs.VisualEffectRate,compute,stream,
            link.Stream.Rate.Kilobits(projection.Bitrate,640,priority));
    }

    void LearnFrom(ProjectorLink link,PresetReport report)
    {
        long now = Environment.TickCount64;
        double seconds = (now-link.Reported)/1000d;
        link.Reported = now;
        if (report.Screen >= 16) link.Screen = report.Screen;
        if (report.Sample is not { } sample || report.Failed) return;
        // The first seconds hold two presets and the shader compiler.
        if (link.Auto.Age(now) > 4000+link.Display.State.Blend*1000 && link.Display.State.Held == null && costs?.Find(report.Id) is { } cost)
            Model(link).Learn(report.Id,cost,sample,link.Display.State.Effect,seconds);
        else Model(link).Warm(sample,seconds);
        if (now-modelsSaved > 60000) SaveModels();
    }

    string PlaceKey(ProjectorLink link) => $"{link.Saved?.Key}:{quality}:{projection.Priority}"+ModeKey;
    // The other engines have one profile.
    int ProjectorRenderProfile => prefs.MilkDropCompat == 0 ? projection.RenderProfile : 0;
    // The modes and profiles have other shaders, so a preset has another speed in each.
    string ModeKey => prefs.MilkDropCompat switch { 1 => ":projectM", 2 => ":butterchurn",
        _ => ProjectorRenderProfile switch { 1 => ":original", 2 => ":exact", _ => "" } };
    // Computed frames have no place for the pictures of other engines, and their mesh is coarser than the original's.
    bool CanComputeMode => prefs.MilkDropCompat == 0 && ProjectorRenderProfile == 0;

    void ChoosePlace(ProjectorLink link,PresetAsset? asset)
    {
        string? id = asset?.Id;
        long now = Environment.TickCount64;
        var (receiver,auto) = (link.Display,link.Auto);
        bool compute = receiver.CanCompute && CanComputeMode, stream = receiver.CanStream;
        if (SamePicture)
        {
            // Only an old receiver without video draws for itself.
            (link.Place,link.Drawing,link.Moves) = (stream ? RenderPlace.Video : RenderPlace.Projector,RenderPlace.Projector,false);
            return;
        }
        if (!projection.Auto)
        {
            link.Place = projection.VideoWidth != 0 ? RenderPlace.Video : projection.Compute && CanComputeMode ? RenderPlace.Computer : RenderPlace.Projector;
            link.Moves = false;
        }
        else
        {
            auto.Configure(quality,(RenderPriority)Math.Clamp(projection.Priority,0,3));
            if (id == null) auto.Reset(); // The spectrum and the oscilloscope are fast everywhere.
            else
            {
                auto.Update(id,projection.Places.GetValueOrDefault(PlaceKey(link))?.TryGetValue(id,out int known) == true
                    ? (RenderPlace)Math.Clamp(known,0,2) : null,compute,stream,now,PlanPlace(link,asset!,compute,stream));
                if (auto.Place == RenderPlace.Computer && link.SceneSender?.Blocks(receiver.State.Asset) == true && receiver.State.Id == id &&
                    auto.Slow(compute,stream,false,"too much data for computed frames",now)) RememberPlace(link,id);
                // Sound for the projector's speaker costs the same in every place.
                double rate = (receiver.Traffic.Sent-link.Traffic.Sent)*8d/Math.Max(1,now-link.Traffic.At)-(receiver.State.Audio ? 1550 : 0);
                if (now-link.Traffic.At >= 900)
                {
                    if (link.Traffic.At != 0 && auto.Traffic(rate,compute,stream,now)) RememberPlace(link,id);
                    link.Traffic = (receiver.Traffic.Sent,now);
                }
            }
            link.Place = auto.Place;
            link.Moves = id != null && (link.Place == RenderPlace.Video || auto.CanMove(compute,stream,now));
        }
        if (link.Place != RenderPlace.Video) link.Drawing = link.Place;
    }

    void RememberPlace(ProjectorLink link,string id)
    {
        if (!link.Auto.Learned) return;
        if (!projection.Places.TryGetValue(PlaceKey(link),out var places)) projection.Places[PlaceKey(link)] = places = [];
        if (places.TryGetValue(id,out int known) && known == (int)link.Auto.Place) return;
        places[id] = (int)link.Auto.Place;
        SaveProjection();
    }
}
