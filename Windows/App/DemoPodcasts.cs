using Microsoft.AspNetCore.Http;

namespace MusicSync;

sealed partial class Demo
{
    readonly Dictionary<string,(string Title,string Cover,string Description)> feeds = [];
    readonly List<Dictionary<string,object>> episodes = [];
    readonly Dictionary<string,long> marks = new() { ["ep-1"] = 14500 };

    void SetupPodcasts()
    {
        feeds["studio"] = ("Studio Notes","3","A weekly visit to the studio. Musicians unpack the sounds and choices behind a new recording.");
        feeds["field"] = ("Field Recordings","1","Listening walks through busy cities and quiet places.");
        feeds["keys"] = ("Keys and Wires","5","A series about the instruments that make electronic music.");
        string[] titles = ["Inside the string room","One microphone at dawn","The first synthesizers","After the last take","An evening by the coast","Tape loops"];
        string[] descriptions = ["A conversation about recording strings and finding the right space for a quartet.",
            "A quiet walk through the park before the city wakes up.","From modular systems to pocket instruments.",
            "A look at the process of mixing a live performance.","Recording the sea, the wind and the last boat home.","Building rhythms from small fragments of tape."];
        for (int i=0;i<titles.Length;i++)
        {
            var channel = feeds.Keys.ElementAt(i%3);
            episodes.Add(new() {
                ["id"] = "part-"+i,["streamId"] = i == 2 ? "" : "ep-"+(i+1),["channelId"] = channel,
                ["title"] = titles[i], ["description"] = descriptions[i],["album"] = feeds[channel].Title,
                ["coverArt"] = feeds[channel].Cover,["artist"] = "MusicSync Studios",["duration"] = i == 0 ? 720 : 32,
                ["status"] = i == 2 ? "new" : "completed",["suffix"] = "wav",["playCount"] = i == 3 ? 1 : 0,
                ["publishDate"] = DateTime.UtcNow.Date.AddDays(-i*3)
            });
        }
    }

    void PodcastRequest(string action,IQueryCollection query,Dictionary<string,object> result)
    {
        var id = query["id"].ToString();
        switch (action)
        {
            case "getPodcasts":
                result["podcasts"] = new { channel = feeds.Where(f => id == "" || f.Key == id).Select(f => new {
                    id = f.Key,title = f.Value.Title,coverArt = f.Value.Cover,description = f.Value.Description,
                    episode = query["includeEpisodes"] == "true" ? episodes.Where(e => e["channelId"].ToString() == f.Key) : null
                }) };
                break;
            case "getNewestPodcasts": result["newestPodcasts"] = new { episode = episodes }; break;
            case "createPodcastChannel": feeds[Guid.NewGuid().ToString("N")] = ("New podcast","4",query["url"].ToString()); break;
            case "deletePodcastChannel": feeds.Remove(id); episodes.RemoveAll(e => e["channelId"].ToString() == id); break;
            case "deletePodcastEpisode": episodes.RemoveAll(e => e["id"].ToString() == id); break;
            case "downloadPodcastEpisode":
                var episode = episodes.FirstOrDefault(e => e["id"].ToString() == id);
                if (episode != null) { episode["streamId"] = "ready-"+id; episode["status"] = "completed"; }
                break;
            case "getBookmarks": result["bookmarks"] = new { bookmark = marks.Select(m => new { position = m.Value,entry = new { id = m.Key } }) }; break;
            case "createBookmark": if (long.TryParse(query["position"],out long ms)) marks[id] = ms; break;
            case "deleteBookmark": marks.Remove(id); break;
        }
    }
}
