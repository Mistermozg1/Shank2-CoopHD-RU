using System;
using System.Collections.Generic;
using System.Text;

// Image nodes (type 0x0A) of a .chui: u32 type, str name, f32 x,y,w,h, u32 0, u32 -1, u8 visible, u8 ?, u32 n,
// n x (str state, str texture, u32 colour). Finds them by scanning (works on files with node types Chui.cs can't parse).
public class ChuiImage { public int Start, CountOff, ListEnd; public string Name; public List<string[]> States = new List<string[]>(); }
public static class ChuiImg
{
    static readonly Encoding E = Encoding.GetEncoding(28591);
    static bool Str(byte[] b, ref int p, out string s)
    {
        s = null; if (p >= b.Length) return false; int n = b[p]; if (p + 1 + n > b.Length) return false;
        for (int i = 0; i < n; i++) { byte c = b[p + 1 + i]; if (c < 0x20 || c > 0x7E) return false; }
        s = E.GetString(b, p + 1, n); p += 1 + n; return true;
    }
    public static List<ChuiImage> Find(byte[] b)
    {
        var res = new List<ChuiImage>();
        for (int i = 0; i + 40 < b.Length; i++)
        {
            if (BitConverter.ToInt32(b, i) != 0x0A) continue;
            int p = i + 4; string name; if (!Str(b, ref p, out name) || name.Length == 0) continue;
            p += 16; if (p + 9 > b.Length || BitConverter.ToInt32(b, p) != 0 || BitConverter.ToInt32(b, p + 4) != -1) continue;
            p += 9; p += 1; if (p + 4 > b.Length) continue;
            int cnt = BitConverter.ToInt32(b, p); if (cnt < 0 || cnt > 200) continue;
            var img = new ChuiImage { Start = i, Name = name, CountOff = p }; p += 4; bool ok = true;
            for (int k = 0; k < cnt; k++)
            {
                string st, tx; if (!Str(b, ref p, out st) || !Str(b, ref p, out tx) || p + 4 > b.Length) { ok = false; break; }
                img.States.Add(new[] { st, tx }); p += 4;
            }
            if (!ok) continue;
            img.ListEnd = p; res.Add(img);
        }
        return res;
    }
    // insert a state entry (state, texture, colour) at the end of an image's list; returns the new file bytes
    public static byte[] AddState(byte[] b, ChuiImage img, string state, string tex, uint colour)
    {
        var add = new List<byte>(); add.Add((byte)state.Length); add.AddRange(E.GetBytes(state)); add.Add((byte)tex.Length); add.AddRange(E.GetBytes(tex)); add.AddRange(BitConverter.GetBytes(colour));
        var nb = new byte[b.Length + add.Count];
        Array.Copy(b, 0, nb, 0, img.ListEnd); add.CopyTo(nb, img.ListEnd); Array.Copy(b, img.ListEnd, nb, img.ListEnd + add.Count, b.Length - img.ListEnd);
        BitConverter.GetBytes(img.States.Count + 1).CopyTo(nb, img.CountOff);
        return nb;
    }
}
