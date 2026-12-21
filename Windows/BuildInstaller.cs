#:property PublishAot=false
// Generate an exact file list for both installation and removal. Wildcard
// removal could erase files a user saved next to the executable.
using System.Diagnostics;
using System.Text;
using System.Xml.Linq;

if (args.Length != 3)
    throw new ArgumentException("Expected the published folder, destination (.exe or .msi) and compiler (makensis or wix).");

var source = Path.GetFullPath(args[0]);
var destination = Path.GetFullPath(args[1]);
var build = Path.GetDirectoryName(destination)!;
var relative = Path.GetRelativePath(source,destination);
if (!relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal) && !Path.IsPathRooted(relative))
    throw new ArgumentException("The installer must be outside the published folder.");
Directory.CreateDirectory(build);
var files = Directory.EnumerateFiles(source,"*",SearchOption.AllDirectories)
    .Where(f => !f.EndsWith(".pdb",StringComparison.OrdinalIgnoreCase) && Path.GetFileName(f) != "AppxManifest.xml")
    .ToDictionary(f => Path.GetRelativePath(source,f).Replace('/','\\'),f => f,StringComparer.OrdinalIgnoreCase);
foreach (var name in new[] { "MusicSync.exe","MusicSync.dll","MusicSyncCore.dll","MilkDropCore.dll",
    "MusicSyncVisualizer.dll","Microsoft.UI.Xaml.dll","swiftCore.dll","coreclr.dll","MusicSync.pri",
    "LICENSE.txt","icon.png","swift-crypto-LICENSE.txt","swift-crypto-NOTICE.txt",@"Presets\LICENSE.txt" })
    if (!files.ContainsKey(name)) throw new InvalidDataException("Missing package file "+name);
if (files.ContainsKey("ffmpeg.exe") && !files.ContainsKey("FFmpeg-LICENSE.txt"))
    throw new InvalidDataException("Provide the FFmpeg license with the bundled executable.");

// ICO accepts the original 256x256 PNG directly, without resampling.
var image = File.ReadAllBytes(files["icon.png"]);
var stage = Directory.CreateDirectory(Path.Combine(build,"installer-"+Guid.NewGuid().ToString("N"))).FullName;
var icon = Path.Combine(stage,"MusicSync.ico");
using (var writer = new BinaryWriter(File.Create(icon)))
{
    writer.Write(new byte[] { 0,0,1,0,1,0,0,0,0,0,1,0,32,0 });
    writer.Write(image.Length);
    writer.Write(22);
    writer.Write(image);
}
files.Add("MusicSync.ico",icon);

string Quote(string path)
{
    if (path.IndexOfAny(['"','\r','\n']) != -1) throw new InvalidDataException("Invalid package path");
    return path.Replace("$","$$");
}

var identity = XDocument.Load("Windows/AppxManifest.xml").Root!.Elements().Single(node => node.Name.LocalName == "Identity");
var version = Version.Parse(identity.Attribute("Version")!.Value);
var start = new ProcessStartInfo(args[2]) { UseShellExecute = false };
var groups = files.OrderBy(p => p.Key,StringComparer.OrdinalIgnoreCase)
    .ToLookup(p => p.Key.Contains('\\') ? p.Key[..p.Key.LastIndexOf('\\')] : "",StringComparer.OrdinalIgnoreCase);
if (destination.EndsWith(".msi",StringComparison.OrdinalIgnoreCase))
    ConfigureMsi();
else if (destination.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))
    ConfigureExe();
else
    throw new ArgumentException("Expected an EXE or MSI destination.");
using var compiler = Process.Start(start)!;
compiler.WaitForExit();
if (compiler.ExitCode != 0) return compiler.ExitCode;
Console.WriteLine($"Packaged {files.Count:N0} files into {destination}");
Directory.Delete(stage,true);
return 0;

void ConfigureExe()
{
    var install = new StringBuilder();
    var remove = new StringBuilder();
    var folders = new HashSet<string>();
    long bytes = 0;
    foreach (var group in groups)
    {
        var parent = group.Key;
        install.AppendLine($"  SetOutPath \"$INSTDIR{(parent.Length == 0 ? "" : "\\"+Quote(parent))}\"");
        while (parent.Length > 0 && folders.Add(parent))
            parent = parent.Contains('\\') ? parent[..parent.LastIndexOf('\\')] : "";
        foreach (var (name,file) in group)
        {
            bytes += new FileInfo(file).Length;
            install.AppendLine($"  File \"{Quote(file)}\"");
            remove.AppendLine($"  Delete \"$INSTDIR\\{Quote(name)}\"");
        }
    }
    foreach (var dir in folders.OrderByDescending(s => s.Length))
        remove.AppendLine($"  RMDir \"$INSTDIR\\{Quote(dir)}\"");

    var manifest = Path.Combine(stage,"payload.nsh");
    File.WriteAllText(manifest,
        $"!define APP_VERSION \"{version}\"\n!define APP_KB {(bytes+1023)/1024}\n"+
        $"!define APP_ICON \"{Quote(icon)}\"\n!define OUTPUT_FILE \"{Quote(destination)}\"\n"+
        $"!macro InstallFiles\n{install}!macroend\n!macro RemoveFiles\n{remove}!macroend\n",Encoding.UTF8);

    var option = OperatingSystem.IsWindows() ? "/" : "-";
    start.ArgumentList.Add(option+"V2");
    start.ArgumentList.Add(option+"DPAYLOAD="+manifest);
    start.ArgumentList.Add(Path.GetFullPath("Windows/Installer.nsi"));
}

void ConfigureMsi()
{
    XNamespace w = "http://wixtoolset.org/schemas/v4/wxs";
    var root = new XElement(w+"DirectoryRef",new XAttribute("Id","INSTALLFOLDER"));
    var payload = new XElement(w+"ComponentGroup",new XAttribute("Id","Payload"));
    var directories = new Dictionary<string,XElement>(StringComparer.OrdinalIgnoreCase) { [""] = root };
    // A folder is one deployment unit, with a stable component identity across
    // releases and an HKCU key path for the per-user Windows Installer package.
    static Guid Identity(string folder) => new(System.Security.Cryptography.SHA256.HashData(
        Encoding.UTF8.GetBytes("dev.cofob.MusicSync/Windows/"+folder.ToUpperInvariant())).AsSpan(0,16));

    XElement DirectoryNode(string name)
    {
        if (directories.TryGetValue(name,out var node)) return node;
        int split = name.LastIndexOf('\\');
        var parent = DirectoryNode(split < 0 ? "" : name[..split]);
        node = new XElement(w+"Directory",new XAttribute("Id","D"+Identity(name).ToString("N")),
            new XAttribute("Name",name[(split+1)..]));
        parent.Add(node);
        return directories[name] = node;
    }
    foreach (var group in groups) DirectoryNode(group.Key);
    foreach (var (name,folder) in directories)
    {
        var guid = Identity(name);
        string id = "C"+guid.ToString("N");
        payload.Add(new XElement(w+"ComponentRef",new XAttribute("Id",id)));
        var component = new XElement(w+"Component",new XAttribute("Id",id),new XAttribute("Guid",guid),
            new XElement(w+"RegistryValue",new XAttribute("Root","HKCU"),
                new XAttribute("Key",@"Software\cofob.dev\MusicSync\Installer"),
                new XAttribute("Name",id),new XAttribute("Value","1"),new XAttribute("Type","integer"),
                new XAttribute("KeyPath","yes")),
            new XElement(w+"RemoveFolder",new XAttribute("Id","R"+id),new XAttribute("On","uninstall")));
        folder.Add(component);
        foreach (var (path,file) in groups[name])
            component.Add(new XElement(w+"File",new XAttribute("Id","F"+Identity(path).ToString("N")),
                new XAttribute("Source",file.Replace("$(","$$("))));
    }
    var manifest = Path.Combine(stage,"payload.wxs");
    new XDocument(new XElement(w+"Wix",new XElement(w+"Fragment",root,payload))).Save(manifest);
    var license = Path.Combine(stage,"License.rtf");
    var text = new StringBuilder(@"{\rtf1\ansi\deff0{\fonttbl{\f0 Segoe UI;}}\f0\fs18 ");
    foreach (var c in File.ReadAllText(files["LICENSE.txt"]))
        text.Append(c switch {
            '\r' => "", '\n' => "\\par\n", '\\' or '{' or '}' => "\\"+c,
            > '\x7f' => "\\u"+(short)c+"?", _ => c.ToString()
        });
    File.WriteAllText(license,text.Append('}').ToString(),Encoding.ASCII);
    foreach (var argument in new[] { "build","-arch","x64","-ext","WixToolset.UI.wixext",
        "-d","Version="+version,"-d","Icon="+icon,"-d","License="+license,
        "-intermediateFolder",stage,"-pdbtype","none","-o",destination,"Windows/Installer.wxs",manifest })
        start.ArgumentList.Add(argument);
}
