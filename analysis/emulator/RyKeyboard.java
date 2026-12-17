//An RT75 PRO in software: runs the real bootloader and application code and answers the flash tool over a local socket.
//Modelled in Java: flash (unlock, sector erase, program only erased cells), watchdog, system reset, USB requests, time.
//Left out: clock set-up, real USB signalling, interrupts arriving in the middle of other code. The lighting timer only runs on request (TMR).
//@category RT75
import ghidra.app.script.GhidraScript;
import ghidra.pcode.emu.*;
import ghidra.pcode.exec.PcodeExecutorStatePiece.Reason;
import ghidra.program.model.address.AddressSpace;
import ghidra.program.model.lang.Register;
import ghidra.program.model.pcode.PcodeOp;
import java.io.*;
import java.net.*;
import java.util.*;

public class RyKeyboard extends GhidraScript {
    static final long USB = 0x40040000L, RET = 0x0803FFF0L, FCTRL = 0x40023C10L;
    static final Set<Long> SKIP = Set.of(0x080005f4L, 0x080014b0L, 0x08001488L, 0x08000f14L, 0x08001684L, 0x08000d24L,
        0x08001764L, 0x080013c0L);                              // bootloader clock, timer and interrupt set-up
    PcodeEmulator emu;
    PcodeThread<byte[]> t;
    AddressSpace sp;
    byte[] flash = new byte[0x40000];                           // survives power loss
    boolean unlocked, reset, wdtOn, wdtUnlocked;
    int keys;
    double now, wdtEnd, tickMs = 2;
    long udev, loopSp;
    String state = "none", sick = "", trouble = "";
    int if3, erases;
    long steps;
    ArrayDeque<String> replies = new ArrayDeque<>();

    static long u32(byte[] b) { long v = 0; for (int i = Math.min(b.length, 4) - 1; i >= 0; i--) v = v << 8 | b[i] & 255; return v; }
    static byte[] le(long v) { return new byte[] {(byte) v, (byte) (v >> 8), (byte) (v >> 16), (byte) (v >> 24)}; }
    static String hex(byte[] b) { StringBuilder s = new StringBuilder(); for (byte x : b) s.append(String.format("%02x", x)); return s.toString(); }
    static byte[] un(String s) { byte[] b = new byte[s.length() / 2]; for (int i = 0; i < b.length; i++) b[i] = (byte) Integer.parseInt(s.substring(2 * i, 2 * i + 2), 16); return b; }
    byte[] mem(long a, int n) { return emu.getSharedState().getVar(sp, a, n, false, Reason.INSPECT).clone(); }
    void put(long a, byte... b) { emu.getSharedState().setVar(sp, a, b.length, false, b); }
    long w(long a) { return u32(mem(a, 4)); }
    void pw(long a, long v) { put(a, le(v)); }
    int b(long a) { return mem(a, 1)[0] & 255; }
    void reg(String n, long v) { t.getState().setVar(currentProgram.getRegister(n), le(v)); }
    long reg(String n) { return u32(t.getState().getVar(currentProgram.getRegister(n), Reason.INSPECT)); }
    void bad(String s) { if (trouble.length() < 400) trouble += "[" + s + "]"; }

    class Hardware implements PcodeEmulationCallbacks<byte[]> {
        @Override
        public void afterStore(PcodeThread<byte[]> th, PcodeOp op, AddressSpace space, byte[] off, int size, byte[] val) {
            if (space != sp) return;
            long a = u32(off);
            if (a >= 0x08000000L && a < 0x08040000L) program(a, val);
            else if (a >= 0x40023C00L && a < 0x40023C20L) flashRegister(a, u32(val));
            else if (a >= 0x40003000L && a < 0x40003010L) watchdog(a, u32(val));
            else if (a == 0xE000E010L && (u32(val) & 1) == 1) pw(a, u32(val) | 0x10000);     // the delay timer is done at once
            else if (a == 0xE000ED0CL && (u32(val) & 0xFFFF0004L) == 0x05FA0004L) reset = true;
        }
    }

    void program(long a, byte[] v) {
        boolean ok = unlocked && (w(FCTRL) & 1) == 1 && a >= 0x08004800L;
        for (int i = 0; i < v.length; i++) {
            int o = (int) (a - 0x08000000L) + i;
            if (ok && flash[o] == -1) flash[o] = v[i];
            else if (flash[o] != v[i]) bad(ok ? "programming a used cell " + Long.toHexString(a) : "illegal flash write " + Long.toHexString(a));
        }
        put(a, Arrays.copyOfRange(flash, (int) (a - 0x08000000L), (int) (a - 0x08000000L) + v.length));
    }

    void flashRegister(long a, long v) {
        if (a == 0x40023C04L) {
            if (keys == 0 && v == 0x45670123L) keys = 1;
            else if (keys == 1 && v == 0xCDEF89ABL) { keys = 0; unlocked = true; pw(FCTRL, w(FCTRL) & ~0x80L); }
            else bad("wrong flash key");
        } else if (a == FCTRL) {
            if ((v & 0x80) != 0) unlocked = false;
            if (!unlocked) { pw(FCTRL, v & ~0x40L | 0x80); if ((v & 0x40) != 0) bad("erase while locked"); return; }
            if ((v & 0x40) != 0) {
                long s = w(0x40023C14L) & ~0x7FFL;
                if ((v & 2) == 0 || s < 0x08004800L || s >= 0x08040000L) bad("illegal erase " + Long.toHexString(s));
                else {
                    byte[] ff = new byte[0x800]; Arrays.fill(ff, (byte) -1);
                    System.arraycopy(ff, 0, flash, (int) (s - 0x08000000L), 0x800); put(s, ff); erases++;
                }
                pw(FCTRL, v & ~0x40L);
            }
        }
    }

    void watchdog(long a, long v) {
        if (a == 0x40003000L) {
            if (v == 0x5555) wdtUnlocked = true;
            else wdtUnlocked = false;
            if (v == 0xCCCC) wdtOn = true;
            if (v == 0xAAAA || v == 0xCCCC) wdtEnd = now + ((w(0x40003008L) & 0xFFF) + 1) * (4 << (w(0x40003004L) & 7)) / 40.0;
        } else if (!wdtUnlocked) bad("watchdog register locked");
    }

    // Run from pc until it reaches one of the stops. Returns the stop, or 0 after a reset or failure.
    long run(long pc, int limit, long... stops) throws Exception {
        var a = toAddr(pc & ~1L);
        t.overrideCounter(a);
        Register cr = currentProgram.getLanguage().getContextBaseRegister();
        t.overrideContext(currentProgram.getProgramContext().getRegisterValue(cr, toAddr(0x08005200L)));
        for (int n = 0; n < limit; n++) {
            long p = t.getCounter().getOffset();
            if (n > 0 || pc == 0) for (long s : stops) if (p == s) return p;
            if (reset) return 0;
            if (p < 0x08001800L) {
                if (p == 0x08000f4cL) { time(reg("r0")); if (reset) return 0; back(); continue; }
                if (SKIP.contains(p)) { back(); continue; }
            }
            if (p == 0x08002eccL) {                             // bootloader USB start: keep its own tables
                udev = reg("r0") + 4;
                usb(reg("r3"), w(reg("sp")));
                state = "boot"; reg("r0", 0); back(); continue;
            }
            try { t.stepInstruction(); steps++; }
            catch (Exception x) { bad("fault at " + Long.toHexString(p) + " " + x.getMessage()); return 0; }
            if (reset) return 0;
        }
        bad("endless loop at " + t.getCounter());
        return 0;
    }
    void back() { t.overrideCounter(toAddr(reg("lr") & ~1L)); }

    boolean call(long fn, long stack, long... args) throws Exception {
        for (int i = 4; i <= 11; i++) reg("r" + i, 0x11110000L + i);
        for (int i = 0; i < args.length; i++) reg("r" + i, args[i]);
        reg("sp", stack); reg("lr", RET | 1);
        return run(fn, 3000000, RET) == RET;
    }

    void usb(long cls, long desc) {
        put(udev, new byte[0x330]);
        pw(USB + 0x810, 9); pw(USB + 0x814, 9);             // transfer-complete interrupts on
        pw(udev, USB); pw(udev + 4, cls); pw(udev + 8, desc);
        for (int i = 0; i < 8; i++) {
            put(udev + 0x0c + i * 0x2c, (byte) i, (byte) i, (byte) 0);
            put(udev + 0x16c + i * 0x2c, (byte) i, (byte) i, (byte) 1);
        }
        pw(udev + 0x14, 64); pw(udev + 0x174, 64); put(udev + 0x305, (byte) 1); put(udev + 0x308, (byte) 1);
    }

    void powerOn(boolean cold) throws Exception {
        for (int round = 0; round < 3; round++) {
            state = "none"; reset = false; unlocked = false; keys = 0; wdtOn = false; replies.clear(); if3 = 0;
            if (cold) { byte[] r = new byte[0x18000]; new Random(7).nextBytes(r); put(0x20000000L, r); }
            put(0x40023C00L, new byte[0x20]); pw(FCTRL, 0x80); put(0x40003000L, new byte[0x14]); pw(0x40003008L, 0xFFF);
            put(USB, new byte[0x6000]); put(0xE000E000L, new byte[0x1000]);
            put(0x40001000L, new byte[0x40]); put(0x40020000L, new byte[0x3C00]);
            put(0x40003C00L, new byte[0x20]); put(0x40000800L, new byte[0x40]);
            reg("sp", u32(Arrays.copyOfRange(flash, 0, 4))); reg("lr", 0xFFFFFFFFL);
            long stop = run(u32(Arrays.copyOfRange(flash, 4, 8)), 4000000, 0x08001312L, 0x08001354L, 0x08001214L);
            if (stop == 0x08001214L) { if (reg("r0") != 0x08005200L) bad("odd start address"); if (startApp()) return; }
            else if (stop != 0) { loopSp = reg("sp"); setup("0005070000000000", null); setup("0009010000000000", null); return; }
            if (!reset) return;
        }
        bad("restarting in circles");
    }

    boolean startApp() throws Exception {
        state = "none";
        long stack = w(0x08005200L), start = w(0x08005204L);
        reg("sp", stack);
        if ((start & 1) == 0 || (start & ~1L) != 0x080054F8L && run(start, 4000000, 0x080054F8L) != 0x080054F8L) return !reset;
        if (sick.equals("nousb")) return true;
        long s = stack - 0x400;
        call(0x0800541CL, s, w(0x08023AC0L), 0x20000000L, w(0x08023AC8L));          // initial RAM contents
        put(0x20000454L, new byte[0xDC24]);
        if (!call(0x080159D8L, stack - 0x10)) return !reset;                        // default settings when empty
        udev = 0x20007868L;
        usb(w(0x080144F0L), w(0x080144ECL));
        state = "app";
        String cfg = setup("800600020000ff00", null);
        if3 = cfg.length() > 10 && cfg.startsWith("04", 8) && !sick.equals("noif3") ? 1 : 0;
        setup("0005070000000000", null); setup("0009010000000000", null);
        return true;
    }

    String setup(String req, String data) throws Exception {
        boolean boot = state.equals("boot");
        long sBase = boot ? loopSp - 0x100 : 0x2000E078L - 0x400;
        put(udev + 0x2d4, un(req));
        put(udev + 0x19, (byte) 0); put(udev + 0x179, (byte) 0); put(udev + 0x304, (byte) 0);
        if (!call(boot ? 0x080024ACL : 0x080195CCL, sBase, udev, 0)) return "fail";
        if (b(udev + 0x19) == 1) return "stall";
        StringBuilder in = new StringBuilder();
        for (int k = 0; k < 8 && b(udev + 0x304) == 2; k++) {
            int n = (int) w(udev + 0x24);
            if (n > 0) in.append(hex(mem(w(udev + 0x20), n)));
            if (boot) { if (!call(0x0800215AL, sBase, udev, 0)) return "fail"; }
            else {
                pw(USB + 0x818, 1); pw(USB + 0x81c, w(USB + 0x81c) | 1); pw(USB + 0x918, 20);
                pw(USB + 0x908, 0x80); if (!call(0x08019E14L, sBase, udev, 0)) return "fail";
                pw(USB + 0x900, w(USB + 0x900) & 0x7fffffffL); pw(USB + 0x818, 1);
                pw(USB + 0x908, 1); if (!call(0x08019E14L, sBase, udev, 0)) return "fail"; pw(USB + 0x908, 0);
            }
        }
        if (b(udev + 0x304) == 3 && data != null) {
            put(w(udev + 0x180), un(data)); pw(udev + 0x188, data.length() / 2);
            if (!call(boot ? 0x0800242CL : 0x08019548L, sBase, udev, 0)) return "fail";
        }
        return in.toString();
    }

    void mainLoop(int rounds) throws Exception {
        for (int i = 0; i < rounds && state.equals("boot") && !reset; i++) {
            reg("sp", loopSp);
            run(0x08001312L, 3000000, 0x08001354L);
        }
        if (reset) powerOn(false);
    }

    void time(double ms) throws Exception {
        now += ms;
        if (wdtOn && now >= wdtEnd) reset = true;
        if (state.equals("boot")) {
            long c = 0x200004FAL, n = Math.min(65535, u32(mem(c, 2)) + Math.round(ms / tickMs));
            put(c, (byte) n, (byte) (n >> 8));
        }
    }

    // One empty GET_REPORT/interrupt round for endpoint 4 of the application
    void collect() throws Exception {
        long s = udev + 4 * 0x2c, r = USB + 0x980;
        if ((w(r) >> 31 & 1) == 0) return;
        int n = (int) w(s + 0x24);
        String d = hex(mem(w(s + 0x20), n));
        if ((w(USB + 0x81c) >> 4 & 1) == 0) { bad("endpoint 4 interrupt off"); return; }
        pw(USB + 0x818, 16); pw(r + 0x18, 20);
        pw(r + 8, 0x80); call(0x08019E14L, 0x2000DC00L, udev, 0);
        pw(r, w(r) & 0x7fffffffL);
        pw(r + 8, 1); call(0x08019E14L, 0x2000DC00L, udev, 0); pw(r + 8, 0);
        replies.add(d);
    }

    // The 8 kHz lighting timer fires n times
    void timer(int n) throws Exception {
        for (int i = 0; i < n && state.equals("app") && !reset; i++) {
            pw(0x4000100CL, 1); pw(0x40001010L, 1);
            if (!call(w(0x08005318L) & ~1L, 0x2000DC00L)) bad("timer interrupt did not return");
        }
    }

    // The main loop's call of the settings command handler, whichever that is
    void command() throws Exception {
        for (int i = 4; i <= 11; i++) reg("r" + i, 0x11110000L + i);
        reg("sp", 0x2000E000L);
        if (run(0x0801665AL, 3000000, 0x0801665EL) == 0x0801665EL && reg("sp") != 0x2000E000L) bad("stack after a command");
    }

    // One of the main loop's calls, n times: whatever the branch at that place leads to
    void site(long at, int n) throws Exception {
        for (int k = 0; k < n && !reset; k++) {
            for (int i = 4; i <= 11; i++) reg("r" + i, 0x11110000L + i);
            reg("sp", 0x2000E000L);
            if (run(at, 3000000, at + 4) != at + 4 || reg("sp") != 0x2000E000L) { bad("call at " + Long.toHexString(at)); return; }
            for (int i = 4; i <= 11; i++) if (reg("r" + i) != 0x11110000L + i) bad("r" + i + " lost at " + Long.toHexString(at));
        }
    }

    // 64 bytes arrive from the receiver: the radio chip raises its interrupt, the stock code checks and unpacks them.
    // Returns the answer it would send, or "none".
    String radio(byte[] report) throws Exception {
        long at = 0x20007BEBL, flags = 0x20007C3EL;
        byte[] frame = new byte[0x52];
        frame[1] = 0x41;                                    // length; type 0 = for the settings
        System.arraycopy(report, 0, frame, 3, 64);
        int sum = 0;
        for (int i = 2; i < 67; i++) sum += frame[i];
        frame[67] = (byte) sum; frame[0x51] = 1;
        put(at, frame); put(flags + 0xd, (byte) 0);
        pw(0x40026000L, 0x20); pw(0x40003C08L, 0);          // transfer complete, radio idle
        if (!call(0x08007108L, 0x2000DC00L)) return "failed";
        if (b(at + 0x51) != 0 || b(0x20008E38L + 2) != (report[0] & 255) && (report[0] & 255) < 0xE0) bad("radio packet not taken");
        if (b(flags + 0xd) == 0) return "none";
        put(flags + 0xd, (byte) 0);
        return hex(mem(0x20008E3AL, 64));
    }

    String command(String[] f) throws Exception {
        switch (f[0]) {
        case "SITE": site(Long.parseLong(f[1], 16), Integer.parseInt(f[2])); if (reset) powerOn(false); return state;
        case "RADIO": return radio(un(f[1]));
        case "LIST": return state + (state.equals("app") ? if3 : "");
        case "POWER": powerOn(true); return state;
        case "ADV": {
            double left = Double.parseDouble(f[1]);
            while (left > 0) { double d = Math.min(left, 500); left -= d; time(d); if (reset) powerOn(false); else mainLoop(1); }
            return state;
        }
        case "SET": {
            if (state.equals("none")) return "gone";
            String r = setup(state.equals("boot") ? "2109000300004000" : "2109000302004000", f[1]);
            if (reset) powerOn(false);
            else if (state.equals("boot")) mainLoop(2);
            else { command(); if (reset) powerOn(false); }
            return r.isEmpty() ? "ok" : r;
        }
        case "GET": {
            if (state.equals("none")) return "gone";
            String r = setup(state.equals("boot") ? "a101000300004000" : "a101000302004000", null);
            if (state.equals("boot")) mainLoop(2);
            return r;
        }
        case "WR3": {
            if (!state.equals("app") || if3 == 0) return "gone";
            String r = setup("2109000203002000", f[1]);
            collect();
            return r.isEmpty() ? "ok" : r;
        }
        case "RD3": return !state.equals("app") ? "gone" : replies.isEmpty() ? "none" : replies.poll();
        case "SICK": sick = f.length > 1 ? f[1] : ""; return "ok";
        case "TMR": timer(Integer.parseInt(f[1])); if (reset) powerOn(false); return state;
        case "RPOKE": put(Long.parseLong(f[1], 16), un(f[2])); return "ok";
        case "TICK": tickMs = Double.parseDouble(f[1]); return "ok";
        case "READ": return hex(Arrays.copyOfRange(flash, Integer.parseInt(f[1], 16), Integer.parseInt(f[1], 16) + Integer.parseInt(f[2], 16)));
        case "LOAD": {                                          // new keyboard with this flash image
            byte[] d = java.nio.file.Files.readAllBytes(java.nio.file.Path.of(String.join(" ", Arrays.copyOfRange(f, 1, f.length))));
            Arrays.fill(flash, (byte) -1); System.arraycopy(d, 0, flash, 0, d.length);
            put(0x08000000L, flash.clone()); trouble = ""; sick = ""; erases = 0; now = 0; tickMs = 2; powerOn(true); return state;
        }
        case "RAM": return hex(mem(Long.parseLong(f[1], 16), Integer.parseInt(f[2], 16)));
        case "POKE": { byte[] v = un(f[2]); int o = Integer.parseInt(f[1], 16); System.arraycopy(v, 0, flash, o, v.length); put(0x08000000L + o, v); return "ok"; }
        case "CALL": { boolean ok = call(Long.parseLong(f[1], 16), 0x2000E000L); if (reset) powerOn(false); return ok ? "ok" : "failed"; }
        // DEPTH <slot> <depth>...: moves a key (200 = 1 mm) like the sensor code does; per step 1 if it counts as pressed
        case "DEPTH": {
            int s = Integer.parseInt(f[1]); StringBuilder o = new StringBuilder();
            for (int i = 2; i < f.length; i++) {
                int d = Integer.parseInt(f[i]);
                pw(0x20000008L, d); put(0x20001480L + 0xFC0 + 2 * s, (byte) d, (byte) (d >> 8));
                if (!call(0x0800F5A4L, 0x2000E000L, s % 6, s / 6, d)) return "failed";
                o.append(b(0x20007DF4L + s / 6) >> s % 6 & 1);
            }
            return o.toString();
        }
        // SENSE <slot> <reading>...: what the magnet sensor measures (smaller = deeper), through the code that turns it into a depth
        case "SENSE": {
            int s = Integer.parseInt(f[1]); StringBuilder o = new StringBuilder();
            for (int i = 2; i < f.length; i++) {
                int v = Integer.parseInt(f[i]);
                put(0x20001480L + 0x360E + 2 * s, (byte) v, (byte) (v >> 8)); put(0x20001480L + 0x2B38 + 2 * s, (byte) v, (byte) (v >> 8));
                put(0x20001480L + 0x51EA + s, (byte) 9); put(0x20001480L + 0x5268 + s, (byte) 9);     // large keys wait a few rounds
                if (!call(0x0800E380L, 0x2000E000L, s % 6, s / 6)) return "failed";
                byte[] d = mem(0x20001480L + 0xFC0 + 2 * s, 2);
                o.append(i > 2 ? " " : "").append(d[0] & 255 | (d[1] & 255) << 8);
            }
            return o.toString();
        }
        case "INFO": return "trouble=" + trouble + " wdt=" + wdtOn + " erases=" + erases + " now=" + Math.round(now) + " steps=" + steps;
        }
        return "?";
    }

    @Override
    public void run() throws Exception {
        sp = currentProgram.getAddressFactory().getDefaultAddressSpace();
        emu = new PcodeEmulator(currentProgram.getLanguage(), new Hardware());
        t = emu.newThread();
        try (ServerSocket srv = new ServerSocket(0, 1, InetAddress.getLoopbackAddress())) {
            try (FileWriter p = new FileWriter(getScriptArgs()[0])) { p.write("" + srv.getLocalPort()); }
            srv.setSoTimeout(60000);
            try (Socket c = srv.accept()) {
                var in = new BufferedReader(new InputStreamReader(c.getInputStream()));
                var out = new PrintWriter(c.getOutputStream(), true);
                for (String ln; (ln = in.readLine()) != null && !ln.equals("QUIT"); ) {
                    try { out.println(command(ln.split(" "))); }
                    catch (Exception x) { out.println("error " + x); x.printStackTrace(); }
                }
            }
        }
        println("RyKeyboard: done");
    }
}
