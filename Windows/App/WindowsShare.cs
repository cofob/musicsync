using System.Runtime.InteropServices;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

namespace MusicSync;

// IDataTransferManagerInterop is the Win32 entry point for the Windows share
// sheet. Bind the manager to the actual WinUI HWND for packaged and portable runs.
sealed class WindowsShare
{
    [ComImport,Guid("3A3DCD6C-3EAB-43DC-BCDE-45671CE800C8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShareWindow
    {
        nint GetForWindow(nint hwnd,in Guid iid);
        void ShowShareUIForWindow(nint hwnd);
    }

    [DllImport("combase.dll",CharSet = CharSet.Unicode,ExactSpelling = true)]
    static extern int WindowsCreateString(string text,int length,out nint value);
    [DllImport("combase.dll")]
    static extern int WindowsDeleteString(nint value);
    [DllImport("combase.dll")]
    static extern int RoGetActivationFactory(nint name,in Guid iid,[MarshalAs(UnmanagedType.Interface)] out IShareWindow factory);

    readonly nint hwnd;
    readonly DataTransferManager manager;
    readonly IShareWindow factory;
    DataPackage? current;

    public WindowsShare(Microsoft.UI.Xaml.Window window)
    {
        hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        const string name = "Windows.ApplicationModel.DataTransfer.DataTransferManager";
        Marshal.ThrowExceptionForHR(WindowsCreateString(name,name.Length,out var value));
        try { Marshal.ThrowExceptionForHR(RoGetActivationFactory(value,typeof(IShareWindow).GUID,out factory)); }
        finally { WindowsDeleteString(value); }
        var raw = factory.GetForWindow(hwnd,new Guid("a5caee9b-8708-49d1-8d36-67d25a8da00c"));
        try { manager = WinRT.MarshalInterface<DataTransferManager>.FromAbi(raw); }
        finally { Marshal.Release(raw); }
        manager.DataRequested += Provide;
    }

    void Provide(DataTransferManager sender,DataRequestedEventArgs args)
    {
        if (current == null) args.Request.FailWithDisplayText("Choose music to share.");
        else args.Request.Data = current;
        current = null;
    }

    public void Show(DataPackage package)
    {
        if (Smoke.Enabled) throw new InvalidOperationException("Sharing is disabled during tests.");
        current = package;
        try { factory.ShowShareUIForWindow(hwnd); }
        catch { current = null; throw; }
    }

    public void Close()
    {
        current = null;
        manager.DataRequested -= Provide;
    }

    public static DataPackage Link(string title,Uri url)
    {
        var data = new DataPackage();
        data.Properties.Title = title;
        data.SetText(title+Environment.NewLine+url.AbsoluteUri);
        if (url.Scheme is "http" or "https") data.SetWebLink(url);
        else data.SetApplicationLink(url);
        return data;
    }

    public static async Task<DataPackage> Files(string title,string[] files)
    {
        var data = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
        data.Properties.Title = title;
        var entries = new List<IStorageItem>();
        foreach (var file in files) entries.Add(await StorageFile.GetFileFromPathAsync(file));
        data.SetStorageItems(entries,true);
        return data;
    }
}
