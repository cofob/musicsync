using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace MusicSync;

// Keep the native DNS-SD request alive through completion, even if the
// projector is switched off before registration finishes.
sealed class Discovery : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    struct Request
    {
        public uint Version, InterfaceIndex;
        public nint Instance, Callback, Context, Credentials;
        public int Unicast;
    }

    delegate void Completion(uint status,nint context,nint instance);
    static readonly Completion Completed = Complete;
    [DllImport("dnsapi", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern nint DnsServiceConstructInstance(string service,string host,ref uint address,nint ipv6,
        ushort port,ushort priority,ushort weight,uint count,nint keys,nint values);
    [DllImport("dnsapi")] static extern void DnsServiceFreeInstance(nint instance);
    [DllImport("dnsapi")] static extern uint DnsServiceRegister(nint request,nint cancel);
    [DllImport("dnsapi")] static extern uint DnsServiceDeRegister(nint request,nint cancel);

    readonly object gate = new();
    nint request;
    bool registered, stopping, disposed;
    public Discovery(IPAddress ip)
    {
        var adapter = NetworkInterface.GetAllNetworkInterfaces().Select(n => n.GetIPProperties())
            .FirstOrDefault(p => p.UnicastAddresses.Any(u => u.Address.Equals(ip)));
        if (adapter?.GetIPv4Properties() is not {} settings) return;
        uint address = BitConverter.ToUInt32(ip.GetAddressBytes());
        string host = Environment.MachineName;
        var instance = DnsServiceConstructInstance($"MusicSync-{host}._msprojector._tcp.local.",
            host+".local.",ref address,0,8687,0,0,0,0,0);
        if (instance == 0) return;
        var data = new Request {
            Version = 1, InterfaceIndex = (uint)settings.Index, Instance = instance,
            Callback = Marshal.GetFunctionPointerForDelegate(Completed), Context = GCHandle.ToIntPtr(GCHandle.Alloc(this))
        };
        request = Marshal.AllocHGlobal(Marshal.SizeOf<Request>());
        Marshal.StructureToPtr(data,request,false);
        if (DnsServiceRegister(request,0) != 9506) Release();
    }

    static void Complete(uint status,nint context,nint instance)
    {
        var owner = (Discovery)GCHandle.FromIntPtr(context).Target!;
        lock (owner.gate)
        {
            var data = Marshal.PtrToStructure<Request>(owner.request);
            if (instance != 0 && instance != data.Instance)
            {
                DnsServiceFreeInstance(data.Instance);
                data.Instance = instance;
                Marshal.StructureToPtr(data,owner.request,false);
            }
            if (owner.stopping || status != 0) owner.Release();
            else
            {
                owner.registered = true;
                if (owner.disposed) owner.Dispose();
            }
        }
    }

    void Release()
    {
        var data = Marshal.PtrToStructure<Request>(request);
        DnsServiceFreeInstance(data.Instance);
        GCHandle.FromIntPtr(data.Context).Free();
        Marshal.FreeHGlobal(request);
        request = 0;
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            if (!registered || stopping || request == 0) return;
            stopping = true;
            if (DnsServiceDeRegister(request,0) != 9506) Release();
        }
    }
}
