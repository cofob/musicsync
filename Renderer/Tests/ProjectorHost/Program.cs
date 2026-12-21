// Outbound fixture. adb forward maps a loopback port to Android TCP 8687.
using MusicSync;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var csr = new CertificateRequest("CN=MusicSync Projector Test",key,HashAlgorithmName.SHA256);
using var created = csr.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddDays(1));
var cert = X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx),null,X509KeyStorageFlags.UserKeySet);
var root = Directory.CreateTempSubdirectory("ms-projector-").FullName;
try
{
    await using var server = new Projector(cert);
    using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
    int reports = 0, failures = 0;
    server.PresetPerformance += (_,failed,metrics) => {
        if (failed) Interlocked.Increment(ref failures);
        Interlocked.Increment(ref reports);
        Console.WriteLine($"Performance {metrics} {(failed ? "overload" : "ok")}");
    };
    server.Start("127.0.0.1",port:args.Length > 0 ? int.Parse(args[0]) : 8687);
    while (server.Code == "") await Task.Delay(100,timeout.Token);
    Console.WriteLine($"Check {server.Code} on Android and allow. Type the same code here to proceed.");
    if (!string.Equals(Console.ReadLine(),server.Code,StringComparison.OrdinalIgnoreCase)) return 1;
    while (!server.CanConfirm) await Task.Delay(100,timeout.Token);
    server.Confirm();
    while (!server.Connected) await Task.Delay(100,timeout.Token);
    var files = Directory.GetFiles("Sources/MilkDropKit/Resources/Presets","*.milk").Order(StringComparer.Ordinal).ToArray();
    var audio = new float[1764];
    long stamp = 0;
    using var tick = new PeriodicTimer(TimeSpan.FromMilliseconds(20));
    async Task Play(string path, int profile, int seconds, bool limit,string style = "milkdrop",string title = "")
    {
        var asset = style == "milkdrop" ? PresetAsset.Load(path,root,File.ReadAllBytes) : null;
        server.State = new(true,title,style,profile,Audio:true,Volume:0,Asset:asset,Limit:limit,Blend:.75,
            CaptionSeconds:title.Length == 0 ? 4 : 6.25,Palette:style == "scope" ? 1 : 0);
        Console.WriteLine($"Play {style} {Path.GetFileName(path)} {profile}");
        for (int i = 0; i < 50*seconds; ++i)
        {
            await tick.WaitForNextTickAsync(timeout.Token);
            if (!server.Connected) throw new Exception("Receiver disconnected");
            for (int j=0; j<882; ++j)
            {
                double t = stamp / 48000.0 + j / 44100.0;
                audio[2*j] = (float)(.45*Math.Sin(440*t)+.18*Math.Sin(5100*t));
                audio[2*j+1] = (float)(.4*Math.Sin(460*t)*Math.Cos(3*t)+.08*Math.Sin(21000*t));
            }
            // Vary delivery time without moving the presentation deadline.
            long deadline = Projector.Clock + 160;
            if (i % 3 != 0) await Task.Delay((i % 3)*5,timeout.Token);
            server.Push(audio,stamp,deadline);
            stamp += 960;
        }
    }
    await Play("Renderer/Tests/Corners.milk",5,12,false);
    await Play(files[0],3,12,true,title:"MusicSync - The Evening Sky");
    await Play(files[50],2,10,false);
    server.State = new();
    await Task.Delay(1200,timeout.Token);
    await Play(files[100],5,10,true);
    await Play("",5,8,true,"scope");
    await Play("",5,8,true,"spectrum");
    // Four colored quadrants verify that a named PNG travels in the asset
    // and is sampled on the Android GL thread with the expected orientation.
    File.WriteAllBytes(Path.Combine(root,"probe.png"),Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAAFklEQVR4nGP4oCHHtcCIgWvBszyjSwAgcAUVWufo1wAAAABJRU5ErkJggg=="));
    string quad = Path.Combine(root,"texture.milk");
    File.WriteAllText(quad,"""
        MILKDROP_PRESET_VERSION=201
        PSVERSION=2
        [preset00]
        comp_1=`sampler sampler_pc_probe;
        comp_2=`shader_body {
        comp_3=`    ret = tex2D(sampler_pc_probe, uv_orig).rgb;
        comp_4=`}
        """);
    await Play(quad,5,8,false);
    bool audible = server.Audible;
    string timing = server.Timing;
    server.State = new();
    await Task.Delay(500,timeout.Token);
    Console.WriteLine($"{reports} performance reports, {failures} failed or slow");
    Console.WriteLine($"Timing {timing}, audio acknowledged {audible}");
    if (reports < 4 || failures > 0 || !server.Synchronized || !timing.Contains("skew") || !audible) return 1;
    return 0;
}
finally { Directory.Delete(root,true); }
