// The compiler for original-shaders.py. It must be a 32-bit program, as MilkDrop is, because the results differ:
//     csc /platform:x86 /optimize original-shaders.cs
// In: for each shader its key (8 bytes), profile (8), length (4) and text. Out: key, length (0: rejected), code.
using System; using System.IO; using System.Runtime.InteropServices; using System.Text; using System.Threading.Tasks;
class Program {
    [DllImport("d3dx9_36.dll", CharSet = CharSet.Ansi)]
    static extern int D3DXCompileShader(byte[] text, int length, IntPtr defines, IntPtr include, string function, string profile,
                                        uint flags, out IntPtr code, out IntPtr errors, IntPtr table);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate IntPtr Pointer(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int Number(IntPtr self);
    static T Method<T>(IntPtr o, int n) {
        return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(o), n * IntPtr.Size), typeof(T));
    }
    static byte[] Take(IntPtr blob) {
        if (blob == IntPtr.Zero) return new byte[0];
        var bytes = new byte[Method<Number>(blob, 4)(blob)];
        Marshal.Copy(Method<Pointer>(blob, 3)(blob), bytes, 0, bytes.Length);
        Method<Number>(blob, 2)(blob);
        return bytes;
    }
    // D3DXSHADER_USE_LEGACY_D3DX9_31_DLL, as MilkDrop.
    const uint Legacy = 1u << 16;
    static byte[] Compile(byte[] text, string profile) {
        IntPtr code, errors;
        int result = D3DXCompileShader(text, text.Length, IntPtr.Zero, IntPtr.Zero, "PS", profile, Legacy, out code, out errors, IntPtr.Zero);
        Take(errors);
        var bytes = Take(code);
        if (result == 0) return bytes;
        return profile == "ps_2_a" ? Compile(text, "ps_2_b") : new byte[0];
    }
    static void Main(string[] a) {
        var jobs = new System.Collections.Generic.List<Tuple<ulong, string, byte[]>>();
        using (var r = new BinaryReader(File.OpenRead(a[0])))
            while (r.BaseStream.Position < r.BaseStream.Length) {
                ulong key = r.ReadUInt64(); string profile = Encoding.ASCII.GetString(r.ReadBytes(8)).TrimEnd('\0');
                jobs.Add(Tuple.Create(key, profile, r.ReadBytes(r.ReadInt32())));
            }
        var codes = new byte[jobs.Count][];
        Parallel.For(0, jobs.Count, new ParallelOptions { MaxDegreeOfParallelism = 6 }, i => codes[i] = Compile(jobs[i].Item3, jobs[i].Item2));
        using (var w = new BinaryWriter(File.Create(a[1])))
            for (int i = 0; i < codes.Length; i++) { w.Write(jobs[i].Item1); w.Write(codes[i].Length); w.Write(codes[i]); }
    }
}
