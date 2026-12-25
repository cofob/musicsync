using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MusicSync;

// Percent of the whole processor and of the busiest graphics engine, as in Task Manager.
// App: MusicSync and its video encoder. Graphics is -1 without the Windows counters.
sealed record UsageSample(double App,double Total,double AppGraphics,double TotalGraphics);

sealed class SystemUsage : IDisposable
{
    // The FFmpeg processes of the projector videos.
    public static readonly System.Collections.Concurrent.ConcurrentDictionary<int,byte> Encoders = new();

    [StructLayout(LayoutKind.Sequential)]
    struct Item { public nint Name; public uint Status; public double Value; }
    [DllImport("kernel32")]
    static extern bool GetSystemTimes(out long idle,out long kernel,out long user);
    [DllImport("pdh")] static extern uint PdhOpenQueryW(nint source,nint data,out nint query);
    [DllImport("pdh",CharSet=CharSet.Unicode)]
    static extern uint PdhAddEnglishCounterW(nint query,string path,nint data,out nint counter);
    [DllImport("pdh")] static extern uint PdhCollectQueryData(nint query);
    [DllImport("pdh")] static extern uint PdhGetFormattedCounterArrayW(nint counter,uint format,ref uint size,out uint count,nint items);
    [DllImport("pdh")] static extern uint PdhCloseQuery(nint query);

    nint query, counter;
    long idle, busy;
    readonly Dictionary<int,TimeSpan> last = [];

    public SystemUsage()
    {
        if (PdhOpenQueryW(0,0,out query) != 0) query = 0;
        else if (PdhAddEnglishCounterW(query,@"\GPU Engine(*)\Utilization Percentage",0,out counter) != 0) Dispose();
        Sample();
    }

    // The use since the last call.
    public UsageSample Sample()
    {
        GetSystemTimes(out long idle,out long kernel,out long user); // Kernel time includes idle time.
        long all = kernel+user, period = all-busy, rest = idle-this.idle;
        (this.idle,busy) = (idle,all);
        int[] ids = [Environment.ProcessId,..Encoders.Keys];
        double app = 0;
        foreach (int id in ids)
        {
            try
            {
                using var process = Process.GetProcessById(id);
                var time = process.TotalProcessorTime;
                if (last.TryGetValue(id,out var before)) app += (time-before).Ticks;
                last[id] = time;
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { last.Remove(id); }
        }
        double Percent(double value) => period <= 0 ? 0 : Math.Clamp(100*value/period,0,100);
        var (own,total) = Graphics(ids);
        return new(Percent(app),Percent(period-rest),own,total);
    }

    (double,double) Graphics(int[] ids)
    {
        if (query == 0 || PdhCollectQueryData(query) != 0) return (-1,-1);
        const uint asDouble = 0x200, more = 0x800007D2;
        uint size = 0;
        if (PdhGetFormattedCounterArrayW(counter,asDouble,ref size,out _,0) != more) return (-1,-1);
        size += 4096; // Processes can start between the two calls.
        nint buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter,asDouble,ref size,out uint count,buffer) != 0) return (-1,-1);
            Dictionary<string,double> own = [], total = [];
            for (int i=0;i<count;i++)
            {
                var item = Marshal.PtrToStructure<Item>(buffer+i*Marshal.SizeOf<Item>());
                // pid_1234_luid_0x00000000_0x0000D1F2_phys_0_eng_0_engtype_3D
                if (item.Status > 1 || Marshal.PtrToStringUni(item.Name) is not { } name || !name.StartsWith("pid_")) continue;
                int end = name.IndexOf('_',4);
                if (end < 0 || !int.TryParse(name.AsSpan(4,end-4),out int id)) continue;
                string engine = name[end..];
                total[engine] = total.GetValueOrDefault(engine)+item.Value;
                if (id != 0 && ids.Contains(id)) own[engine] = own.GetValueOrDefault(engine)+item.Value;
            }
            return (Math.Min(100,own.Values.DefaultIfEmpty().Max()),Math.Min(100,total.Values.DefaultIfEmpty().Max()));
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public void Dispose()
    {
        if (query != 0) PdhCloseQuery(query);
        query = 0;
        GC.SuppressFinalize(this);
    }
    ~SystemUsage() => Dispose();
}
