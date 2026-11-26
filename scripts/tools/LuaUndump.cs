using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

// Minimal Lua 5.1 (x86, 4-byte int/size_t, double numbers) bytecode reader.
// Mode "table": symbolically executes the main chunk (good for data files built from table constructors).
// Mode "dis": disassembles every function with resolved constants.
public static class LuaUndump
{
    public class Proto {
        public string Source; public int Line, LastLine, NUps, NParams, Vararg, MaxStack;
        public uint[] Code; public object[] K; public Proto[] P; public string[] Locals; public string[] Upvals;
    }
    public class Sym { public string E; public Sym(string e){E=e;} public override string ToString(){return E;} }
    public class Tbl { public List<object> Keys = new List<object>(); public Dictionary<object,object> Map = new Dictionary<object,object>(); public SortedDictionary<int,object> Arr = new SortedDictionary<int,object>();
        public void Set(object k, object v){ if (k is double && (double)k == Math.Floor((double)k) && (double)k >= 1 && (double)k < 1e6) { Arr[(int)(double)k]=v; return; } if(!Map.ContainsKey(k)) Keys.Add(k); Map[k]=v; }
        public object Get(object k){ if (k is double && Arr.ContainsKey((int)(double)k)) return Arr[(int)(double)k]; object v; return Map.TryGetValue(k, out v) ? v : new Sym("nil--[[missing]]"); }
    }

    static byte[] b; static int pos;
    static int I(){ int v=BitConverter.ToInt32(b,pos); pos+=4; return v; }
    static string S(){ int n=I(); if(n==0) return null; string s=Encoding.GetEncoding(1252).GetString(b,pos,n-1); pos+=n; return s; }
    static Proto F(){
        var p=new Proto(); p.Source=S(); p.Line=I(); p.LastLine=I(); p.NUps=b[pos++]; p.NParams=b[pos++]; p.Vararg=b[pos++]; p.MaxStack=b[pos++];
        int n=I(); p.Code=new uint[n]; for(int i=0;i<n;i++){p.Code[i]=BitConverter.ToUInt32(b,pos);pos+=4;}
        n=I(); p.K=new object[n]; for(int i=0;i<n;i++){ int t=b[pos++]; if(t==0) p.K[i]=null; else if(t==1) p.K[i]=b[pos++]!=0; else if(t==3){p.K[i]=BitConverter.ToDouble(b,pos);pos+=8;} else if(t==4) p.K[i]=S(); else throw new Exception("bad const type "+t); }
        n=I(); p.P=new Proto[n]; for(int i=0;i<n;i++) p.P[i]=F();
        n=I(); pos+=4*n;
        n=I(); p.Locals=new string[n]; for(int i=0;i<n;i++){ p.Locals[i]=S(); pos+=8; }
        n=I(); p.Upvals=new string[n]; for(int i=0;i<n;i++) p.Upvals[i]=S();
        return p;
    }
    public static Proto Load(string path){ b=File.ReadAllBytes(path); if(b[0]!=0x1B) throw new Exception("not bytecode"); pos=12; return F(); }

    static readonly string[] Ops = {"MOVE","LOADK","LOADBOOL","LOADNIL","GETUPVAL","GETGLOBAL","GETTABLE","SETGLOBAL","SETUPVAL","SETTABLE","NEWTABLE","SELF","ADD","SUB","MUL","DIV","MOD","POW","UNM","NOT","LEN","CONCAT","JMP","EQ","LT","LE","TEST","TESTSET","CALL","TAILCALL","RETURN","FORLOOP","FORPREP","TFORLOOP","SETLIST","CLOSE","CLOSURE","VARARG"};

    public static string Lit(object v){
        if (v==null) return "nil";
        if (v is bool) return ((bool)v)?"true":"false";
        if (v is double) { double d=(double)v; return d==Math.Floor(d)&&Math.Abs(d)<1e15 ? ((long)d).ToString(CultureInfo.InvariantCulture) : d.ToString("R",CultureInfo.InvariantCulture); }
        if (v is string) { string s=(string)v; if (s.Contains("]]")||s.Contains("\n")) return "\""+s.Replace("\\","\\\\").Replace("\"","\\\"").Replace("\n","\\n").Replace("\r","\\r")+"\""; return "\""+s.Replace("\\","\\\\").Replace("\"","\\\"")+"\""; }
        return v.ToString();
    }

    // ---------- disassembler ----------
    public static string Dis(Proto p, string name="main", int depth=0){
        var sb=new StringBuilder(); string ind=new string(' ',depth*2);
        sb.AppendFormat("{0}function {1} (params={2} vararg={3} ups={4} lines {5}-{6})\n",ind,name,p.NParams,p.Vararg,p.NUps,p.Line,p.LastLine);
        if (p.Upvals.Length>0) sb.AppendFormat("{0}  upvals: {1}\n",ind,string.Join(",",p.Upvals));
        if (p.Locals.Length>0) sb.AppendFormat("{0}  locals: {1}\n",ind,string.Join(",",p.Locals));
        for(int pc=0;pc<p.Code.Length;pc++){
            uint i=p.Code[pc]; int op=(int)(i&0x3F), A=(int)((i>>6)&0xFF), C=(int)((i>>14)&0x1FF), B=(int)((i>>23)&0x1FF), Bx=(int)(i>>14), sBx=Bx-131071;
            Func<int,string> RK = x => x>=256 ? "K("+Lit(p.K[x-256])+")" : "R"+x;
            string o=op<Ops.Length?Ops[op]:"OP"+op, a;
            switch(op){
                case 1: a=string.Format("R{0} = {1}",A,Lit(p.K[Bx])); break;
                case 5: a=string.Format("R{0} = _G[{1}]",A,Lit(p.K[Bx])); break;
                case 7: a=string.Format("_G[{1}] = R{0}",A,Lit(p.K[Bx])); break;
                case 4: a=string.Format("R{0} = Up[{1}]",A,B<p.Upvals.Length?p.Upvals[B]:B.ToString()); break;
                case 8: a=string.Format("Up[{1}] = R{0}",A,B<p.Upvals.Length?p.Upvals[B]:B.ToString()); break;
                case 6: a=string.Format("R{0} = R{1}[{2}]",A,B,RK(C)); break;
                case 9: a=string.Format("R{0}[{1}] = {2}",A,RK(B),RK(C)); break;
                case 11: a=string.Format("R{0} = R{1}; R{2} = R{1}[{3}]",A+1,B,A,RK(C)); break;
                case 12: case 13: case 14: case 15: case 16: case 17: a=string.Format("R{0} = {1} {2} {3}",A,RK(B),"+-*/%^"[op-12],RK(C)); break;
                case 23: case 24: case 25: a=string.Format("if ({1} {2} {3}) ~= {0} then pc++",A,RK(B),op==23?"==":op==24?"<":"<=",RK(C)); break;
                case 22: case 32: case 31: a=string.Format("A={0} -> {1}",A,pc+1+sBx); break;
                case 36: a=string.Format("R{0} = closure(F{1})",A,Bx); break;
                case 28: a=string.Format("R{0}..R{1} = R{0}(R{2}..R{3})",A,C==0?"top":(A+C-2).ToString(),A+1,B==0?"top":(A+B-1).ToString()); break;
                default: a=string.Format("A={0} B={1} C={2}",A,B,C); break;
            }
            sb.AppendFormat("{0}  [{1,4}] {2,-9} {3}\n",ind,pc,o,a);
        }
        for(int k=0;k<p.P.Length;k++) sb.Append(Dis(p.P[k], name+".F"+k, depth+1));
        return sb.ToString();
    }

    // ---------- symbolic execution of data chunks ----------
    public static string Table(Proto p){
        var R=new object[p.MaxStack+64]; var G=new Tbl(); var order=new List<string>(); var sb=new StringBuilder();
        int top=0;
        Func<int,object> RK = x => x>=256 ? p.K[x-256] : R[x];
        for(int pc=0;pc<p.Code.Length;pc++){
            uint i=p.Code[pc]; int op=(int)(i&0x3F), A=(int)((i>>6)&0xFF), C=(int)((i>>14)&0x1FF), B=(int)((i>>23)&0x1FF), Bx=(int)(i>>14);
            switch(op){
                case 0: R[A]=R[B]; break;
                case 1: R[A]=p.K[Bx]; break;
                case 2: R[A]=B!=0; if(C!=0) pc++; break;
                case 3: for(int r=A;r<=B;r++) R[r]=null; break;
                case 5: { string n=(string)p.K[Bx]; object v; R[A]= G.Map.TryGetValue(n,out v)? v : new Sym(n); break; }
                case 6: { var t=R[B] as Tbl; object k=RK(C); R[A]= t!=null? t.Get(k) : new Sym(Lit(R[B])+"["+Lit(k)+"]"); break; }
                case 7: { string n=(string)p.K[Bx]; if(!G.Map.ContainsKey(n)) order.Add(n); G.Set(n,R[A]); break; }
                case 9: { var t=R[A] as Tbl; if(t!=null) t.Set(RK(B),RK(C)); else sb.AppendFormat("-- unsupported SETTABLE on {0}\n",Lit(R[A])); break; }
                case 10: R[A]=new Tbl(); break;
                case 18: R[A]= R[B] is double ? (object)(-(double)R[B]) : new Sym("-("+Lit(R[B])+")"); break;
                case 12: case 13: case 14: case 15: { object x=RK(B), y=RK(C); if(x is double && y is double){ double u=(double)x,w=(double)y; R[A]= op==12?u+w:op==13?u-w:op==14?u*w:u/w; } else R[A]=new Sym("("+Lit(x)+" "+"+-*/"[op-12]+" "+Lit(y)+")"); break; }
                case 21: { var parts=new List<string>(); for(int r=B;r<=C;r++) parts.Add(Lit(R[r])); R[A]=new Sym(string.Join(" .. ",parts)); break; }
                case 28: { int nargs = B==0 ? top-A-1 : B-1; var args=new List<string>(); for(int r=A+1;r<=A+nargs;r++) args.Add(Lit(R[r])); var call=new Sym(Lit(R[A])+"("+string.Join(", ",args)+")"); if(C==1) sb.AppendLine(call.E); R[A]=call; top=A+1; break; }
                case 34: { var t=(Tbl)R[A]; int n=B==0? top-A-1 : B; int blk=C; if(blk==0){ blk=(int)p.Code[++pc]; } for(int j=1;j<=n;j++) t.Arr[(blk-1)*50+j]=R[A+j]; break; }
                case 36: R[A]=new Sym("function() --[[F"+Bx+"]] end"); pc+=p.P[Bx].NUps; break;
                case 30: break;
                default: sb.AppendFormat("-- unsupported op {0} at pc {1}\n", op<Ops.Length?Ops[op]:op.ToString(), pc); R[A]=new Sym("<?"+(op<Ops.Length?Ops[op]:op.ToString())+">"); break;
            }
        }
        foreach(var n in order){ sb.Append(n).Append(" = "); Emit(sb,G.Map[n],0); sb.Append("\n\n"); }
        return sb.ToString();
    }
    static bool IsIdent(object k){ var s=k as string; if(s==null||s.Length==0) return false; if(!(char.IsLetter(s[0])||s[0]=='_')) return false; foreach(char c in s) if(!(char.IsLetterOrDigit(c)||c=='_')) return false; return true; }
    static void Emit(StringBuilder sb, object v, int d){
        var t=v as Tbl; if(t==null){ sb.Append(Lit(v)); return; }
        if(t.Keys.Count==0 && t.Arr.Count==0){ sb.Append("{}"); return; }
        string ind=new string('\t',d+1);
        // compact small scalar arrays
        bool simple = t.Keys.Count==0 && t.Arr.Count<=8; foreach(var x in t.Arr.Values) if(x is Tbl) simple=false;
        if (simple){ var parts=new List<string>(); int exp=1; foreach(var kv in t.Arr){ parts.Add(kv.Key==exp? Lit(kv.Value) : "["+kv.Key+"]="+Lit(kv.Value)); exp=kv.Key+1; } sb.Append("{").Append(string.Join(", ",parts)).Append("}"); return; }
        sb.Append("{\n"); int e=1;
        foreach(var kv in t.Arr){ sb.Append(ind); if(kv.Key!=e) sb.Append("["+kv.Key+"] = "); Emit(sb,kv.Value,d+1); sb.Append(",\n"); e=kv.Key+1; }
        foreach(var k in t.Keys){ sb.Append(ind); sb.Append(IsIdent(k)? (string)k : "["+Lit(k)+"]").Append(" = "); Emit(sb,t.Map[k],d+1); sb.Append(",\n"); }
        sb.Append(new string('\t',d)).Append("}");
    }
}
