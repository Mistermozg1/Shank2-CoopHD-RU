using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

// Minimal binary patch: only the bytes that differ between the original file and the patched one.
// Format "S2BP": magic, u32 version 1, 32-byte SHA256 of the source, 32-byte SHA256 of the result,
// u32 result length, u32 record count, records (u32 offset, u32 length, bytes). Bytes of the result
// not covered by a record are copied from the source (offsets past the source end are always covered).
public static class BinPatch
{
    static byte[] Sha(byte[] b) { using (var h = SHA256.Create()) return h.ComputeHash(b); }
    public static string Hex(byte[] b) { return BitConverter.ToString(b).Replace("-", ""); }

    public static int Make(string src, string dst, string outFile)
    {
        byte[] a = File.ReadAllBytes(src), b = File.ReadAllBytes(dst);
        var recs = new List<int[]>();
        int i = 0;
        while (i < b.Length)
        {
            if (i < a.Length && a[i] == b[i]) { i++; continue; }
            int s = i, same = 0;
            while (i < b.Length)
            {
                bool eq = i < a.Length && a[i] == b[i];
                i++;
                if (eq) { if (++same >= 16) break; } else same = 0;
            }
            recs.Add(new[] { s, i - same - s });
        }
        using (var w = new BinaryWriter(File.Create(outFile)))
        {
            w.Write(new[] { (byte)'S', (byte)'2', (byte)'B', (byte)'P' }); w.Write(1);
            w.Write(Sha(a)); w.Write(Sha(b)); w.Write(b.Length); w.Write(recs.Count);
            foreach (var r in recs) { w.Write(r[0]); w.Write(r[1]); w.Write(b, r[0], r[1]); }
        }
        return recs.Count;
    }

    // returns "" on success, otherwise the reason
    public static string Apply(string src, string patch, string outFile)
    {
        byte[] a = File.ReadAllBytes(src);
        using (var r = new BinaryReader(File.OpenRead(patch)))
        {
            var magic = r.ReadBytes(4);
            if (magic[0] != 'S' || magic[1] != '2' || magic[2] != 'B' || magic[3] != 'P' || r.ReadInt32() != 1) return "bad patch file";
            byte[] hs = r.ReadBytes(32), hd = r.ReadBytes(32);
            if (Hex(Sha(a)) != Hex(hs)) return "source SHA256 " + Hex(Sha(a)) + " does not match the expected " + Hex(hs);
            int len = r.ReadInt32(), n = r.ReadInt32();
            var b = new byte[len]; Array.Copy(a, b, Math.Min(a.Length, len));
            for (int k = 0; k < n; k++) { int off = r.ReadInt32(), l = r.ReadInt32(); r.Read(b, off, l); }
            if (Hex(Sha(b)) != Hex(hd)) return "result SHA256 mismatch";
            File.WriteAllBytes(outFile, b);
        }
        return "";
    }
}
