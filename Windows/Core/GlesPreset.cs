using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace MusicSync;

// MilkDropCore translates both HLSL passes for the receiver's GLES backend.
// Only the receiver can link a native program for its particular GPU.
internal static class GlesPreset
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int Compile(IntPtr context,int pass,IntPtr source);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate ulong Texture(IntPtr context,int pass,int slot,IntPtr name);
    [StructLayout(LayoutKind.Sequential)]
    struct Compiler { public IntPtr Context, Shader, Sampler; }

    [DllImport("MilkDropCore",CallingConvention=CallingConvention.Cdecl)]
    static extern IntPtr md_compile(byte[] source,int length,int backend,ref Compiler compiler);
    [DllImport("MilkDropCore",CallingConvention=CallingConvention.Cdecl)]
    static extern void md_release_preset(IntPtr preset);

    // The warp and comp shaders in GLES, and the textures that each one reads. Null if this computer cannot translate them.
    internal static (string[] Stages,List<string>[] Textures)? Translate(PresetAsset original)
    {
        if (!OperatingSystem.IsWindows()) return null;
        int n = BinaryPrimitives.ReadInt32BigEndian(original.Bytes);
        if (n < 1 || n > original.Bytes.Length-4) return null;
        var source = original.Bytes[4..(4+n)];
        string[] stages = ["",""];
        List<string>[] textures = [[],[]];
        Compile shader = (_,pass,text) =>
        {
            if ((uint)pass > 1) return 0;
            stages[pass] = Marshal.PtrToStringUTF8(text) ?? "";
            return 1;
        };
        Texture sampler = (_,pass,slot,name) =>
        {
            if ((uint)pass <= 1) textures[pass].Add(Marshal.PtrToStringUTF8(name) ?? "");
            return (1UL<<32)|1;
        };
        var compiler = new Compiler { Shader = Marshal.GetFunctionPointerForDelegate(shader),
            Sampler = Marshal.GetFunctionPointerForDelegate(sampler) };
        try
        {
            var preset = md_compile(source,n,2,ref compiler);
            if (preset == IntPtr.Zero) return null;
            md_release_preset(preset);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        { return null; }
        finally { GC.KeepAlive(shader); GC.KeepAlive(sampler); }
        return (stages,textures);
    }

    internal static PresetAsset Prepare(PresetAsset original)
    {
        if (Translate(original) is not var (stages,textures)) return original;
        int n = BinaryPrimitives.ReadInt32BigEndian(original.Bytes);
        using var packet = new MemoryStream();
        packet.Write(new byte[4]);
        packet.Write("MSG1"u8);
        packet.WriteByte(0);
        var length = new byte[4];
        for (int i=0;i<2;i++)
        {
            string glsl = stages[i];
            var bytes = Encoding.UTF8.GetBytes(glsl);
            if (!glsl.StartsWith("#version 300 es",StringComparison.Ordinal) ||
                bytes.Length > 524288 || textures[i].Count > 16) return original;
            BinaryPrimitives.WriteInt32BigEndian(length,bytes.Length);
            packet.Write(length);
            packet.Write(bytes);
            byte blur = 0;
            for (byte level=1;level<=3;level++)
                if (glsl.Contains($"md_tex{level}_",StringComparison.Ordinal)) blur = level;
            packet.WriteByte(blur);
            packet.WriteByte((byte)textures[i].Count);
            foreach (var name in textures[i])
            {
                if (name.Length is < 1 or > 80 || name.Any(c => !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '_'))
                    return original;
                packet.WriteByte((byte)name.Length);
                packet.Write(Encoding.ASCII.GetBytes(name));
            }
        }
        int size = checked((int)packet.Length-4+n);
        if (size > 1048576 || original.Bytes.Length + size-n > 2097152) return original;
        packet.Write(original.Bytes.AsSpan(4));
        var payload = packet.ToArray();
        BinaryPrimitives.WriteInt32BigEndian(payload,size);
        return new(Convert.ToHexStringLower(SHA256.HashData(payload)),payload);
    }
}
