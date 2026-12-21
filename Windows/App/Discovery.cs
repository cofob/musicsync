using System.Collections.Concurrent;
using System.Net;
using System.Runtime.InteropServices;

namespace MusicSync;

// Windows DNS Client owns UDP 5353. Browse PTRs and resolve the SRV address
// in dnsapi so MusicSync has no inbound desktop socket or firewall rule.
sealed class Discovery : IDisposable
{
    const string Service = "_msdisplay._tcp.local";
    [StructLayout(LayoutKind.Sequential)]
    struct Request
    {
        public uint Version, InterfaceIndex;
        public nint QueryName, Callback, Context;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Record
    {
        public nint Next, Name;
        public ushort Type, Size;
        public uint Flags, Ttl, Reserved;
        public nint Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Instance
    {
        public nint Name, Host, IPv4, IPv6;
        public ushort Port, Priority, Weight;
        public uint Count;
        public nint Keys, Values;
        public uint Interface;
    }

    delegate void Completion(uint status,nint context,nint result);
    [DllImport("dnsapi")] static extern uint DnsServiceBrowse(ref Request request,ref nint cancel);
    [DllImport("dnsapi")] static extern uint DnsServiceBrowseCancel(ref nint cancel);
    [DllImport("dnsapi")] static extern uint DnsServiceResolve(ref Request request,ref nint cancel);
    [DllImport("dnsapi")] static extern void DnsServiceFreeInstance(nint instance);
    [DllImport("dnsapi")] static extern void DnsFree(nint data,int type);
    static readonly Completion Found = Browse, Resolved = Resolve;
    static readonly ConcurrentDictionary<nint,Discovery> Active = new();
    static int sequence;
    readonly nint id = Interlocked.Increment(ref sequence);
    readonly ConcurrentDictionary<string,IPAddress> devices = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string,byte> visible = new(StringComparer.OrdinalIgnoreCase);
    nint cancel;

    public KeyValuePair<string,IPAddress>[] Devices => devices.OrderBy(d => d.Key).ToArray();
    public bool Available { get; }

    public Discovery()
    {
        Active[id] = this;
        Available = Query(Service,Found,ref cancel);
        if (!Available) Active.TryRemove(id,out _);
    }

    bool Query(string name,Completion callback,ref nint handle)
    {
        var request = new Request { Version = 1, Context = id,
            QueryName = Marshal.StringToHGlobalUni(name), Callback = Marshal.GetFunctionPointerForDelegate(callback) };
        try
        {
            return (callback == Found ? DnsServiceBrowse(ref request,ref handle)
                : DnsServiceResolve(ref request,ref handle)) == 9506; // DNS_REQUEST_PENDING
        }
        finally { Marshal.FreeHGlobal(request.QueryName); }
    }

    static string? Label(nint value)
    {
        var full = Marshal.PtrToStringUni(value)?.TrimEnd('.');
        if (full == null || !full.EndsWith("."+Service,StringComparison.OrdinalIgnoreCase)) return null;
        return full[..^(Service.Length+1)];
    }

    static void Browse(uint status,nint context,nint list)
    {
        try
        {
            if (status != 0 || !Active.TryGetValue(context,out var owner)) return;
            for (var ptr = list; ptr != 0;)
            {
                var record = Marshal.PtrToStructure<Record>(ptr);
                ptr = record.Next;
                if (record.Type != 12 || Label(record.Target) is not {} label) continue;
                if (record.Ttl == 0)
                {
                    owner.visible.TryRemove(label,out _);
                    owner.devices.TryRemove(label,out _);
                    continue;
                }
                owner.visible[label] = 0;
                nint handle = 0;
                owner.Query(Marshal.PtrToStringUni(record.Target)!,Resolved,ref handle);
            }
        }
        finally { if (list != 0) DnsFree(list,1); }
    }

    static void Resolve(uint status,nint context,nint pointer)
    {
        if (pointer == 0) return;
        try
        {
            if (status != 0 || !Active.TryGetValue(context,out var owner)) return;
            var instance = Marshal.PtrToStructure<Instance>(pointer);
            if (instance.Port != 8687 || Label(instance.Name) is not {} label || !owner.visible.ContainsKey(label)) return;
            IPAddress address;
            if (instance.IPv4 != 0) address = new IPAddress((uint)Marshal.ReadInt32(instance.IPv4));
            else if (instance.IPv6 != 0)
            {
                var bytes = new byte[16];
                Marshal.Copy(instance.IPv6,bytes,0,bytes.Length);
                address = new IPAddress(bytes,instance.Interface);
            }
            else return;
            if (Projector.Local(address)) owner.devices[label] = address;
        }
        finally { DnsServiceFreeInstance(pointer); }
    }

    public void Dispose()
    {
        if (Active.TryRemove(id,out _)) DnsServiceBrowseCancel(ref cancel);
    }
}
