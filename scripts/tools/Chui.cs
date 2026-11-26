using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

// Parser for Klei .chui UI layout files (Shank 2 PC). Format inferred from the files:
//   file  = u32 version(2), u32 templateCount, templateCount x node, node(root)
//   node  = u32 type, str name, f32 x,y,w,h, u32 (0), u32 (-1), u8 visible, payload
//   str   = u8 len, bytes (no terminator)
//   0x0E group    : u32 childCount, childCount x node
//   0x10 instance : str templateName
//   0x04 label    : str text, u32, u32, u32, u32 color, str font, f32 size
//   0x0A image    : u8, u32 n, n x (str state, str texture, u32 color)
public class ChuiNode
{
    public int Type, Start, End, NameOff, PosOff, CountOff = -1; public string Name; public List<ChuiNode> Kids = new List<ChuiNode>(); public string Extra = "";
}
public static class Chui
{
    static byte[] b; static int p;
    public static List<string> Trace = new List<string>();
    static int U32() { int v = BitConverter.ToInt32(b, p); p += 4; return v; }
    static string Str() { int n = b[p++]; string s = Encoding.GetEncoding(28591).GetString(b, p, n); p += n; return s; }
    public static ChuiNode Node()
    {
        var n = new ChuiNode(); n.Start = p; n.Type = U32(); n.NameOff = p; n.Name = Str(); n.PosOff = p;
        Trace.Add(string.Format("0x{0:X} type 0x{1:X} '{2}'", n.Start, n.Type, n.Name)); if (Trace.Count > 40) Trace.RemoveAt(0);
        float x = BitConverter.ToSingle(b, p), y = BitConverter.ToSingle(b, p + 4); p += 16;
        p += 8; p += 1;
        n.Extra = string.Format("x={0:0.###} y={1:0.###}", x, y);
        switch (n.Type)
        {
            case 0x0E: n.CountOff = p; int c = U32(); for (int i = 0; i < c; i++) n.Kids.Add(Node()); break;
            case 0x10: n.Extra += " tpl=" + Str(); break;
            case 0x04: n.Extra += " text=" + Str(); p += 16; Str(); p += 4; break;
            case 0x0A: case 0x08: p += 1; int k = U32(); for (int i = 0; i < k; i++) { Str(); Str(); p += 4; } break;   // image / progress bar
            case 0x0F: p += 4; n.Extra += " anim=" + Str(); break;                                                    // anim widget: u32 hash, str anim
            default: throw new Exception(string.Format("unknown node type 0x{0:X} '{1}' at 0x{2:X}", n.Type, n.Name, n.Start));
        }
        n.End = p; return n;
    }
    public static int RootCountOff;
    public static List<ChuiNode> Parse(byte[] data, out int templateCountOff)
    {
        b = data; p = 0; var list = new List<ChuiNode>();
        U32(); templateCountOff = p; int t = U32();
        for (int i = 0; i < t; i++) list.Add(Node());
        RootCountOff = p; int r = U32();                 // u32 root node count, then root nodes
        for (int i = 0; i < r; i++) list.Add(Node());
        if (p != b.Length) throw new Exception(string.Format("trailing bytes at 0x{0:X} of 0x{1:X}", p, b.Length));
        return list;
    }
    public static string Dump(List<ChuiNode> nodes, int maxDepth)
    {
        var sb = new StringBuilder(); foreach (var n in nodes) Dump(sb, n, 0, maxDepth); return sb.ToString();
    }
    static void Dump(StringBuilder sb, ChuiNode n, int d, int maxDepth)
    {
        sb.AppendFormat("{0}{1:X2} '{2}' [{3:X}-{4:X}] {5}{6}\n", new string(' ', d * 2), n.Type, n.Name, n.Start, n.End, n.Extra, n.Kids.Count > 0 ? " kids=" + n.Kids.Count : "");
        if (d < maxDepth) foreach (var k in n.Kids) Dump(sb, k, d + 1, maxDepth);
    }
    public static ChuiNode Find(List<ChuiNode> nodes, string name, out ChuiNode parent)
    {
        parent = null;
        foreach (var n in nodes) { var r = Find(n, name, null, out parent); if (r != null) return r; }
        return null;
    }
    static ChuiNode Find(ChuiNode n, string name, ChuiNode par, out ChuiNode parent)
    {
        if (n.Name == name) { parent = par; return n; }
        foreach (var k in n.Kids) { var r = Find(k, name, n, out parent); if (r != null) return r; }
        parent = null; return null;
    }
}
