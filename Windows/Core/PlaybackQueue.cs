using System.Runtime.InteropServices;

namespace MusicSync;

public enum QueueOrigin : byte { Source, User, AutoPlay }

// The playback engine, remote and UI refer to positions in Songs. The
// native PlayQueue operates on integer slots, never on a server track ID.
public sealed class PlaybackQueue
{
    enum Edit { Replace, ShuffleFrom, ShuffleAll, EnableShuffle, RestoreOrder, Next, Last, AutoPlay, Remove, Move, Clear }

    [DllImport("MusicSyncCore",EntryPoint = "ms_queue_v1",CallingConvention = CallingConvention.Cdecl)]
    static extern int Apply(Edit command,int count,int added,int target,ref int current,
        [In,Out] byte[] origins,int[] offsets,int length,[Out] int[] order);

    public List<Song> Songs { get; } = [];
    public int Position { get; set; } = -1;
    public bool Shuffled { get; private set; }
    public long Revision { get; private set; }
    public IReadOnlyList<Song> History => started;
    readonly List<Song> started = [];
    byte[] groups = [];
    int[] original = [];

    public record Saved(byte[] Groups,int[] Order,bool Shuffled,int Repeat);
    public Saved State(int repeat) => new(groups,original,Shuffled,repeat);
    public QueueOrigin Origin(int index) => (QueueOrigin)groups[index];

    public void Reset(bool clearHistory = true)
    {
        Revision++;
        Songs.Clear();
        groups = [];
        original = [];
        Position = -1;
        if (clearHistory) { started.Clear(); Shuffled = false; }
    }

    public void RecordStart()
    {
        if (Songs.ElementAtOrDefault(Position) is not { } song) return;
        started.Add(song);
        if (started.Count > 200) started.RemoveAt(0);
    }

    public void Restore(Library.Snapshot state,IReadOnlyDictionary<string,Song> lookup)
    {
        Reset();
        int count = state.Ids.Length;
        var ids = Enumerable.Range(0,count).Where(i => lookup.ContainsKey(state.Ids[i])).ToArray();
        Songs.AddRange(ids.Select(i => lookup[state.Ids[i]]));
        Position = Array.IndexOf(ids,state.Index);
        if (state.Layout is { Groups: { } origins, Order: { } order } saved &&
            origins.Length == count && order.Length == count && origins.All(k => k <= (byte)QueueOrigin.AutoPlay))
        {
            groups = ids.Select(i => origins[i]).ToArray();
            original = ids.Select(i => order[i]).ToArray();
            Shuffled = saved.Shuffled;
        }
        else
        {
            groups = new byte[ids.Length];
            original = ids;
        }
    }

    public void Replace(Song[] items,int start,bool? shuffle = null)
    {
        if (items.Length == 0) return;
        bool on = shuffle ?? Shuffled;
        Change(!on ? Edit.Replace : shuffle == true ? Edit.ShuffleAll : Edit.ShuffleFrom,start,items);
        Shuffled = on;
    }

    public void Shuffle(bool on)
    {
        if (on == Shuffled) return;
        if (Position >= 0)
        {
            int[] offsets = on ? [] : Enumerable.Range(0,Songs.Count)
                .Where(i => Origin(i) == QueueOrigin.Source).OrderBy(i => original[i]).ToArray();
            Change(on ? Edit.EnableShuffle : Edit.RestoreOrder,offsets:offsets);
        }
        Shuffled = on;
    }

    public void Insert(Song[] songs,bool next) => Change(next ? Edit.Next : Edit.Last,incoming:songs);
    public void AppendAutoPlay(Song[] songs) => Change(Edit.AutoPlay,incoming:songs);
    public void ClearUpcoming() => Change(Edit.Clear);
    public void Remove(params int[] indices) => Change(Edit.Remove,offsets:indices);
    public void Move(int from,int to)
    {
        if (from <= Position || to <= Position || from >= Songs.Count || to >= Songs.Count || from == to) return;
        Change(Edit.Move,from < to ? to+1 : to,offsets:[from]);
    }

    void Change(Edit action,int target = 0,Song[]? incoming = null,int[]? offsets = null)
    {
        incoming ??= [];
        offsets ??= [];
        bool replace = action is Edit.Replace or Edit.ShuffleAll or Edit.ShuffleFrom;
        int previous = replace ? 0 : Songs.Count;
        int capacity = checked(previous+incoming.Length);
        if (capacity == 0) return;
        int current = replace ? -1 : Position;
        var origins = new byte[capacity];
        if (!replace) groups.CopyTo(origins,0);
        var order = new int[capacity];
        int length = Apply(action,previous,incoming.Length,target,ref current,origins,offsets,offsets.Length,order);
        if (length < 0 || length > capacity || current < -1 || current >= length)
            throw new InvalidDataException("Unable to edit the playback queue.");
        var moved = new Song[length];
        var ranks = new int[length];
        for (int i=0;i<length;i++)
        {
            int slot = order[i];
            moved[i] = slot < previous ? Songs[slot] : incoming[slot-previous];
            ranks[i] = !replace && Shuffled && slot < previous ? original[slot] : slot;
        }
        Revision++;
        Songs.Clear();
        Songs.AddRange(moved);
        if (length != capacity) Array.Resize(ref origins,length);
        groups = origins;
        original = ranks;
        Position = current;
    }
}
