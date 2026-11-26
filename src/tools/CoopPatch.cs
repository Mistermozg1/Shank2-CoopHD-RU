using System;
using System.Collections.Generic;
using System.IO;
using Iced.Intel;
using R = Iced.Intel.AssemblerRegisters;

// Builds Shank2 campaign co-op patch #2 into a new PE section.
public static class CoopPatch
{
    class ListWriter : CodeWriter { public List<byte> Bytes = new List<byte>(); public override void WriteByte(byte v) { Bytes.Add(v); } }

    static byte[] B;
    static uint ImageBase;
    static int Pe;
    static uint U(int o) { return BitConverter.ToUInt32(B, o); }
    static void W(int o, uint v) { var x = BitConverter.GetBytes(v); Array.Copy(x, 0, B, o, 4); }

    static long VaToOff(uint va)
    {
        int nsec = BitConverter.ToUInt16(B, Pe + 6), opt = BitConverter.ToUInt16(B, Pe + 20), sh = Pe + 24 + opt;
        for (int i = 0; i < nsec; i++)
        {
            int o = sh + i * 40; uint vs = U(o + 8), va0 = U(o + 12), rs = U(o + 16), raw = U(o + 20);
            uint rva = va - ImageBase; if (rva >= va0 && rva < va0 + Math.Max(vs, rs)) return raw + (rva - va0);
        }
        return -1;
    }

    static List<Instruction> DecodeFunc(uint va, uint endVa)
    {
        var list = new List<Instruction>();
        long off = VaToOff(va);
        var dec = Iced.Intel.Decoder.Create(32, new ByteArrayCodeReader(B, (int)off, (int)(endVa - va)));
        dec.IP = va;
        while (dec.IP < endVa) list.Add(dec.Decode());
        return list;
    }

    static byte[] Encode(List<Instruction> ins, uint ip)
    {
        var w = new ListWriter(); string err; BlockEncoderResult res;
        if (!BlockEncoder.TryEncode(32, new InstructionBlock(w, ins, ip), out err, out res)) throw new Exception("encode: " + err);
        return w.Bytes.ToArray();
    }
    static byte[] Asm(Assembler a, uint ip) { var w = new ListWriter(); a.Assemble(w, ip); return w.Bytes.ToArray(); }

    static void Expect(uint va, byte[] bytes)
    {
        long o = VaToOff(va);
        for (int i = 0; i < bytes.Length; i++) if (B[o + i] != bytes[i]) throw new Exception(string.Format("unexpected bytes at {0:X8}", va + i));
    }
    static void Jmp(uint from, uint to, int len)
    {
        long o = VaToOff(from); B[o] = 0xE9; W((int)o + 1, (uint)(to - (from + 5)));
        for (int i = 5; i < len; i++) B[o + i] = 0x90;
    }

    public static float LeashDist = 2000f, LeashTime = 2.5f, LeashBehind = 600f, RunTime = 0.8f, RunStop = 1000f, MaxSep = 1000f;
    public static float ZoomFrac = 0.8f, ZoomFracY = 0.8f, ZoomMin = 0.5f, LookAhead = 0f, EdgeJoin = 0.25f;
    public static int TileSize = 256; public static bool LargeAddress = false;
    public static string Build(string src, string dst, uint player2Str)
    {
        B = File.ReadAllBytes(src);
        Pe = BitConverter.ToInt32(B, 0x3C);
        ImageBase = U(Pe + 24 + 28);
        var log = new System.Text.StringBuilder();

        // ---- sanity: patch sites must match the known build
        Expect(0x0074D019, new byte[] { 0x8B, 0x55, 0xFC, 0x81, 0xC2, 0x20, 0x0C, 0x00, 0x00 });          // mov R.edx,[R.ebp-4]; add R.edx,0C20h
        Expect(0x0076B62A, new byte[] { 0xC7, 0x45, 0xFC, 0xFF, 0xFF, 0xFF, 0xFF });                      // mov dword [R.ebp-4],-1
        Expect(0x0076A202, new byte[] { 0x0F, 0x84, 0x77, 0x01, 0x00, 0x00 });                            // je 0076A37F (skip P1 when slot empty)
        Expect(0x0076B478, new byte[] { 0x8B, 0x70, 0x64 });                                              // mov esi,[eax+64h] (P1 sim input slot = device)

        // P1 sim input slot 0 (as Survival), so it never collides with P2's slot 1
        { long o = VaToOff(0x0076B478); B[o] = 0x31; B[o + 1] = 0xF6; B[o + 2] = 0x90; }                  // xor esi,esi; nop
        // Level tile pool (TileBinManager init 004A22C0): 800 textures of 256x256 DXT5; tiles are streamed into them and
        // uploaded with the pool texture's own size, so upscaled tiles need a bigger pool (all tiles must then be that size).
        if (TileSize != 256)
        {
            Expect(0x004A2352, new byte[] { 0x68, 0x00, 0x01, 0x00, 0x00, 0x68, 0x00, 0x01, 0x00, 0x00 });   // push 100h; push 100h
            W((int)VaToOff(0x004A2353), (uint)TileSize); W((int)VaToOff(0x004A2358), (uint)TileSize);
        }
        // Large-address-aware: 4 GB of address space instead of 2 (more room for upscaled textures).
        if (LargeAddress) { B[Pe + 22] |= 0x20; }

        // ---- add section .coop
        int nsec = BitConverter.ToUInt16(B, Pe + 6), opt = BitConverter.ToUInt16(B, Pe + 20), sh = Pe + 24 + opt;
        uint secAlign = U(Pe + 24 + 32), fileAlign = U(Pe + 24 + 36), sizeOfHeaders = U(Pe + 24 + 60);
        if (sh + (nsec + 1) * 40 > sizeOfHeaders) throw new Exception("no room for section header");
        int last = sh + (nsec - 1) * 40;
        uint lastVa = U(last + 12), lastVs = U(last + 8), lastRaw = U(last + 20), lastRs = U(last + 16);
        uint newRva = (lastVa + Math.Max(lastVs, lastRs) + secAlign - 1) / secAlign * secAlign;
        uint newRaw = (uint)((B.Length + fileAlign - 1) / fileAlign * fileAlign);
        const uint size = 0x2000;
        uint caveVa = ImageBase + newRva;
        log.AppendFormat("section .coop at VA {0:X8}\n", caveVa);

        // ---- clone of the shared spawn function 00769FD0..0076A56F with the player-1 block skipped
        var fn = DecodeFunc(0x00769FD0, 0x0076A56F);
        for (int i = 0; i < fn.Count; i++)
            if (fn[i].IP == 0x0076A202) { var j = Instruction.CreateBranch(Code.Jmp_rel32_32, 0x0076A37F); j.IP = fn[i].IP; fn[i] = j; }
        uint cloneVa = caveVa;
        byte[] clone = Encode(fn, cloneVa);
        log.AppendFormat("spawn clone {0:X8} ({1} bytes)\n", cloneVa, clone.Length);

        // ---- cave A: fill player-2 slot in the campaign setup (0074CFA0)
        uint caveA = (uint)((cloneVa + clone.Length + 15) & ~15);
        var a = new Assembler(32);
        var skip = a.CreateLabel(); var loop = a.CreateLabel(); var next = a.CreateLabel();
        var tryZero = a.CreateLabel(); var found = a.CreateLabel();
        a.pushad();
        // solo chosen in the "how many players" dialog -> no automatic P2 (flag consumed here)
        a.cmp(R.__byte_ptr[caveVa + 0x1F50], 0);
        var notSolo = a.CreateLabel();
        a.je(notSolo);
        a.mov(R.__byte_ptr[caveVa + 0x1F50], 0);
        a.jmp(skip);
        a.Label(ref notSolo);
        // P2 device = first connected device 1..31 other than P1's; keyboard-ish device 0 only as fallback.
        // Device manager = [[8DB258]+8Ch], connected mask at +30h (see 0045B2B0); per-device input read by vtbl+18h.
        a.mov(R.eax, R.__dword_ptr[0x008DB258]);
        a.mov(R.eax, R.__dword_ptr[R.eax + 0x8C]);
        a.mov(R.edx, R.__dword_ptr[R.eax + 0x30]);      // connected mask
        a.mov(R.ebx, R.__dword_ptr[R.ebp + 0x1C]);      // P1 device
        a.mov(R.ecx, 1);
        a.Label(ref loop);
        a.cmp(R.ecx, 32);
        a.jae(tryZero);
        a.cmp(R.ecx, R.ebx);
        a.je(next);
        a.bt(R.edx, R.ecx);
        a.jb(found);
        a.Label(ref next);
        a.inc(R.ecx);
        a.jmp(loop);
        a.Label(ref tryZero);
        a.xor(R.ecx, R.ecx);
        a.test(R.ebx, R.ebx);
        a.jz(skip);
        a.test(R.edx, 1);
        a.jz(skip);
        a.Label(ref found);
        a.mov(R.ebx, R.ecx);                            // ebx = P2 device
        // P2 character: Corina, or Shank when P1 already is Corina (tanker level override)
        var useShank = a.CreateLabel(); var charSet = a.CreateLabel();
        a.mov(R.eax, R.__dword_ptr[R.ebp + 8]);         // P1 character (char*)
        a.cmp(R.__byte_ptr[R.eax], (byte)'c');
        a.je(useShank);
        a.mov(R.edi, 0x0083AF64u);                      // "corina"
        a.jmp(charSet);
        a.Label(ref useShank);
        a.mov(R.edi, 0x00838C30u);                      // "shank"
        a.Label(ref charSet);
        a.sub(R.esp, 4);                                // local: hashed skin name
        a.mov(R.ecx, R.esp);
        a.push(R.edi);
        a.call(0x004788B0u);                            // hashed string ctor (thiscall, ret 4): [esp] = hash(name)
        a.mov(R.eax, R.esp);                            // eax = &skin
        a.mov(R.esi, R.__dword_ptr[R.ebp - 4]);
        a.add(R.esi, 0xC20);                            // esi = game setup
        a.push(R.ebx);                                  // arg5 device
        a.push(2);                                      // arg4 input user id (P1 uses 1; 0076C830 finds slots by it)
        a.push(R.eax);                                  // arg3 &skin
        a.push(R.edi);                                  // arg2 character
        a.push(player2Str);                             // arg1 "player2"
        a.mov(R.ecx, R.esi);
        a.call(0x0076C8A0u);                            // SetPlayer2 (ret 14h)
        a.add(R.esp, 4);                                // drop local
        // P2 weapons from the P2 character's own set (weapondata.lua): slot+40 melee, slot+44 ranged
        var shankWeapons = a.CreateLabel(); var weaponsSet = a.CreateLabel();
        a.cmp(R.edi, 0x0083AF64u);                      // P2 is Corina?
        a.jne(shankWeapons);
        a.mov(R.ebx, 0x0083BA60u);                      // "sword"
        a.mov(R.edi, 0x0083BA88u);                      // "revolver"
        a.jmp(weaponsSet);
        a.Label(ref shankWeapons);
        a.mov(R.ebx, 0x0083BA48u);                      // "machete"
        a.mov(R.edi, 0x0083BA70u);                      // "throwingknives"
        a.Label(ref weaponsSet);
        a.lea(R.ecx, R.__dword_ptr[R.esi + 0xB8]);      // P2 slot+40
        a.push(R.ebx);
        a.call(0x004788B0u);
        a.lea(R.ecx, R.__dword_ptr[R.esi + 0xBC]);      // P2 slot+44
        a.push(R.edi);
        a.call(0x004788B0u);
        a.mov(R.eax, R.__dword_ptr[R.esi + 0x50]); a.mov(R.__dword_ptr[R.esi + 0xC0], R.eax);
        a.mov(R.eax, R.__dword_ptr[R.esi + 0x60]); a.mov(R.__dword_ptr[R.esi + 0xD0], R.eax);   // slot+58
        a.Label(ref skip);
        a.popad();
        a.mov(R.edx, R.__dword_ptr[R.ebp - 4]);               // replaced instructions
        a.add(R.edx, 0xC20);
        a.jmp(0x0074D022u);
        byte[] codeA = Asm(a, caveA);
        log.AppendFormat("cave A {0:X8} ({1} bytes)\n", caveA, codeA.Length);

        // ---- cave B: at the end of cCampaignGameMode::Init spawn player 2
        uint caveB = (uint)((caveA + codeA.Length + 15) & ~15);
        var b = new Assembler(32);
        var bDone = b.CreateLabel();
        uint cP2OffsetX = caveVa + 0x1F08;                // float 70.0
        b.mov(R.__dword_ptr[caveVa + 0x1FE0], 0);       // new level: no auto-run hero (old pointers are stale)
        b.mov(R.__dword_ptr[caveVa + 0x1FBC], 0);       // leash timer
        b.mov(R.__dword_ptr[caveVa + 0x1FFC], 0);       // wall: previous positions invalid
        b.mov(R.ecx, R.__dword_ptr[R.ebp - 0x54]);            // this (game mode)
        b.call(cloneVa);
        // move hero #1 next to P1: P1 position (checkpoint or spawn location) is the vec2 at [ebp-30h]
        b.mov(R.ecx, R.__dword_ptr[R.ebp - 0x54]);
        b.mov(R.ecx, R.__dword_ptr[R.ecx + 8]);         // session
        b.mov(R.edx, R.__dword_ptr[R.ecx]);
        b.push(1);
        b.call(R.__dword_ptr[R.edx + 0x2C]);            // hero #1
        b.test(R.eax, R.eax);
        b.jz(bDone);
        b.push(R.esi);
        b.mov(R.esi, R.eax);
        b.sub(R.esp, 8);
        b.movss(R.xmm0, R.__dword_ptr[R.ebp - 0x30]);
        b.addss(R.xmm0, R.__dword_ptr[cP2OffsetX]);
        b.movss(R.__dword_ptr[R.esp], R.xmm0);
        b.mov(R.eax, R.__dword_ptr[R.ebp - 0x2C]);
        b.mov(R.__dword_ptr[R.esp + 4], R.eax);
        b.mov(R.eax, R.esp);                            // &pos
        b.push(0x46F5C7B4);                             // same hashed arg the campaign passes for P1
        b.push(R.eax);
        b.mov(R.eax, R.esi);
        b.call(0x004D2A70u);                            // SetPosition(eax=hero, pos*, hash), ret 8
        b.add(R.esp, 8);
        b.pop(R.esi);
        b.Label(ref bDone);
        b.mov(R.__dword_ptr[R.ebp - 4], -1);                // replaced instruction
        b.jmp(0x0076B631u);
        byte[] codeB = Asm(b, caveB);
        log.AppendFormat("cave B {0:X8} ({1} bytes)\n", caveB, codeB.Length);

        // ---- data in .coop (section is RWX)
        uint gPanel2 = caveVa + 0x1F00, gScreen = caveVa + 0x1F04, sPanelName = caveVa + 0x1F10;

        // ---- cave C: campaign screen ctor (00758470), after panel 1 Init -> create panel 2 bound to player index 1
        Expect(0x007585DE, new byte[] { 0x51, 0xD9, 0xEE, 0xD9, 0x1C, 0x24 });                        // push ecx; fldz; fstp [esp]
        uint caveC = (uint)((caveB + codeB.Length + 15) & ~15);
        var c = new Assembler(32);
        var cDone = c.CreateLabel();
        c.pushad();
        c.push(0xA94);
        c.call(0x0076D270u);                            // operator new (cdecl)
        c.add(R.esp, 4);
        c.test(R.eax, R.eax);
        c.jz(cDone);
        c.mov(R.esi, R.eax);
        c.mov(R.ecx, R.esi);
        c.call(0x0043FE50u);                            // panel ctor
        c.push(sPanelName);                             // "playeru2" (root node added to campaignscreen.chui)
        c.push(1);                                      // player index 1
        c.push(R.__dword_ptr[R.ebp - 0x48]);            // screen
        c.mov(R.ecx, R.esi);
        c.call(0x00730D80u);                            // panel Init(screen, idx, name), ret 0Ch
        c.mov(R.__dword_ptr[gPanel2], R.esi);
        c.mov(R.eax, R.__dword_ptr[R.ebp - 0x48]);
        c.mov(R.__dword_ptr[gScreen], R.eax);
        c.mov(R.__dword_ptr[caveVa + 0x1FB8], 0);        // panel 2 visibility unknown -> cave D decides
        c.Label(ref cDone);
        c.popad();
        c.push(R.ecx);                                  // replaced instructions
        c.fldz();
        c.fstp(R.__dword_ptr[R.esp]);
        c.jmp(0x007585E4u);
        byte[] codeC = Asm(c, caveC);
        log.AppendFormat("cave C {0:X8} ({1} bytes)\n", caveC, codeC.Length);

        // ---- cave D: campaign screen update (00758260), after panel 1 Update -> Update panel 2 with hero #1
        Expect(0x00758328, new byte[] { 0x8B, 0x4D, 0xD0, 0xE8, 0x20, 0xCE, 0xFF, 0xFF });            // mov ecx,[ebp-30h]; call 00755150
        uint caveD = (uint)((caveC + codeC.Length + 15) & ~15);
        var d = new Assembler(32);
        var dSkip = d.CreateLabel();
        d.mov(R.eax, R.__dword_ptr[gPanel2]);
        d.test(R.eax, R.eax);
        d.jz(dSkip);
        d.mov(R.ecx, R.__dword_ptr[R.ebp - 0x30]);
        d.cmp(R.ecx, R.__dword_ptr[gScreen]);
        d.jne(dSkip);
        d.call(0x00755150u);                            // eax = sim player list
        d.push(R.esi);
        d.mov(R.esi, R.eax);
        d.mov(R.ecx, R.esi);
        d.mov(R.edx, R.__dword_ptr[R.ecx]);
        d.call(R.__dword_ptr[R.edx + 0x30]);            // count
        // panel 2 visible only with a second hero (state in gVis: 0 unknown, 1 hidden, 2 shown)
        uint gVis = caveVa + 0x1FB8;
        var dVisOk = d.CreateLabel(); var dShowSet = d.CreateLabel();
        d.xor(R.edx, R.edx);
        d.cmp(R.eax, 2);
        d.setae(R.dl);                                  // dl = want visible
        d.push(R.eax);
        d.lea(R.ecx, R.__dword_ptr[R.edx + 1]);         // wanted state 1/2
        d.cmp(R.ecx, R.__dword_ptr[gVis]);
        d.je(dVisOk);
        d.mov(R.__dword_ptr[gVis], R.ecx);
        d.mov(R.eax, R.__dword_ptr[gPanel2]);
        d.call(0x005ECF10u);                            // SetVisible(eax = panel element, dl)
        d.Label(ref dVisOk);
        d.pop(R.eax);
        d.cmp(R.eax, 2);
        var dPop = d.CreateLabel();
        d.jb(dPop);
        d.push(1);
        d.mov(R.ecx, R.esi);
        d.mov(R.edx, R.__dword_ptr[R.ecx]);
        d.call(R.__dword_ptr[R.edx + 0x2C]);            // hero #1
        d.push(R.__dword_ptr[R.ebp + 0x0C]);
        d.push(R.eax);
        d.push(R.__dword_ptr[R.ebp + 8]);               // dt (float)
        d.mov(R.ecx, R.__dword_ptr[gPanel2]);
        d.call(0x007319F0u);                            // panel Update(dt, hero, x), ret 0Ch (skips if hero == 0)
        d.Label(ref dPop);
        d.pop(R.esi);
        d.Label(ref dSkip);
        d.mov(R.ecx, R.__dword_ptr[R.ebp - 0x30]);      // replaced instructions
        d.call(0x00755150u);
        d.jmp(0x00758330u);
        byte[] codeD = Asm(d, caveD);
        log.AppendFormat("cave D {0:X8} ({1} bytes)\n", caveD, codeD.Length);

        // ---- cave E: campaign screen dtor (00757850), after panel 1 dtor -> destroy panel 2
        Expect(0x0075795E, new byte[] { 0xC7, 0x45, 0xFC, 0xFF, 0xFF, 0xFF, 0xFF });                // mov dword [ebp-4],-1
        uint caveE = (uint)((caveD + codeD.Length + 15) & ~15);
        var e = new Assembler(32);
        var eSkip = e.CreateLabel();
        e.mov(R.eax, R.__dword_ptr[gPanel2]);
        e.test(R.eax, R.eax);
        e.jz(eSkip);
        e.mov(R.ecx, R.__dword_ptr[R.ebp - 0x10]);
        e.cmp(R.ecx, R.__dword_ptr[gScreen]);
        e.jne(eSkip);
        e.mov(R.ecx, R.eax);
        e.call(0x0043FF10u);                            // panel dtor (memory itself is not freed: 0xA94 bytes per level)
        e.mov(R.__dword_ptr[gPanel2], 0);
        e.mov(R.__dword_ptr[gScreen], 0);
        e.Label(ref eSkip);
        e.mov(R.__dword_ptr[R.ebp - 4], -1);            // replaced instruction
        e.jmp(0x00757965u);
        byte[] codeE = Asm(e, caveE);
        log.AppendFormat("cave E {0:X8} ({1} bytes)\n", caveE, codeE.Length);
        // ---- cave F: Session::IsMultiplayer (0076B6C0, vtbl 0083765C +34h) = mode == 2 || P2 slot present.
        // Stategraph condition {type="bool", val="multiplayer"} (hash BE64F23A, 004D0E4F) uses it: downed/revive instead of fade-to-black death.
        Expect(0x0076B6C0, new byte[] { 0x55, 0x8B, 0xEC, 0x51, 0x89, 0x4D, 0xFC });
        uint caveF = (uint)((caveE + codeE.Length + 15) & ~15);
        var f = new Assembler(32);
        var fTrue = f.CreateLabel();
        f.mov(R.eax, R.__dword_ptr[R.ecx + 0x150]);     // game setup
        f.cmp(R.__dword_ptr[R.eax + 0x164], 2);         // Survival
        f.je(fTrue);
        f.cmp(R.__byte_ptr[R.eax + 0x78], 0);           // P2 slot present (campaign co-op)
        f.jne(fTrue);
        f.xor(R.eax, R.eax);
        f.ret();
        f.Label(ref fTrue);
        f.mov(R.eax, 1);
        f.ret();
        byte[] codeF = Asm(f, caveF);
        log.AppendFormat("cave F {0:X8} ({1} bytes)\n", caveF, codeF.Length);

        // ---- cave G: campaign game-over check (0076A7E0) only looked at hero #0; now game over only when no hero is alive.
        Expect(0x0076A82B, new byte[] { 0x0F, 0xB6, 0xC8, 0x85, 0xC9, 0x74, 0x0A });                // movzx ecx,al; test ecx,ecx; je 0076A83C
        uint caveG = (uint)((caveF + codeF.Length + 15) & ~15);
        var g = new Assembler(32);
        var gAlive = g.CreateLabel(); var gOver = g.CreateLabel();
        g.test(R.al, R.al);
        g.jz(gAlive);                                   // hero #0 alive -> no game over
        g.mov(R.ecx, R.__dword_ptr[R.ebp - 0x14]);
        g.mov(R.ecx, R.__dword_ptr[R.ecx + 8]);         // sim player list
        g.mov(R.edx, R.__dword_ptr[R.ecx]);
        g.call(R.__dword_ptr[R.edx + 0x30]);            // count
        g.cmp(R.eax, 2);
        g.jb(gOver);
        g.push(1);
        g.mov(R.ecx, R.__dword_ptr[R.ebp - 0x14]);
        g.mov(R.ecx, R.__dword_ptr[R.ecx + 8]);
        g.mov(R.edx, R.__dword_ptr[R.ecx]);
        g.call(R.__dword_ptr[R.edx + 0x2C]);            // hero #1
        g.test(R.eax, R.eax);
        g.jz(gOver);
        g.mov(R.esi, R.eax);
        g.call(0x004D28F0u);                            // dead? (esi = hero)
        g.test(R.al, R.al);
        g.jz(gAlive);                                   // hero #1 alive -> no game over
        g.Label(ref gOver);
        g.jmp(0x0076A832u);                             // SetGameOver path
        g.Label(ref gAlive);
        g.jmp(0x0076A83Cu);
        byte[] codeG = Asm(g, caveG);
        log.AppendFormat("cave G {0:X8} ({1} bytes)\n", caveG, codeG.Length);
        if (caveG + codeG.Length > gPanel2) throw new Exception("caves overflow into data area");

        // ---- cave H: pit respawn. Campaign Update (0076A7E0, dt float at [ebp+8], mode in [ebp-14h]).
        // A hero who is dead for > 2.5 s while the partner lives, and lies > 400 units below the partner
        // (fell into a fatal area), is put at the partner's position, sent "onrevive" and given 50% health
        // (same steps as the revive core 0042C690).
        Expect(0x0076A823, new byte[] { 0x8B, 0x75, 0xFC, 0xE8 });                                   // mov esi,[ebp-4]; call 004D28F0
        uint gDt = caveVa + 0x1F20, gT0 = caveVa + 0x1F24, gT1 = caveVa + 0x1F28, cDelay = caveVa + 0x1F2C, cDrop = caveVa + 0x1F30, cHealth = caveVa + 0x1F34;
        uint helperP = (uint)((caveG + codeG.Length + 15) & ~15);
        var hp = new Assembler(32);
        var pReset = hp.CreateLabel(); var pOut = hp.CreateLabel();
        hp.push(R.ebp); hp.mov(R.ebp, R.esp); hp.sub(R.esp, 0x20);
        hp.push(R.ebx); hp.push(R.esi); hp.push(R.edi);
        hp.mov(R.ebx, R.__dword_ptr[R.ebp + 8]);        // a (maybe fallen)
        hp.mov(R.edi, R.__dword_ptr[R.ebp + 0x0C]);     // b (partner)
        hp.mov(R.esi, R.ebx); hp.call(0x004D28F0u);      // a dead?
        hp.test(R.al, R.al); hp.jz(pReset);
        hp.mov(R.esi, R.edi); hp.call(0x004D28F0u);      // b dead?
        hp.test(R.al, R.al); hp.jnz(pReset);
        hp.mov(R.eax, R.__dword_ptr[R.ebp + 0x10]);     // timer*
        hp.movss(R.xmm0, R.__dword_ptr[R.eax]);
        hp.addss(R.xmm0, R.__dword_ptr[gDt]);
        hp.movss(R.__dword_ptr[R.eax], R.xmm0);
        hp.comiss(R.xmm0, R.__dword_ptr[cDelay]);
        hp.jb(pOut);
        hp.lea(R.ecx, R.__dword_ptr[R.ebp - 0x10]); hp.push(R.ecx);   // pos a -> [ebp-10h]
        hp.mov(R.ecx, R.ebx); hp.call(0x004169C0u);
        hp.push(R.eax); hp.call(0x004E7C50u);
        hp.lea(R.ecx, R.__dword_ptr[R.ebp - 0x20]); hp.push(R.ecx);   // pos b -> [ebp-20h]
        hp.mov(R.ecx, R.edi); hp.call(0x004169C0u);
        hp.push(R.eax); hp.call(0x004E7C50u);
        hp.movss(R.xmm0, R.__dword_ptr[R.ebp - 0x1C]);  // yb
        hp.subss(R.xmm0, R.__dword_ptr[R.ebp - 0x0C]);  // - ya
        hp.comiss(R.xmm0, R.__dword_ptr[cDrop]);
        hp.jb(pOut);                                    // not far below: normal downed state, partner revives
        hp.push(0x46F5C7B4);                            // "idle"
        hp.lea(R.eax, R.__dword_ptr[R.ebp - 0x20]); hp.push(R.eax);
        hp.mov(R.eax, R.ebx); hp.call(0x004D2A70u);      // SetPosition(a, pos b, idle)
        hp.push(0x0D720814);                            // "onrevive"
        hp.mov(R.ecx, R.ebx); hp.call(0x0040B870u);
        hp.mov(R.ecx, R.eax); hp.call(0x004DA9C0u);      // push stategraph event
        hp.push(R.__dword_ptr[cHealth]);                // 0.5
        hp.mov(R.ecx, R.ebx); hp.call(0x00408F90u);
        hp.mov(R.esi, R.eax); hp.call(0x004F08F0u);      // set health fraction (esi = health comp), ret 4
        hp.Label(ref pReset);
        hp.mov(R.eax, R.__dword_ptr[R.ebp + 0x10]);
        hp.mov(R.__dword_ptr[R.eax], 0);
        hp.Label(ref pOut);
        hp.pop(R.edi); hp.pop(R.esi); hp.pop(R.ebx);
        hp.mov(R.esp, R.ebp); hp.pop(R.ebp);
        hp.ret();
        byte[] codeP = Asm(hp, helperP);
        log.AppendFormat("helper P {0:X8} ({1} bytes)\n", helperP, codeP.Length);

        // ---- helper Q: leash. Both heroes alive and |dx| > LeashDist for > LeashTime -> the hero further left
        // (levels run left to right) is put at the other's position, state idle, health unchanged.
        uint gTL = caveVa + 0x1FBC, cLeashDist = caveVa + 0x1FC0, cLeashTime = caveVa + 0x1FC4, cAbsMask = caveVa + 0x1FD0;   // mask must be 16-byte aligned (andps)
        uint helperQ = (uint)((helperP + codeP.Length + 15) & ~15);
        var hq = new Assembler(32);
        var qReset = hq.CreateLabel(); var qOut = hq.CreateLabel(); var qAleft = hq.CreateLabel(); var qMove = hq.CreateLabel();
        uint gRunHero = caveVa + 0x1FE0, gRunT = caveVa + 0x1FE4, cRunTime = caveVa + 0x1FE8;
        hq.push(R.ebp); hq.mov(R.ebp, R.esp); hq.sub(R.esp, 0x20);
        hq.push(R.ebx); hq.push(R.esi); hq.push(R.edi);
        // auto-run timer (cave R pushes the stick right for gRunHero while gRunT > 0)
        var qRunDone = hq.CreateLabel();
        hq.cmp(R.__dword_ptr[gRunHero], 0); hq.je(qRunDone);
        hq.movss(R.xmm0, R.__dword_ptr[gRunT]);
        hq.subss(R.xmm0, R.__dword_ptr[gDt]);
        hq.movss(R.__dword_ptr[gRunT], R.xmm0);
        hq.xorps(R.xmm1, R.xmm1);
        hq.comiss(R.xmm0, R.xmm1);
        var qRunStop = hq.CreateLabel();
        hq.jbe(qRunStop);                               // time cap reached
        // stop once the runner is within RunStop of the leader (leader.x - runner.x <= RunStop)
        hq.lea(R.ecx, R.__dword_ptr[R.ebp - 0x10]); hq.push(R.ecx);
        hq.mov(R.ecx, R.__dword_ptr[gRunHero]); hq.call(0x004169C0u);
        hq.push(R.eax); hq.call(0x004E7C50u);            // runner pos -> [ebp-10h]
        hq.lea(R.ecx, R.__dword_ptr[R.ebp - 0x20]); hq.push(R.ecx);
        hq.mov(R.ecx, R.__dword_ptr[caveVa + 0x1FEC]); hq.call(0x004169C0u);
        hq.push(R.eax); hq.call(0x004E7C50u);            // leader pos -> [ebp-20h]
        hq.movss(R.xmm0, R.__dword_ptr[R.ebp - 0x20]);
        hq.subss(R.xmm0, R.__dword_ptr[R.ebp - 0x10]);
        hq.comiss(R.xmm0, R.__dword_ptr[caveVa + 0x1FF0]);
        hq.ja(qRunDone);
        hq.Label(ref qRunStop);
        hq.mov(R.__dword_ptr[gRunHero], 0);
        hq.Label(ref qRunDone);
        hq.mov(R.ebx, R.__dword_ptr[R.ebp + 8]);        // hero #0
        hq.mov(R.edi, R.__dword_ptr[R.ebp + 0x0C]);     // hero #1
        hq.mov(R.esi, R.ebx); hq.call(0x004D28F0u); hq.test(R.al, R.al); hq.jnz(qReset);
        hq.mov(R.esi, R.edi); hq.call(0x004D28F0u); hq.test(R.al, R.al); hq.jnz(qReset);
        hq.lea(R.ecx, R.__dword_ptr[R.ebp - 0x10]); hq.push(R.ecx);
        hq.mov(R.ecx, R.ebx); hq.call(0x004169C0u); hq.push(R.eax); hq.call(0x004E7C50u);   // pos #0 -> [ebp-10h]
        hq.lea(R.ecx, R.__dword_ptr[R.ebp - 0x20]); hq.push(R.ecx);
        hq.mov(R.ecx, R.edi); hq.call(0x004169C0u); hq.push(R.eax); hq.call(0x004E7C50u);   // pos #1 -> [ebp-20h]
        hq.movss(R.xmm0, R.__dword_ptr[R.ebp - 0x10]);
        hq.subss(R.xmm0, R.__dword_ptr[R.ebp - 0x20]);  // x0 - x1
        hq.movss(R.xmm1, R.xmm0);
        hq.andps(R.xmm1, R.__xmmword_ptr[cAbsMask]);    // |dx|
        hq.comiss(R.xmm1, R.__dword_ptr[cLeashDist]);
        hq.jb(qReset);
        hq.movss(R.xmm2, R.__dword_ptr[gTL]);
        hq.addss(R.xmm2, R.__dword_ptr[gDt]);
        hq.movss(R.__dword_ptr[gTL], R.xmm2);
        hq.comiss(R.xmm2, R.__dword_ptr[cLeashTime]);
        hq.jb(qOut);
        hq.xorps(R.xmm3, R.xmm3);
        hq.comiss(R.xmm0, R.xmm3);                      // x0 - x1 < 0 -> hero #0 is left (behind)
        hq.jb(qAleft);
        // hero #1 behind: move #1 to #0
        hq.mov(R.esi, R.edi);
        hq.lea(R.eax, R.__dword_ptr[R.ebp - 0x10]);
        hq.jmp(qMove);
        hq.Label(ref qAleft);
        hq.mov(R.esi, R.ebx);
        hq.lea(R.eax, R.__dword_ptr[R.ebp - 0x20]);
        hq.Label(ref qMove);
        hq.movss(R.xmm0, R.__dword_ptr[R.eax]);         // destination x = leader x - LeashBehind (enter from the left edge)
        hq.subss(R.xmm0, R.__dword_ptr[caveVa + 0x1FCC]);
        hq.movss(R.__dword_ptr[R.eax], R.xmm0);
        hq.push(0x46F5C7B4);                            // "idle"
        hq.push(R.eax);                                 // destination
        hq.mov(R.eax, R.esi);
        hq.call(0x004D2A70u);                           // SetPosition(hero, pos, idle)
        hq.mov(R.eax, R.edi);                           // leader = the other hero
        hq.cmp(R.esi, R.edi);
        var qLeadSet = hq.CreateLabel();
        hq.jne(qLeadSet);
        hq.mov(R.eax, R.ebx);
        hq.Label(ref qLeadSet);
        hq.mov(R.__dword_ptr[caveVa + 0x1FEC], R.eax);
        hq.mov(R.__dword_ptr[gRunHero], R.esi);         // then run in from off-screen
        hq.mov(R.eax, R.__dword_ptr[cRunTime]);
        hq.mov(R.__dword_ptr[gRunT], R.eax);
        hq.Label(ref qReset);
        hq.mov(R.__dword_ptr[gTL], 0);
        hq.Label(ref qOut);
        hq.pop(R.edi); hq.pop(R.esi); hq.pop(R.ebx);
        hq.mov(R.esp, R.ebp); hq.pop(R.ebp);
        hq.ret();
        byte[] codeQ = Asm(hq, helperQ);
        log.AppendFormat("helper Q {0:X8} ({1} bytes)\n", helperQ, codeQ.Length);

        // ---- cave R: offline input loop 007551A0, right before a hero's input is stored (hook 0075529E):
        // the hero being brought back gets left stick X = +1 (run right), Y = 0. Input struct [ebp-24h]:
        // +0 buttons, +4 LX, +8 LY, +0Ch RX, +10h RY (see the device merge 005BE200).
        Expect(0x0075529E, new byte[] { 0x8D, 0x4D, 0xDC, 0x51, 0x8B, 0x4D, 0xC8 });
        uint caveR = (uint)((helperQ + codeQ.Length + 15) & ~15);
        var cr = new Assembler(32);
        var rSkip = cr.CreateLabel();
        var rApply = cr.CreateLabel();
        cr.mov(R.eax, R.__dword_ptr[caveVa + 0x1FE0]);
        cr.test(R.eax, R.eax); cr.jz(rSkip);
        cr.cmp(R.eax, 1); cr.je(rApply);                // debug: 1 = any hero
        cr.cmp(R.eax, R.__dword_ptr[R.ebp - 0x38]); cr.jne(rSkip);
        cr.Label(ref rApply);
        cr.mov(R.__dword_ptr[R.ebp - 0x24 + 4], 0x3F800000);   // LX = 1.0
        cr.mov(R.__dword_ptr[R.ebp - 0x24 + 8], 0);            // LY = 0
        cr.Label(ref rSkip);
        cr.lea(R.ecx, R.__dword_ptr[R.ebp - 0x24]);      // replaced instructions
        cr.push(R.ecx);
        cr.mov(R.ecx, R.__dword_ptr[R.ebp - 0x38]);
        cr.jmp(0x007552A5u);
        byte[] codeR = Asm(cr, caveR);
        log.AppendFormat("cave R {0:X8} ({1} bytes)\n", caveR, codeR.Length);

        // ---- caves R2/R3: same stick override on the other two places that store a hero's input:
        // R2 = 007364D0 (device input, used with a local session, i.e. lobby starts): struct [ebp-34h], hero [ebp-44h]
        // R3 = 007356B0 (session/lockstep input): struct [ebp-28h], hero [ebp-8]
        Expect(0x007366BA, new byte[] { 0x8D, 0x4D, 0xCC, 0x51, 0x8B, 0x4D, 0xBC });
        Expect(0x00735797, new byte[] { 0x8D, 0x45, 0xD8, 0x50, 0x8B, 0x4D, 0xF8 });
        uint caveR2 = (uint)((caveR + codeR.Length + 15) & ~15);
        var r2 = new Assembler(32);
        var r2Skip = r2.CreateLabel();
        r2.mov(R.eax, R.__dword_ptr[caveVa + 0x1FE0]);
        r2.test(R.eax, R.eax); r2.jz(r2Skip);
        r2.cmp(R.eax, R.__dword_ptr[R.ebp - 0x44]); r2.jne(r2Skip);
        r2.mov(R.__dword_ptr[R.ebp - 0x34 + 4], 0x3F800000);
        r2.mov(R.__dword_ptr[R.ebp - 0x34 + 8], 0);
        r2.Label(ref r2Skip);
        r2.lea(R.ecx, R.__dword_ptr[R.ebp - 0x34]);
        r2.push(R.ecx);
        r2.mov(R.ecx, R.__dword_ptr[R.ebp - 0x44]);
        r2.jmp(0x007366C1u);
        byte[] codeR2 = Asm(r2, caveR2);
        uint caveR3 = (uint)((caveR2 + codeR2.Length + 15) & ~15);
        var r3 = new Assembler(32);
        var r3Skip = r3.CreateLabel();
        r3.mov(R.eax, R.__dword_ptr[caveVa + 0x1FE0]);
        r3.test(R.eax, R.eax); r3.jz(r3Skip);
        r3.cmp(R.eax, R.__dword_ptr[R.ebp - 8]); r3.jne(r3Skip);
        r3.mov(R.__dword_ptr[R.ebp - 0x28 + 4], 0x3F800000);
        r3.mov(R.__dword_ptr[R.ebp - 0x28 + 8], 0);
        r3.Label(ref r3Skip);
        r3.lea(R.eax, R.__dword_ptr[R.ebp - 0x28]);
        r3.push(R.eax);
        r3.mov(R.ecx, R.__dword_ptr[R.ebp - 8]);
        r3.jmp(0x0073579Eu);
        byte[] codeR3 = Asm(r3, caveR3);
        log.AppendFormat("caves R2 {0:X8} R3 {1:X8}\n", caveR2, caveR3);

        // ---- helper W: invisible wall. Both heroes alive and |x0 - x1| > MaxSep: the hero that moved outward this
        // frame is put back on the boundary with 004E9FF0 (position only, no state change, so he runs in place).
        // Data: MaxSep 00912F58, prev x0/x1 00912FF4/00912FF8, "prev valid" flag 00912FFC (cleared by cave B).
        uint cMaxSep = caveVa + 0x1F58, gPrev0 = caveVa + 0x1FF4, gPrev1 = caveVa + 0x1FF8, gPrevOk = caveVa + 0x1FFC;
        // cave Z data (rail camera zoom-out, see below)
        uint gZNode = caveVa + 0x1EC0, gZTick = caveVa + 0x1EC4, gZOut = caveVa + 0x1EC8, cZW = caveVa + 0x1ECC,
             cZH = caveVa + 0x1ED0, cZMin = caveVa + 0x1ED4, cWallK = caveVa + 0x1ED8, cZOne = caveVa + 0x1EDC, gZPos = caveVa + 0x1EE0,
             gZCoop = caveVa + 0x1EF0, cLookK = caveVa + 0x1EF4;
        // cave P data (static PositionalCamera frame, published by cave P, used by helper W)
        uint gCTick = caveVa + 0x1BC0, gCZoom = caveVa + 0x1BC4, gCX = caveVa + 0x1BC8, cCHalf = caveVa + 0x1BCC,
             cCJoin = caveVa + 0x1BD0, gCUse = caveVa + 0x1BD4, gCSep = caveVa + 0x1BD8;
        uint helperW = (uint)((caveR3 + codeR3.Length + 15) & ~15);
        var hw = new Assembler(32);
        var wOut = hw.CreateLabel(); var wSave = hw.CreateLabel(); var wNeg = hw.CreateLabel(); var wSet = hw.CreateLabel();
        var wTry1 = hw.CreateLabel(); var wTry1n = hw.CreateLabel(); var wDead = hw.CreateLabel();
        hw.push(R.ebp); hw.mov(R.ebp, R.esp); hw.sub(R.esp, 0x20);
        hw.push(R.ebx); hw.push(R.esi); hw.push(R.edi);
        hw.mov(R.ebx, R.__dword_ptr[R.ebp + 8]);        // hero #0
        hw.mov(R.edi, R.__dword_ptr[R.ebp + 0x0C]);     // hero #1
        hw.mov(R.esi, R.ebx); hw.call(0x004D28F0u); hw.test(R.al, R.al); hw.jnz(wDead);
        hw.mov(R.esi, R.edi); hw.call(0x004D28F0u); hw.test(R.al, R.al); hw.jnz(wDead);
        hw.lea(R.ecx, R.__dword_ptr[R.ebp - 0x10]); hw.push(R.ecx);
        hw.mov(R.ecx, R.ebx); hw.call(0x004169C0u); hw.push(R.eax); hw.call(0x004E7C50u);   // pos0 [ebp-10h]
        hw.lea(R.ecx, R.__dword_ptr[R.ebp - 0x20]); hw.push(R.ecx);
        hw.mov(R.ecx, R.edi); hw.call(0x004169C0u); hw.push(R.eax); hw.call(0x004E7C50u);   // pos1 [ebp-20h]
        hw.mov(R.__dword_ptr[gCUse], 0);
        hw.cmp(R.__dword_ptr[gPrevOk], 0); hw.je(wSave);
        // static camera (cave P ran recently, no rail camera): a hero may not walk out of the frame
        // (ZoomFrac of the screen) unless the partner is within EdgeJoin of the screen of that edge.
        var cSkip = hw.CreateLabel();
        hw.cmp(R.__dword_ptr[gZTick], 0); hw.jg(cSkip);
        hw.cmp(R.__dword_ptr[gCTick], 0); hw.jle(cSkip);
        hw.dec(R.__dword_ptr[gCTick]);
        hw.mov(R.__dword_ptr[gCUse], 1);
        Action<AssemblerRegister32, int, uint, int> clamp = (hero, off, prev, poff) =>
        {
            var cNext = hw.CreateLabel(); var cLeft = hw.CreateLabel(); var cSet = hw.CreateLabel();
            hw.movss(R.xmm4, R.__dword_ptr[cCHalf]); hw.divss(R.xmm4, R.__dword_ptr[gCZoom]);   // half frame
            hw.movss(R.xmm6, R.__dword_ptr[cCJoin]); hw.divss(R.xmm6, R.__dword_ptr[gCZoom]);   // join zone
            hw.movss(R.xmm3, R.__dword_ptr[R.ebp + off]);
            hw.movss(R.xmm5, R.__dword_ptr[gCX]); hw.addss(R.xmm5, R.xmm4);                    // right edge
            hw.comiss(R.xmm3, R.xmm5); hw.jbe(cLeft);
            hw.comiss(R.xmm3, R.__dword_ptr[prev]); hw.jbe(cNext);                              // not moving out
            hw.movss(R.xmm7, R.xmm5); hw.subss(R.xmm7, R.xmm6);
            hw.movss(R.xmm2, R.__dword_ptr[R.ebp + poff]); hw.comiss(R.xmm2, R.xmm7); hw.jae(cNext);   // partner near: pass
            hw.movss(R.xmm3, R.xmm5); hw.maxss(R.xmm3, R.__dword_ptr[prev]); hw.jmp(cSet);
            hw.Label(ref cLeft);
            hw.movss(R.xmm5, R.__dword_ptr[gCX]); hw.subss(R.xmm5, R.xmm4);                    // left edge
            hw.comiss(R.xmm3, R.xmm5); hw.jae(cNext);
            hw.comiss(R.xmm3, R.__dword_ptr[prev]); hw.jae(cNext);
            hw.movss(R.xmm7, R.xmm5); hw.addss(R.xmm7, R.xmm6);
            hw.movss(R.xmm2, R.__dword_ptr[R.ebp + poff]); hw.comiss(R.xmm2, R.xmm7); hw.jbe(cNext);
            hw.movss(R.xmm3, R.xmm5); hw.minss(R.xmm3, R.__dword_ptr[prev]);
            hw.Label(ref cSet);
            hw.movss(R.__dword_ptr[R.ebp + off], R.xmm3);
            hw.lea(R.eax, R.__dword_ptr[R.ebp + off]); hw.push(R.eax);
            hw.push(0); hw.push(0);
            hw.mov(R.ecx, hero); hw.call(0x00408F70u);
            hw.mov(R.edx, R.eax);
            hw.mov(R.ecx, R.__dword_ptr[R.esp + 8]);
            hw.call(0x004E9FF0u);
            hw.pop(R.eax);
            hw.Label(ref cNext);
        };
        clamp(R.ebx, -0x10, gPrev0, -0x20);
        clamp(R.edi, -0x20, gPrev1, -0x10);
        hw.movss(R.xmm0, R.__dword_ptr[cCHalf]); hw.addss(R.xmm0, R.xmm0); hw.divss(R.xmm0, R.__dword_ptr[gCZoom]);
        hw.movss(R.__dword_ptr[gCSep], R.xmm0);         // gap wall = ZoomFrac of this frame
        hw.Label(ref cSkip);
        hw.movss(R.xmm0, R.__dword_ptr[R.ebp - 0x10]);
        hw.subss(R.xmm0, R.__dword_ptr[R.ebp - 0x20]);  // d = x0 - x1
        hw.movss(R.xmm1, R.__dword_ptr[cMaxSep]);
        // rail camera active (cave Z ran recently): wall = ZoomFrac of the screen at full zoom-out
        var wFixed = hw.CreateLabel();
        hw.cmp(R.__dword_ptr[gZTick], 0); hw.jle(wFixed);
        hw.dec(R.__dword_ptr[gZTick]);
        hw.movss(R.xmm1, R.__dword_ptr[cWallK]); hw.divss(R.xmm1, R.__dword_ptr[gZNode]);
        hw.Label(ref wFixed);
        var wNoC = hw.CreateLabel();
        hw.cmp(R.__dword_ptr[gCUse], 0); hw.je(wNoC);
        hw.movss(R.xmm1, R.__dword_ptr[gCSep]);
        hw.Label(ref wNoC);
        hw.comiss(R.xmm0, R.xmm1); hw.ja(wTry1);        // d > MaxSep : #0 too far right of #1
        hw.xorps(R.xmm2, R.xmm2); hw.subss(R.xmm2, R.xmm1);
        hw.comiss(R.xmm0, R.xmm2); hw.jb(wNeg);         // d < -MaxSep: #0 too far left of #1
        hw.jmp(wSave);
        // d > MaxSep: if #0 moved right -> x0 = x1 + MaxSep, else if #1 moved left -> x1 = x0 - MaxSep
        hw.Label(ref wTry1);
        hw.movss(R.xmm3, R.__dword_ptr[R.ebp - 0x10]);
        hw.comiss(R.xmm3, R.__dword_ptr[gPrev0]); hw.jbe(wTry1n);
        hw.movss(R.xmm3, R.__dword_ptr[R.ebp - 0x20]); hw.addss(R.xmm3, R.xmm1); hw.movss(R.__dword_ptr[R.ebp - 0x10], R.xmm3);
        hw.mov(R.esi, R.ebx); hw.lea(R.eax, R.__dword_ptr[R.ebp - 0x10]); hw.jmp(wSet);
        hw.Label(ref wTry1n);
        hw.movss(R.xmm3, R.__dword_ptr[R.ebp - 0x20]);
        hw.comiss(R.xmm3, R.__dword_ptr[gPrev1]); hw.jae(wSave);
        hw.movss(R.xmm3, R.__dword_ptr[R.ebp - 0x10]); hw.subss(R.xmm3, R.xmm1); hw.movss(R.__dword_ptr[R.ebp - 0x20], R.xmm3);
        hw.mov(R.esi, R.edi); hw.lea(R.eax, R.__dword_ptr[R.ebp - 0x20]); hw.jmp(wSet);
        // d < -MaxSep: if #0 moved left -> x0 = x1 - MaxSep, else if #1 moved right -> x1 = x0 + MaxSep
        hw.Label(ref wNeg);
        var wNeg1 = hw.CreateLabel();
        hw.movss(R.xmm3, R.__dword_ptr[R.ebp - 0x10]);
        hw.comiss(R.xmm3, R.__dword_ptr[gPrev0]); hw.jae(wNeg1);
        hw.movss(R.xmm3, R.__dword_ptr[R.ebp - 0x20]); hw.subss(R.xmm3, R.xmm1); hw.movss(R.__dword_ptr[R.ebp - 0x10], R.xmm3);
        hw.mov(R.esi, R.ebx); hw.lea(R.eax, R.__dword_ptr[R.ebp - 0x10]); hw.jmp(wSet);
        hw.Label(ref wNeg1);
        hw.movss(R.xmm3, R.__dword_ptr[R.ebp - 0x20]);
        hw.comiss(R.xmm3, R.__dword_ptr[gPrev1]); hw.jbe(wSave);
        hw.movss(R.xmm3, R.__dword_ptr[R.ebp - 0x10]); hw.addss(R.xmm3, R.xmm1); hw.movss(R.__dword_ptr[R.ebp - 0x20], R.xmm3);
        hw.mov(R.esi, R.edi); hw.lea(R.eax, R.__dword_ptr[R.ebp - 0x20]); hw.jmp(wSet);
        // set position only: 004E9FF0(ecx = pos, edx = 00408F70(hero), 0, 0)
        hw.Label(ref wSet);
        hw.push(R.eax);                                 // keep pos ptr
        hw.push(0); hw.push(0);
        hw.mov(R.ecx, R.esi); hw.call(0x00408F70u);
        hw.mov(R.edx, R.eax);
        hw.mov(R.ecx, R.__dword_ptr[R.esp + 8]);
        hw.call(0x004E9FF0u);
        hw.pop(R.eax);
        hw.Label(ref wSave);
        hw.mov(R.eax, R.__dword_ptr[R.ebp - 0x10]); hw.mov(R.__dword_ptr[gPrev0], R.eax);
        hw.mov(R.eax, R.__dword_ptr[R.ebp - 0x20]); hw.mov(R.__dword_ptr[gPrev1], R.eax);
        hw.mov(R.__dword_ptr[gPrevOk], 1);
        hw.jmp(wOut);
        hw.Label(ref wDead);
        hw.mov(R.__dword_ptr[gPrevOk], 0);              // someone down: no wall, re-sample when both are up
        hw.Label(ref wOut);
        hw.pop(R.edi); hw.pop(R.esi); hw.pop(R.ebx);
        hw.mov(R.esp, R.ebp); hw.pop(R.ebp);
        hw.ret();
        byte[] codeW = Asm(hw, helperW);
        log.AppendFormat("helper W {0:X8} ({1} bytes)\n", helperW, codeW.Length);

        uint caveH = (uint)((helperW + codeW.Length + 15) & ~15);
        var h2 = new Assembler(32);
        var hDone = h2.CreateLabel();
        h2.pushad();
        h2.mov(R.eax, R.__dword_ptr[R.ebp + 8]);
        h2.mov(R.__dword_ptr[gDt], R.eax);              // dt
        h2.mov(R.esi, R.__dword_ptr[R.ebp - 0x14]);
        h2.mov(R.esi, R.__dword_ptr[R.esi + 8]);        // session
        h2.mov(R.ecx, R.esi); h2.mov(R.edx, R.__dword_ptr[R.ecx]); h2.call(R.__dword_ptr[R.edx + 0x30]);
        h2.cmp(R.eax, 2); h2.jb(hDone);
        h2.push(0); h2.mov(R.ecx, R.esi); h2.mov(R.edx, R.__dword_ptr[R.ecx]); h2.call(R.__dword_ptr[R.edx + 0x2C]);
        h2.mov(R.ebx, R.eax);                           // hero #0
        h2.push(1); h2.mov(R.ecx, R.esi); h2.mov(R.edx, R.__dword_ptr[R.ecx]); h2.call(R.__dword_ptr[R.edx + 0x2C]);
        h2.mov(R.edi, R.eax);                           // hero #1
        h2.test(R.ebx, R.ebx); h2.jz(hDone);
        h2.test(R.edi, R.edi); h2.jz(hDone);
        h2.push(gT0); h2.push(R.edi); h2.push(R.ebx); h2.call(helperP); h2.add(R.esp, 12);
        h2.push(gT1); h2.push(R.ebx); h2.push(R.edi); h2.call(helperP); h2.add(R.esp, 12);
        h2.push(R.edi); h2.push(R.ebx); h2.call(helperQ); h2.add(R.esp, 8);
        h2.push(R.edi); h2.push(R.ebx); h2.call(helperW); h2.add(R.esp, 8);
        h2.Label(ref hDone);
        h2.popad();
        h2.mov(R.esi, R.__dword_ptr[R.ebp - 4]);        // replaced instructions
        h2.call(0x004D28F0u);
        h2.jmp(0x0076A82Bu);                            // continues into cave G's hook
        byte[] codeH = Asm(h2, caveH);
        log.AppendFormat("cave H {0:X8} ({1} bytes)\n", caveH, codeH.Length);
        if (caveH + codeH.Length > gPanel2) throw new Exception("caves overflow into data area");

        // ---- cave I: Survival lobby setup (0073E020) writes mode 2. For levels whose paramfile is "coop"
        // (the campaign levels install.ps1 adds to levels.lua) write mode 1 instead: campaign game mode AND
        // campaign screen (both are chosen from setup+164h: 0076B940 / 0076FE00), with both players, characters,
        // skins, weapons and devices picked in the lobby.
        Expect(0x0073E088, new byte[] { 0xC7, 0x81, 0x64, 0x01, 0x00, 0x00, 0x02, 0x00, 0x00, 0x00 });
        uint caveI = (uint)((caveH + codeH.Length + 15) & ~15);
        var ci = new Assembler(32);
        var iSurv = ci.CreateLabel(); var iSet = ci.CreateLabel();
        ci.pushad();
        ci.mov(R.ebx, 2);
        ci.mov(R.eax, R.__dword_ptr[R.ebp - 0x10]);     // level info
        ci.test(R.eax, R.eax);
        ci.jz(iSet);
        ci.lea(R.ecx, R.__dword_ptr[R.eax + 0xC8]);     // paramfile string
        ci.call(0x00402590u);                           // c_str
        ci.test(R.eax, R.eax);
        ci.jz(iSet);
        ci.cmp(R.__dword_ptr[R.eax], 0x706F6F63);       // "coop"
        ci.jne(iSet);
        ci.cmp(R.__byte_ptr[R.eax + 4], 0);
        ci.jne(iSet);
        ci.mov(R.ebx, 1);                               // campaign
        ci.Label(ref iSet);
        ci.mov(R.ecx, R.__dword_ptr[R.ebp + 8]);
        ci.mov(R.__dword_ptr[R.ecx + 0x164], R.ebx);
        ci.popad();
        ci.jmp(0x0073E092u);
        byte[] codeI = Asm(ci, caveI);
        log.AppendFormat("cave I {0:X8} ({1} bytes)\n", caveI, codeI.Length);
        if (caveI + codeI.Length > gPanel2) throw new Exception("caves overflow into data area");

        // ---- cave J: campaign level chosen (main menu 0074CE30; level INDEX in [ebp-0Ch] — [ebp-10h] is a pointer;
        // campaign object [ebp-4], menu [ebp-28h]). Show the shared modal dialog in Yes/No mode with custom labels:
        // "КАМПАНИЯ / СКОЛЬКО ИГРОКОВ? / [A] 2 ИГРОКА / [B] 1 ИГРОК". The answer goes to cave L.
        // Texts use the game's Latin look-alike font encoding (e.g. "TEMHAr dOPOfA dOMOj").
        Expect(0x0074CEBE, new byte[] { 0x83, 0x7D, 0xFC, 0x00, 0x74, 0x28 });
        uint gPending = caveVa + 0x1F38, gArg1 = caveVa + 0x1F3C, gArg2 = caveVa + 0x1F40, gArg3 = caveVa + 0x1F44;
        uint gMenu = caveVa + 0x1F48, gBypass = caveVa + 0x1F4C;              // gSolo = caveVa + 0x1F50 (used in cave A)
        uint sTitle = caveVa + 0x1F60, sText = caveVa + 0x1F70, sBtnA = caveVa + 0x1F88, sBtnB = caveVa + 0x1FA0;
        uint caveL = caveVa + 0x1C00;
        uint caveJ = (uint)((caveI + codeI.Length + 15) & ~15);
        var cj = new Assembler(32);
        var jOrig = cj.CreateLabel();
        cj.pushad();
        cj.cmp(R.__byte_ptr[gBypass], 0); cj.jne(jOrig);  // cave L re-entering for "1 player"
        cj.mov(R.eax, R.__dword_ptr[R.ebp - 4]);
        cj.test(R.eax, R.eax); cj.jz(jOrig);
        cj.mov(R.eax, R.__dword_ptr[R.ebp - 0x0C]);     // campaign level index
        cj.cmp(R.eax, 8); cj.jae(jOrig);
        cj.add(R.eax, 100);
        cj.mov(R.__dword_ptr[gPending], R.eax);         // lobby level id
        cj.mov(R.eax, R.__dword_ptr[R.ebp + 8]); cj.mov(R.__dword_ptr[gArg1], R.eax);
        cj.mov(R.eax, R.__dword_ptr[R.ebp + 0x0C]); cj.mov(R.__dword_ptr[gArg2], R.eax);
        cj.mov(R.eax, R.__dword_ptr[R.ebp + 0x10]); cj.mov(R.__dword_ptr[gArg3], R.eax);
        cj.mov(R.esi, R.__dword_ptr[R.ebp - 0x28]);     // main menu screen
        cj.mov(R.__dword_ptr[gMenu], R.esi);
        // shared modal dialog: frontend [menu+0Ch] -> +4 smartptr -> +4 smartptr (as 0076F2C0)
        cj.mov(R.ecx, R.__dword_ptr[R.esi + 0x0C]);
        cj.add(R.ecx, 4); cj.call(0x00462ED0u);
        cj.add(R.eax, 4); cj.mov(R.ecx, R.eax); cj.call(0x00462ED0u);
        cj.mov(R.edi, R.eax);                           // dialog
        cj.push(3); cj.mov(R.ecx, R.edi); cj.call(0x0073A690u);              // Yes/No mode
        cj.push(sText); cj.push(sTitle); cj.mov(R.ecx, R.edi); cj.call(0x0073AB90u);   // (title, text)
        cj.lea(R.eax, R.__dword_ptr[R.edi + 0xAC]); cj.mov(R.ecx, sBtnA); cj.call(0x005EE740u);  // A label (result 2)
        cj.lea(R.eax, R.__dword_ptr[R.edi + 0xE0]); cj.mov(R.ecx, sBtnB); cj.call(0x005EE740u);  // B label
        cj.sub(R.esp, 8);                               // delegate temp
        cj.mov(R.eax, R.esp);
        cj.push(caveL); cj.push(R.esi); cj.push(R.eax);
        cj.call(0x0044DC10u);                           // make member delegate (menu, cave L), cdecl
        cj.add(R.esp, 0x0C);
        cj.push(R.eax); cj.mov(R.ecx, R.edi); cj.call(0x0073A180u);           // add close callback
        cj.add(R.esp, 8);
        cj.mov(R.ecx, R.edi); cj.call(0x005EBC90u);      // show
        cj.popad();
        cj.mov(R.esp, R.ebp); cj.pop(R.ebp);
        cj.ret(0x0C);                                   // 0074CE30 is thiscall, 3 args
        cj.Label(ref jOrig);
        cj.popad();
        cj.cmp(R.__dword_ptr[R.ebp - 4], 0);            // replaced instructions
        cj.je(0x0074CEECu);
        cj.jmp(0x0074CEC4u);
        byte[] codeJ = Asm(cj, caveJ);
        log.AppendFormat("cave J {0:X8} ({1} bytes)\n", caveJ, codeJ.Length);

        // ---- cave L: dialog result (thiscall, this = menu, arg = button; A = 2).
        var cl = new Assembler(32);
        var lOne = cl.CreateLabel(); var lDone = cl.CreateLabel();
        cl.push(R.ebp); cl.mov(R.ebp, R.esp); cl.pushad();
        cl.mov(R.esi, R.__dword_ptr[gMenu]);
        cl.test(R.esi, R.esi); cl.jz(lDone);
        cl.cmp(R.__dword_ptr[R.ebp + 8], 2); cl.jne(lOne);
        // two players: local multiplayer lobby (cave K selects gPending there)
        cl.mov(R.__byte_ptr[caveVa + 0x1F50], 0);
        cl.mov(R.__byte_ptr[R.esi + 0xC08], 0);         // like the Survival button
        cl.sub(R.esp, 8);
        cl.mov(R.__dword_ptr[R.esp], 0);
        cl.mov(R.eax, R.__dword_ptr[R.esi + 0x14]);     // device of the player who pressed Campaign
        cl.mov(R.__dword_ptr[R.esp + 4], R.eax);
        cl.mov(R.eax, R.esp); cl.push(R.eax);
        cl.mov(R.ecx, R.esi); cl.call(0x0074DA20u);      // "localMultiBtn": host local session -> lobby
        cl.add(R.esp, 8);
        cl.jmp(lDone);
        cl.Label(ref lOne);
        // one player: original flow (loadout screen), no automatic P2
        cl.mov(R.__dword_ptr[gPending], 0);
        cl.mov(R.__byte_ptr[caveVa + 0x1F50], 1);       // gSolo, consumed by cave A
        cl.mov(R.__byte_ptr[gBypass], 1);
        cl.push(R.__dword_ptr[gArg3]); cl.push(R.__dword_ptr[gArg2]); cl.push(R.__dword_ptr[gArg1]);
        cl.mov(R.ecx, R.esi); cl.call(0x0074CE30u);
        cl.mov(R.__byte_ptr[gBypass], 0);
        cl.Label(ref lDone);
        cl.mov(R.__dword_ptr[gMenu], 0);
        cl.popad(); cl.pop(R.ebp);
        cl.ret(4);
        byte[] codeL = Asm(cl, caveL);
        log.AppendFormat("cave L {0:X8} ({1} bytes)\n", caveL, codeL.Length);
        if (caveL + codeL.Length > gPanel2) throw new Exception("cave L overflows into data area");

        // ---- cave K: right after the lobby screen is constructed (0076F8B0, object in [ebp-40h]) select the level id.
        Expect(0x0076F9AE, new byte[] { 0x8B, 0x55, 0xC0, 0x89, 0x55, 0xE4 });
        uint caveK = (uint)((caveJ + codeJ.Length + 15) & ~15);
        var ck = new Assembler(32);
        var kSkip = ck.CreateLabel();
        uint gLobby = caveVa + 0x1F54;
        ck.mov(R.edx, R.__dword_ptr[R.ebp - 0x40]);
        ck.mov(R.__dword_ptr[gLobby], R.edx);           // remember lobby; cave M picks the level once it is set up
        ck.Label(ref kSkip);
        ck.mov(R.edx, R.__dword_ptr[R.ebp - 0x40]);     // replaced instructions
        ck.mov(R.__dword_ptr[R.ebp - 0x1C], R.edx);
        ck.jmp(0x0076F9B4u);
        byte[] codeK = Asm(ck, caveK);
        log.AppendFormat("cave K {0:X8} ({1} bytes)\n", caveK, codeK.Length);
        if (caveK + codeK.Length > caveL) throw new Exception("caves overflow into cave L");

        // ---- cave M: end of 0076F8B0 (lobby built and registered): if a campaign level is pending, call the
        // lobby's own "level selected" handler 0073DB40(?, id, ?) (sets +125Ch and advances to player join), ret 0Ch.
        Expect(0x0076FA6A, new byte[] { 0xE8 });
        uint caveM = (uint)((caveK + codeK.Length + 15) & ~15);
        var cm = new Assembler(32);
        var mSkip = cm.CreateLabel();
        cm.call(0x0073A180u);                           // replaced call (ecx already set)
        cm.pushad();
        cm.mov(R.eax, R.__dword_ptr[gPending]);
        cm.test(R.eax, R.eax); cm.jz(mSkip);
        cm.mov(R.ecx, R.__dword_ptr[gLobby]);
        cm.test(R.ecx, R.ecx); cm.jz(mSkip);
        cm.mov(R.__dword_ptr[gPending], 0);
        cm.mov(R.__dword_ptr[gLobby], 0);
        cm.push(0); cm.push(R.eax); cm.push(0);
        cm.call(0x0073DB40u);
        cm.Label(ref mSkip);
        cm.popad();
        cm.jmp(0x0076FA6Fu);
        byte[] codeM = Asm(cm, caveM);
        log.AppendFormat("cave M {0:X8} ({1} bytes)\n", caveM, codeM.Length);
        if (caveM + codeM.Length > caveL) throw new Exception("caves overflow into cave L");

        // ---- cave N: the lobby screen is created once and reused, so select the pending campaign level every time
        // the lobby is entered: GoToLobby 0076FA80, after its final show call (0076FAC2 call 005EBC90).
        Expect(0x0076FAC2, new byte[] { 0xE8 });
        uint caveN = (uint)((caveM + codeM.Length + 15) & ~15);
        var cn = new Assembler(32);
        var nSkip = cn.CreateLabel();
        cn.call(0x005EBC90u);                           // replaced call
        cn.pushad();
        cn.mov(R.eax, R.__dword_ptr[gPending]);
        cn.test(R.eax, R.eax); cn.jz(nSkip);
        cn.mov(R.ecx, R.__dword_ptr[gLobby]);
        cn.test(R.ecx, R.ecx); cn.jz(nSkip);
        cn.mov(R.__dword_ptr[gPending], 0);
        cn.mov(R.ebx, R.eax);                           // level id
        cn.mov(R.esi, R.ecx);                           // lobby
        cn.lea(R.ecx, R.__dword_ptr[R.esi + 0x1254]);   // lobby's level select screen (smart ptr)
        cn.call(0x00462ED0u);
        cn.test(R.eax, R.eax);
        var nNoLs = cn.CreateLabel();
        cn.jz(nNoLs);
        cn.call(0x005EBCA0u);                           // close it (eax = screen), as when a level is picked
        cn.Label(ref nNoLs);
        cn.push(0); cn.push(R.ebx); cn.push(0);
        cn.mov(R.ecx, R.esi);
        cn.call(0x0073DB40u);                           // lobby "level selected" (ret 0Ch)
        cn.Label(ref nSkip);
        cn.popad();
        cn.jmp(0x0076FAC7u);
        byte[] codeN = Asm(cn, caveN);
        log.AppendFormat("cave N {0:X8} ({1} bytes)\n", caveN, codeN.Length);
        // ---- cave Z: rail camera (RailCamera::Update 00530270) zoom-out for co-op, like Shank 1's MultiplayerRailCamera.
        // At 00530517 the camera eases its zoom [cam+50h] toward the rail node zoom [[esi]+0Ch] (visible width = 1280/zoom).
        // With 2 live heroes the target becomes min(node, 1280*fx/dx, 720*fy/dy), but never below node*ZoomMin
        // (at most 1/ZoomMin times further out). The node zoom is published for helper W (wall at full zoom-out).
        Expect(0x00530517, new byte[] { 0x8B, 0x0E, 0xD9, 0x41, 0x0C, 0x83, 0xEC, 0x08 });   // mov ecx,[esi]; fld [ecx+0Ch]; sub esp,8
        uint caveZ = (uint)((caveN + codeN.Length + 15) & ~15);
        var cz = new Assembler(32);
        var zDone = cz.CreateLabel();
        cz.pushad();
        cz.mov(R.ecx, R.__dword_ptr[R.esi]);
        cz.mov(R.eax, R.__dword_ptr[R.ecx + 0x0C]);
        cz.mov(R.__dword_ptr[gZNode], R.eax);
        cz.mov(R.__dword_ptr[gZOut], R.eax);
        cz.mov(R.__dword_ptr[gZTick], 3);
        cz.mov(R.__dword_ptr[gZCoop], 0);
        cz.mov(R.esi, R.__dword_ptr[R.ebp + 8]);        // player list (session-like: +30h count, +2Ch hero(i))
        cz.test(R.esi, R.esi); cz.jz(zDone);
        cz.mov(R.ecx, R.esi); cz.mov(R.edx, R.__dword_ptr[R.ecx]); cz.call(R.__dword_ptr[R.edx + 0x30]);
        cz.cmp(R.eax, 2); cz.jb(zDone);
        cz.push(0); cz.mov(R.ecx, R.esi); cz.mov(R.edx, R.__dword_ptr[R.ecx]); cz.call(R.__dword_ptr[R.edx + 0x2C]);
        cz.mov(R.ebx, R.eax);
        cz.push(1); cz.mov(R.ecx, R.esi); cz.mov(R.edx, R.__dword_ptr[R.ecx]); cz.call(R.__dword_ptr[R.edx + 0x2C]);
        cz.mov(R.edi, R.eax);
        cz.test(R.ebx, R.ebx); cz.jz(zDone);
        cz.test(R.edi, R.edi); cz.jz(zDone);
        cz.mov(R.esi, R.ebx); cz.call(0x004D28F0u); cz.test(R.al, R.al); cz.jnz(zDone);
        cz.mov(R.esi, R.edi); cz.call(0x004D28F0u); cz.test(R.al, R.al); cz.jnz(zDone);
        cz.mov(R.__dword_ptr[gZCoop], 1);              // 2 live heroes (used by cave Y next frame)
        cz.push(gZPos);
        cz.mov(R.ecx, R.ebx); cz.call(0x004169C0u); cz.push(R.eax); cz.call(0x004E7C50u);
        cz.push(gZPos + 8);
        cz.mov(R.ecx, R.edi); cz.call(0x004169C0u); cz.push(R.eax); cz.call(0x004E7C50u);
        cz.movss(R.xmm0, R.__dword_ptr[gZPos]); cz.subss(R.xmm0, R.__dword_ptr[gZPos + 8]);
        cz.andps(R.xmm0, R.__xmmword_ptr[caveVa + 0x1FD0]);   // |dx|
        cz.maxss(R.xmm0, R.__dword_ptr[cZOne]);
        cz.movss(R.xmm1, R.__dword_ptr[cZW]); cz.divss(R.xmm1, R.xmm0);   // 1280*fx/dx
        cz.movss(R.xmm0, R.__dword_ptr[gZPos + 4]); cz.subss(R.xmm0, R.__dword_ptr[gZPos + 12]);
        cz.andps(R.xmm0, R.__xmmword_ptr[caveVa + 0x1FD0]);   // |dy|
        cz.maxss(R.xmm0, R.__dword_ptr[cZOne]);
        cz.movss(R.xmm2, R.__dword_ptr[cZH]); cz.divss(R.xmm2, R.xmm0);   // 720*fy/dy
        cz.minss(R.xmm1, R.xmm2);
        cz.minss(R.xmm1, R.__dword_ptr[gZNode]);
        cz.movss(R.xmm2, R.__dword_ptr[gZNode]); cz.mulss(R.xmm2, R.__dword_ptr[cZMin]);
        cz.maxss(R.xmm1, R.xmm2);
        cz.movss(R.__dword_ptr[gZOut], R.xmm1);
        cz.Label(ref zDone);
        cz.popad();
        cz.mov(R.ecx, R.__dword_ptr[R.esi]);            // keep ecx as the original code left it
        cz.fld(R.__dword_ptr[gZOut]);
        cz.sub(R.esp, 8);
        cz.jmp(0x0053051Fu);
        byte[] codeZ = Asm(cz, caveZ);
        log.AppendFormat("cave Z {0:X8} ({1} bytes)\n", caveZ, codeZ.Length);

        // ---- cave Y: the rail camera leads in hero #0's facing direction ([esp+18h] = look-ahead offset passed to
        // 005308C0). In co-op that pushes the other hero off-screen, so scale it by LookAhead (0 = centred).
        Expect(0x005304E1, new byte[] { 0xD9, 0x44, 0x24, 0x18, 0x51 });   // fld [esp+18h]; push ecx
        uint caveY = (uint)((caveZ + codeZ.Length + 15) & ~15);
        var cy = new Assembler(32);
        var ySkip = cy.CreateLabel();
        cy.fld(R.__dword_ptr[R.esp + 0x18]);
        cy.cmp(R.__dword_ptr[gZCoop], 0); cy.je(ySkip);
        cy.fmul(R.__dword_ptr[cLookK]);
        cy.Label(ref ySkip);
        cy.push(R.ecx);
        cy.jmp(0x005304E6u);
        byte[] codeY = Asm(cy, caveY);
        log.AppendFormat("cave Y {0:X8} ({1} bytes)\n", caveY, codeY.Length);
        // ---- cave P: end of PositionalCamera::Update (0052EE10; zoom [cam+50h] = max(.2,[cam+60h]), centre [cam+48h]).
        // Publishes the static frame for helper W.
        Expect(0x0052EE47, new byte[] { 0xD9, 0x5E, 0x50, 0x5E, 0x83, 0xC4, 0x08, 0xC2, 0x08, 0x00 });
        uint caveP = (uint)((caveY + codeY.Length + 15) & ~15);
        var cp = new Assembler(32);
        cp.fstp(R.__dword_ptr[R.esi + 0x50]);
        cp.mov(R.eax, R.__dword_ptr[R.esi + 0x50]); cp.mov(R.__dword_ptr[gCZoom], R.eax);
        cp.mov(R.eax, R.__dword_ptr[R.esi + 0x48]); cp.mov(R.__dword_ptr[gCX], R.eax);
        cp.mov(R.__dword_ptr[gCTick], 3);
        cp.pop(R.esi); cp.add(R.esp, 8); cp.ret(8);
        byte[] codeP2 = Asm(cp, caveP);
        log.AppendFormat("cave P {0:X8} ({1} bytes)\n", caveP, codeP2.Length);
        if (caveP + codeP2.Length > gCTick) throw new Exception("caves overflow into cave P data");
        // ---- cave T: tile upload (004A2560, D3DXLoadSurfaceFromMemory at 004A25FE) used the pool texture's size for the
        // source rect/pitch. Use the tile file's own size (header at [job+19Ch]+8) and, if it differs from the pool,
        // let D3DX scale it (filter LINEAR instead of NONE). So vanilla 256 tiles still load into a 512/1024 pool.
        Expect(0x004A25BF, new byte[] { 0x8B, 0x54, 0x24, 0x4C, 0x8B, 0x44, 0x24, 0x48, 0x33, 0xC9, 0x51, 0x89, 0x54, 0x24, 0x30, 0x6A, 0x01 });
        uint gFilt = caveVa + 0x1BDC;
        uint caveT = (uint)((caveP + codeP2.Length + 15) & ~15);
        var ct = new Assembler(32);
        var tSame = ct.CreateLabel(); var tDiff = ct.CreateLabel();
        ct.mov(R.edx, R.__dword_ptr[R.esp + 0x54]);     // job
        ct.mov(R.edx, R.__dword_ptr[R.edx + 0x19C]);    // file buffer
        ct.movzx(R.eax, R.__word_ptr[R.edx + 8]);       // file mip0 width
        ct.movzx(R.ecx, R.__word_ptr[R.edx + 0x0A]);    // file mip0 height
        ct.mov(R.__dword_ptr[gFilt], 1);                // D3DX_FILTER_NONE
        ct.cmp(R.eax, R.__dword_ptr[R.esp + 0x48]); ct.jne(tDiff);
        ct.cmp(R.ecx, R.__dword_ptr[R.esp + 0x4C]); ct.je(tSame);
        ct.Label(ref tDiff);
        ct.mov(R.__dword_ptr[gFilt], 3);                // D3DX_FILTER_LINEAR
        ct.mov(R.__dword_ptr[R.esp + 0x48], R.eax);     // desc.Width/Height := file size (source rect + pitch)
        ct.mov(R.__dword_ptr[R.esp + 0x4C], R.ecx);
        ct.Label(ref tSame);
        ct.mov(R.edx, R.__dword_ptr[R.esp + 0x4C]);
        ct.mov(R.eax, R.__dword_ptr[R.esp + 0x48]);
        ct.xor(R.ecx, R.ecx);
        ct.push(R.ecx);
        ct.mov(R.__dword_ptr[R.esp + 0x30], R.edx);
        ct.push(R.__dword_ptr[gFilt]);
        ct.jmp(0x004A25D0u);
        byte[] codeT = Asm(ct, caveT);
        log.AppendFormat("cave T {0:X8} ({1} bytes)\n", caveT, codeT.Length);
        if (caveT + codeT.Length > gCTick) throw new Exception("caves overflow into cave P data");
        if (caveY + codeY.Length > caveL) throw new Exception("caves overflow into cave L");
        if (caveL + codeL.Length > caveVa + 0x1EA0) throw new Exception("cave L overflows into the 'continue' string");

        // ---- "|FORWARD ПРОДОЛЖИТЬ" prompt (new weapon / tutorial cards; string at 00900084) shows its last letter cut
        //      ("ПРОДОЛЖИТ"), like the difficulty prompt. No zero padding after it in place, so a copy with a trailing
        //      space (the engine drops the space instead) goes to .coop+0x1EA0 and both "push 00900084" use it.
        uint sContinue = caveVa + 0x1EA0;
        foreach (uint pva in new uint[] { 0x0077652E, 0x0077F8FD })
        {
            Expect(pva, new byte[] { 0x68, 0x84, 0x00, 0x90, 0x00 });
            W((int)VaToOff(pva + 1), sContinue);
        }

        // ---- write section
        var sec = new byte[size];
        Array.Copy(clone, 0, sec, cloneVa - caveVa, clone.Length);
        Array.Copy(codeA, 0, sec, caveA - caveVa, codeA.Length);
        Array.Copy(codeB, 0, sec, caveB - caveVa, codeB.Length);
        Array.Copy(codeC, 0, sec, caveC - caveVa, codeC.Length);
        Array.Copy(codeD, 0, sec, caveD - caveVa, codeD.Length);
        Array.Copy(codeE, 0, sec, caveE - caveVa, codeE.Length);
        Array.Copy(codeF, 0, sec, caveF - caveVa, codeF.Length);
        Array.Copy(codeG, 0, sec, caveG - caveVa, codeG.Length);
        Array.Copy(codeP, 0, sec, helperP - caveVa, codeP.Length);
        Array.Copy(codeQ, 0, sec, helperQ - caveVa, codeQ.Length);
        Array.Copy(codeR, 0, sec, caveR - caveVa, codeR.Length);
        Array.Copy(codeR2, 0, sec, caveR2 - caveVa, codeR2.Length);
        Array.Copy(codeR3, 0, sec, caveR3 - caveVa, codeR3.Length);
        Array.Copy(codeW, 0, sec, helperW - caveVa, codeW.Length);
        Array.Copy(BitConverter.GetBytes(MaxSep), 0, sec, 0x1F58, 4);                 // invisible wall: max horizontal gap
        Array.Copy(BitConverter.GetBytes(RunTime), 0, sec, 0x1FE8, 4);                // auto-run time cap, s
        Array.Copy(BitConverter.GetBytes(RunStop), 0, sec, 0x1FF0, 4);                // stop running this far behind the leader
        Array.Copy(BitConverter.GetBytes(LeashDist), 0, sec, 0x1FC0, 4);              // leash distance (level units)
        Array.Copy(BitConverter.GetBytes(LeashTime), 0, sec, 0x1FC4, 4);              // leash time, s
        Array.Copy(BitConverter.GetBytes(LeashBehind), 0, sec, 0x1FCC, 4);            // re-enter this far behind the leader
        for (int i = 0; i < 4; i++) Array.Copy(BitConverter.GetBytes(0x7FFFFFFF), 0, sec, 0x1FD0 + 4 * i, 4);   // abs mask (16 bytes, aligned)
        Array.Copy(codeH, 0, sec, caveH - caveVa, codeH.Length);
        Array.Copy(codeI, 0, sec, caveI - caveVa, codeI.Length);
        Array.Copy(codeJ, 0, sec, caveJ - caveVa, codeJ.Length);
        Array.Copy(codeK, 0, sec, caveK - caveVa, codeK.Length);
        Array.Copy(codeL, 0, sec, caveL - caveVa, codeL.Length);
        Array.Copy(codeM, 0, sec, caveM - caveVa, codeM.Length);
        Array.Copy(codeN, 0, sec, caveN - caveVa, codeN.Length);
        Array.Copy(codeZ, 0, sec, caveZ - caveVa, codeZ.Length);
        Array.Copy(BitConverter.GetBytes(1280f * ZoomFrac), 0, sec, 0x1ECC, 4);       // 1280 * fraction of screen width the gap may use
        Array.Copy(BitConverter.GetBytes(720f * ZoomFracY), 0, sec, 0x1ED0, 4);
        Array.Copy(BitConverter.GetBytes(ZoomMin), 0, sec, 0x1ED4, 4);                // min zoom = node zoom * this (0.5 = 2x out)
        Array.Copy(BitConverter.GetBytes(1280f * ZoomFrac / ZoomMin), 0, sec, 0x1ED8, 4);   // wall = this / node zoom
        Array.Copy(BitConverter.GetBytes(1.0f), 0, sec, 0x1EDC, 4);
        Array.Copy(codeY, 0, sec, caveY - caveVa, codeY.Length);
        Array.Copy(BitConverter.GetBytes(LookAhead), 0, sec, 0x1EF4, 4);              // co-op rail look-ahead scale
        Array.Copy(codeP2, 0, sec, caveP - caveVa, codeP2.Length);
        Array.Copy(codeT, 0, sec, caveT - caveVa, codeT.Length);
        Array.Copy(BitConverter.GetBytes(640f * ZoomFrac), 0, sec, 0x1BCC, 4);        // half frame = this / zoom
        Array.Copy(BitConverter.GetBytes(1280f * EdgeJoin), 0, sec, 0x1BD0, 4);       // partner this close to the edge lets you through
        foreach (var kv in new[] {
            new KeyValuePair<uint, string>(sTitle, "KAMhAHir"),             // КАМПАНИЯ
            new KeyValuePair<uint, string>(sText, "CKOlpKO ifPOKOB?"),      // СКОЛЬКО ИГРОКОВ?
            new KeyValuePair<uint, string>(sBtnA, "|FORWARD 2 ifPOKA"),     // [A] 2 ИГРОКА
            new KeyValuePair<uint, string>(sBtnB, "|CANCEL 1 ifPOK"),       // [B] 1 ИГРОК
            new KeyValuePair<uint, string>(sContinue, "|FORWARD hPOdOlgiTp ") })   // [A] ПРОДОЛЖИТЬ + space
        { var bs = System.Text.Encoding.ASCII.GetBytes(kv.Value + "\0"); Array.Copy(bs, 0, sec, kv.Key - caveVa, bs.Length); }
        Array.Copy(BitConverter.GetBytes(2.5f), 0, sec, 0x1F2C, 4);                   // pit respawn delay, s
        Array.Copy(BitConverter.GetBytes(400.0f), 0, sec, 0x1F30, 4);                 // "fell" = this far below partner
        Array.Copy(BitConverter.GetBytes(0.1f), 0, sec, 0x1F34, 4);                   // health after pit respawn (owner asked for 10%)
        var pn = System.Text.Encoding.ASCII.GetBytes("playeru2\0"); Array.Copy(pn, 0, sec, sPanelName - caveVa, pn.Length);
        Array.Copy(BitConverter.GetBytes(70.0f), 0, sec, 0x1F08, 4);                  // P2 x offset from P1
        var nb = new byte[newRaw + size];
        Array.Copy(B, nb, B.Length);
        Array.Copy(sec, 0, nb, newRaw, size);
        B = nb;
        int h = sh + nsec * 40;
        var name = System.Text.Encoding.ASCII.GetBytes(".coop\0\0\0"); Array.Copy(name, 0, B, h, 8);
        W(h + 8, size); W(h + 12, newRva); W(h + 16, size); W(h + 20, newRaw);
        W(h + 24, 0); W(h + 28, 0); W(h + 32, 0); W(h + 36, 0xE0000020);   // code | exec | read | write
        B[Pe + 6] = (byte)(nsec + 1); B[Pe + 7] = 0;
        W(Pe + 24 + 56, newRva + size);                 // SizeOfImage
        int dllch = Pe + 24 + 70; ushort dc = BitConverter.ToUInt16(B, dllch);
        dc = (ushort)(dc & ~0x40); B[dllch] = (byte)dc; B[dllch + 1] = (byte)(dc >> 8);   // no ASLR: caves use absolute addresses
        W(Pe + 24 + 64, 0);                             // checksum

        // ---- hooks
        Jmp(0x0074D019, caveA, 9);
        Jmp(0x0076B62A, caveB, 7);
        Jmp(0x007585DE, caveC, 6);
        Jmp(0x00758328, caveD, 8);
        Jmp(0x0075795E, caveE, 7);
        Jmp(0x0076B6C0, caveF, 5);
        Jmp(0x0076A82B, caveG, 7);
        Jmp(0x0076A823, caveH, 8);
        Jmp(0x0073E088, caveI, 10);
        Jmp(0x0074CEBE, caveJ, 6);
        Jmp(0x0076F9AE, caveK, 6);
        Jmp(0x0076FA6A, caveM, 5);
        Jmp(0x0076FAC2, caveN, 5);
        Jmp(0x00530517, caveZ, 8);
        Jmp(0x005304E1, caveY, 5);
        Jmp(0x0052EE47, caveP, 10);
        if (TileSize != 256) Jmp(0x004A25BF, caveT, 17);
        Jmp(0x0075529E, caveR, 7);
        Jmp(0x007366BA, caveR2, 7);
        Jmp(0x00735797, caveR3, 7);

        File.WriteAllBytes(dst, B);
        log.AppendFormat("wrote {0}\n", dst);
        return log.ToString();
    }
}
