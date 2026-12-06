// tests\keyboard.cs - live harness for LegionKeyboard.  Usage: test-keyboard.exe [read|write|write2|fixlen]
// Build: build.ps1 -Test keyboard -Src Devices.cs,DeviceException.cs,LegionKeyboard.cs   (Devices.cs: LegionKeyboard.Models)
// read  (default): enumerates collections, reads brightness, profile, logo, layout, all profile effects (raw + parsed). No writes.
// write: brightness change+restore, then static colour on active profile + exact restore of the original effect bytes.
using System;
using System.Linq;
using System.Threading;
using Perifericious;

static class KeyboardTest
{
    static int fails = 0;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "  PASS " : "  FAIL ") + what); if (!ok) fails++; }

    // Compare effect payloads: bytes 4..len (profile + effects), ignoring byte 1 (op) and byte 2 (length).
    static int PayloadLen(byte[] b) { int p; KeyboardEffectsEnd(b, out p); return p; }
    static void KeyboardEffectsEnd(byte[] b, out int end)
    {
        int i = 7, last = 1;
        while (i + 15 < b.Length)
        {
            int no = b[i]; if (no < last) break; last = no;
            i += 14; int nc = b[i++]; i += 3 * nc; int nk = b[i++]; i += 2 * nk;
        }
        end = i;
    }
    static int diffCount(byte[] a, byte[] b) { int n = 0; for (int i = 3; i < 960; i++) if (a[i] != b[i]) n++; return n; }

    static bool SamePayload(byte[] a, byte[] b)
    {
        int la = PayloadLen(a), lb = PayloadLen(b);
        if (la != lb) return false;
        for (int i = 4; i < la; i++) if (a[i] != b[i]) return false;
        return true;
    }

    static int Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0] : "read";
        Console.WriteLine("Collections for vid_048d pid_c9xx:");
        foreach (var i in Hid.Find("vid_048d", "pid_c9")) Console.WriteLine("  " + i + "  " + i.Path);

        Console.WriteLine("Spectrum IsPresent (passive): " + LegionKeyboard.IsPresent() + "   catalog entries: " + LegionKeyboard.Models.Count());
        var kb = LegionKeyboard.TryOpen();
        if (kb == null) { Console.WriteLine("Keyboard not found / not compatible"); return 2; }
        using (kb)
        {
            Console.WriteLine("Kind: " + kb.Kind + "  Product: " + kb.Product);
            Console.WriteLine("Layout: {0}x{1} => {2}, {3}; keys={4} extra={5}", kb.LayoutWidth, kb.LayoutHeight, kb.LayoutName, kb.KeyboardLayout, kb.KeyCodes.Length, kb.ExtraKeyCodes.Length);
            Console.WriteLine("  main keys: " + string.Join(" ", kb.KeyCodes.Select(k => k.ToString("X2")).ToArray()));
            Console.WriteLine("  extra keys: " + string.Join(" ", kb.ExtraKeyCodes.Select(k => k.ToString("X2")).ToArray()));
            Console.WriteLine("Compat reply: " + LegionKeyboard.Hex(kb.RawQuery(0xD1), 16));
            int bri = kb.GetBrightness(), prof = kb.GetProfile();
            Console.WriteLine("Brightness: " + bri + "   Profile: " + prof);
            try { Console.WriteLine("Logo: " + kb.GetLogo() + "  raw " + LegionKeyboard.Hex(kb.RawQuery(0xA5), 8)); } catch (Exception e) { Console.WriteLine("Logo read failed: " + e.Message); }
            for (int p = 1; p <= 6; p++)
            {
                var raw = kb.GetProfileEffectsRaw(p);
                int pl = PayloadLen(raw);
                Console.WriteLine("Profile {0} raw ({1} bytes used):\n{2}", p, pl, LegionKeyboard.Hex(raw, pl));
                int pp; var effs = LegionKeyboard.ParseEffects(raw, out pp);
                foreach (var e in effs) Console.WriteLine("   - " + e);
                // codec round-trip check: re-encode and compare payload
                var re = LegionKeyboard.EncodeEffects(pp, effs);
                Check(pp == p, "profile " + p + " reply is for profile " + pp);
                Check(SamePayload(raw, re), "profile " + p + " parse/encode round-trip (len byte orig=" + raw[2].ToString("X2") + " enc=" + re[2].ToString("X2") + ")");
                {
                    var diff = Enumerable.Range(3, 957).Where(i => raw[i] != re[i]).ToList();
                    Console.WriteLine("   raw vs re-encoded: {0} differing bytes from index 3{1}", diff.Count,
                        diff.Count == 0 ? "" : " (first " + diff[0] + ", last " + diff[diff.Count - 1] + ", payload ends " + pl + "; raw tail: " + LegionKeyboard.Hex(raw.Skip(diff[0]).Take(24).ToArray(), 24) + ")");
                }
                // informational: profiles with extra data past the effect list can't be validated for an exact write-back,
                // so the UI asks for confirmation ("can't be undone") instead of offering Restore original.
                Console.WriteLine("   IsRestorable = {0}", LegionKeyboard.IsRestorable(raw));
                Check(LegionKeyboard.IsRestorable(raw) == (diffCount(raw, re) == 0), "profile " + p + " IsRestorable matches the re-encode check");
            }
            Check(!LegionKeyboard.IsRestorable(null) && !LegionKeyboard.IsRestorable(new byte[960]), "IsRestorable rejects junk");
            Check(kb.GetProfile() == prof, "active profile unchanged after reading all profiles (" + kb.GetProfile() + ")");
            Check(kb.GetBrightness() == bri, "brightness unchanged after reads");

            if (mode == "fixlen")   // restore the factory/Vantage length byte (C0) observed originally on every profile
            {
                int ap = kb.GetProfile();
                var raw = kb.GetProfileEffectsRaw(ap);
                Console.WriteLine("profile " + ap + " length byte " + raw[2].ToString("X2"));
                if (raw[2] != 0xC0)
                {
                    raw[2] = 0xC0; kb.SetProfileEffectsRaw(raw); Thread.Sleep(600);
                    var r2 = kb.GetProfileEffectsRaw(ap);
                    bool same = true; for (int i = 0; i < 960; i++) if (i != 1 && r2[i] != raw[i]) same = false;
                    Check(same, "profile " + ap + " now byte-identical to the original (length byte " + r2[2].ToString("X2") + ")");
                }
            }

            if (mode == "write2")   // profile switch + breathing/rainbow effect writes, each restored
            {
                int ap = kb.GetProfile();
                int other = ap == 1 ? 2 : 1;
                kb.SetProfile(other); int rb = kb.GetProfile();
                kb.SetProfile(ap); int rs = kb.GetProfile();
                Console.WriteLine("  profile before={0} set={1} readback={2} restored={3}", ap, other, rb, rs);
                Check(rb == other && rs == ap, "profile switch + restore");

                var before = kb.GetProfileEffectsRaw(ap);
                try
                {
                    kb.SetEffect(EffectKind.Breathing, new Rgb(255, 0, 0), 1); Thread.Sleep(800);
                    var e1 = kb.GetProfileEffects(ap);
                    Console.WriteLine("  breathing readback: " + e1[0]);
                    Check(e1.Count == 1 && e1[0].Type == KeyboardEffectType.ColorPulse && e1[0].Speed == 1 && e1[0].ColorMode == 2 && e1[0].Colors[0].R == 255, "breathing readback");
                    kb.SetEffect(EffectKind.RainbowWave, null, 3); Thread.Sleep(800);
                    var e2 = kb.GetProfileEffects(ap);
                    Console.WriteLine("  rainbow wave readback: " + e2[0]);
                    Check(e2.Count == 1 && e2[0].Type == KeyboardEffectType.RainbowWave && e2[0].Speed == 3 && e2[0].Direction == KeyboardDirection.LeftToRight, "rainbow wave readback");
                }
                finally
                {
                    kb.SetProfileEffectsRaw(before); Thread.Sleep(600);
                    var rest = kb.GetProfileEffectsRaw(ap);
                    bool exact = true; for (int i = 0; i < 960; i++) if (rest[i] != before[i]) exact = false;
                    Check(exact, "effects restored byte-exact");
                }
                Check(kb.GetProfile() == ap, "profile at original (" + kb.GetProfile() + ")");
            }

            if (mode == "write")
            {
                Console.WriteLine("\n== Brightness write test ==");
                int orig = kb.GetBrightness();
                int test = orig == 3 ? 6 : 3;
                kb.SetBrightness(test); Thread.Sleep(300);
                int after = kb.GetBrightness();
                kb.SetBrightness(orig); Thread.Sleep(300);
                int restored = kb.GetBrightness();
                Console.WriteLine("  before={0} set={1} readback={2} restored={3}", orig, test, after, restored);
                Check(after == test, "brightness readback"); Check(restored == orig, "brightness restored");

                Console.WriteLine("\n== Off/On test ==");
                kb.Off(); Thread.Sleep(300); int offv = kb.GetBrightness();
                kb.On(); Thread.Sleep(300); int onv = kb.GetBrightness();
                Console.WriteLine("  off={0} on={1}", offv, onv);
                Check(offv == 0 && onv == orig, "off/on");
                if (kb.GetBrightness() != orig) kb.SetBrightness(orig);

                Console.WriteLine("\n== Static colour write test (active profile) ==");
                int ap = kb.GetProfile();
                var before = kb.GetProfileEffectsRaw(ap);
                int bl = PayloadLen(before);
                Console.WriteLine("  BEFORE profile {0}:\n{1}", ap, LegionKeyboard.Hex(before, bl));
                int bp; var origEffects = LegionKeyboard.ParseEffects(before, out bp);
                var restoreBytes = LegionKeyboard.EncodeEffects(bp, origEffects);
                if (!SamePayload(before, restoreBytes)) { Console.WriteLine("  SKIP: cannot reproduce original bytes exactly - not writing effects"); }
                else
                {
                    try
                    {
                        kb.SetStaticColor(0x00, 0x40, 0xFF); Thread.Sleep(600);
                        var mid = kb.GetProfileEffectsRaw(ap);
                        Console.WriteLine("  AFTER static #0040FF:\n" + LegionKeyboard.Hex(mid, PayloadLen(mid)));
                        int mp; var me = LegionKeyboard.ParseEffects(mid, out mp);
                        Check(me.Count >= 1 && me.All(e => e.Type == KeyboardEffectType.Always && e.Colors.Count == 1 && e.Colors[0].B == 0xFF && e.Colors[0].G == 0x40),
                              "static colour readback");
                        Thread.Sleep(1500);
                    }
                    finally
                    {
                        // restore: write the original effects re-encoded byte-exactly (op CB) to the same profile
                        kb.SetProfileEffectsRaw(before); Thread.Sleep(600);
                        var rest = kb.GetProfileEffectsRaw(ap);
                        Console.WriteLine("  RESTORED:\n" + LegionKeyboard.Hex(rest, PayloadLen(rest)));
                        bool exact = true; for (int i = 0; i < 960; i++) if (rest[i] != before[i]) exact = false;
                        Check(exact, "effects restored byte-exact (all 960 bytes, length byte " + before[2].ToString("X2") + " -> " + rest[2].ToString("X2") + ")");
                    }
                }
                Check(kb.GetProfile() == ap, "profile unchanged");
                Check(kb.GetBrightness() == orig, "brightness at original");
            }
        }
        Console.WriteLine(fails == 0 ? "ALL OK" : (fails + " FAILURE(S)"));
        return fails == 0 ? 0 : 1;
    }
}
