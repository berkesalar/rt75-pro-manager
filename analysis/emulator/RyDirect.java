//Emulate the vendor command handler and the mode renderer; dump raw results for an external checker.
//@category RT75
import ghidra.pcode.emu.PcodeEmulator;
import ghidra.pcode.emu.PcodeThread;
import ghidra.pcode.exec.PcodeExecutorStatePiece.Reason;
import ghidra.program.model.address.AddressSpace;
import ghidra.program.model.lang.Register;
import ghidra.program.model.mem.MemoryBlock;
import ghidra.app.script.GhidraScript;
import ghidra.program.model.address.Address;
import java.io.FileWriter;
import java.io.PrintWriter;
import java.security.MessageDigest;

public class RyDirect extends GhidraScript {
    static final long HANDLER = 0x08013490L, RENDER = 0x080082B8L, RET = 0x0803FFF0L;
    static final long PACKET = 0x20008E38L, PICTURE = 0x20008CB8L, CONFIG = 0x20007FCCL, LED = 0x20009084L;
    static final long GUARD = 0x20007C49L, SPIBUF = 0x20000CA0L, SP = 0x2000E000L;
    static final String[] SAVED = {"r4", "r5", "r6", "r7", "r8", "r9", "r10", "r11", "sp"};
    PrintWriter out;

    // Thin wrapper over Ghidra's p-code emulator with the same calls the tests use.
    class EmulatorHelper {
        final PcodeEmulator emu = new PcodeEmulator(currentProgram.getLanguage());
        final PcodeThread<byte[]> t;
        final AddressSpace sp = currentProgram.getAddressFactory().getDefaultAddressSpace();
        String err = "";
        EmulatorHelper() throws Exception {
            emu.getSharedState().setVar(sp, 0x08000000L, flash.length, false, flash);
            t = emu.newThread();
        }
        byte[] readMemory(Address a, int n) {
            return emu.getSharedState().getVar(sp, a.getOffset(), n, false, Reason.INSPECT).clone();
        }
        void writeMemory(Address a, byte[] b) { emu.getSharedState().setVar(sp, a.getOffset(), b.length, false, b); }
        void writeRegister(String n, long v) {
            byte[] b = {(byte) v, (byte) (v >> 8), (byte) (v >> 16), (byte) (v >> 24)};
            t.getState().setVar(currentProgram.getRegister(n), b);
        }
        long readRegister(String n) {
            byte[] b = t.getState().getVar(currentProgram.getRegister(n), Reason.INSPECT);
            return (b[0] & 0xffL) | (b[1] & 0xffL) << 8 | (b[2] & 0xffL) << 16 | (b[3] & 0xffL) << 24;
        }
        void start(long pc) {
            Address a = toAddr(pc);
            t.overrideCounter(a);
            Register cr = currentProgram.getLanguage().getContextBaseRegister();
            t.overrideContext(currentProgram.getProgramContext().getRegisterValue(cr, a));
        }
        long pc() { return t.getCounter().getOffset(); }
        boolean step() {
            try { t.stepInstruction(); return true; }
            catch (Exception x) { err = x.getClass().getSimpleName() + " " + x.getMessage(); return false; }
        }
        void dispose() { }
    }
    byte[] flash;

    static String hex(byte[] b) {
        StringBuilder s = new StringBuilder();
        for (byte x : b) s.append(String.format("%02x", x & 0xff));
        return s.toString();
    }

    byte[] ram(EmulatorHelper e, long a, int n) throws Exception { return e.readMemory(toAddr(a), n); }
    void poke(EmulatorHelper e, long a, int... v) throws Exception {
        byte[] b = new byte[v.length];
        for (int i = 0; i < v.length; i++) b[i] = (byte) v[i];
        e.writeMemory(toAddr(a), b);
    }

    EmulatorHelper fresh() throws Exception {
        EmulatorHelper e = new EmulatorHelper();
        byte[] fill = new byte[0x18000];            // deterministic non-zero RAM, so stray writes show
        int x = 0x1234567;
        for (int i = 0; i < fill.length; i++) { x = x * 1103515245 + 12345; fill[i] = (byte) (x >>> 16); }
        e.writeMemory(toAddr(0x20000000L), fill);
        poke(e, GUARD, 0);
        return e;
    }

    // returns "ret:<steps>", "limit@pc" or "fault@pc"
    String call(EmulatorHelper e, long fn, int limit) throws Exception {
        for (int i = 4; i <= 11; i++) e.writeRegister("r" + i, 0x11110000L + i);
        e.writeRegister("sp", SP);
        e.writeRegister("lr", RET | 1);
        e.start(fn);
        for (int n = 0; n < limit; n++) {
            long pc = e.pc();
            if (pc == RET) return "ret:" + n;
            if (pc == 0x08019046L) pw(e, USB + 0x10, w(e, USB + 0x10) & ~0x20L);     // the chip has emptied the FIFO
            if (!e.step()) return "fault@" + Long.toHexString(pc) + " " + e.err;
        }
        return "limit@" + Long.toHexString(e.pc());
    }

    void packet(EmulatorHelper e, int[] report, int ckLen) throws Exception {
        int s = 0;                                   // ckLen 7 = Bit7, 8 = Bit8, 0 = leave as is
        for (int i = 0; i < ckLen; i++) s += report[i];
        if (ckLen > 0) report[ckLen] = (0xFF - s) & 0xFF;
        poke(e, PACKET + 2, report);
        poke(e, PACKET, 1);
    }

    String saved(EmulatorHelper e) {
        StringBuilder s = new StringBuilder();
        for (String r : SAVED) s.append(Long.toHexString(e.readRegister(r))).append(',');
        return s.toString();
    }

    int[] report(int op, int seq, int page, int salt) {
        int[] r = new int[64];
        r[0] = op; r[1] = seq; r[2] = page;
        for (int i = 8; i < 64; i++) r[i] = (salt + page * 56 + (i - 8)) * 37 + 11 & 0xFF;
        return r;
    }

    static final long U = 0x20007868L, USB = 0x40040000L;
    static byte[] un(String s) { byte[] b = new byte[s.length() / 2]; for (int i = 0; i < b.length; i++) b[i] = (byte) Integer.parseInt(s.substring(2 * i, 2 * i + 2), 16); return b; }
    long w(EmulatorHelper e, long a) throws Exception { byte[] b = ram(e, a, 4); return (b[0] & 255L) | (b[1] & 255L) << 8 | (b[2] & 255L) << 16 | (b[3] & 255L) << 24; }
    void pw(EmulatorHelper e, long a, long v) throws Exception { poke(e, a, (int) v, (int) (v >> 8), (int) (v >> 16), (int) (v >> 24)); }
    String want = "";
    int go(EmulatorHelper e, long fn, long a, long b) throws Exception {
        e.writeRegister("r0", a); e.writeRegister("r1", b);
        String r = call(e, fn, 60000);
        if (!r.startsWith("ret:")) { want += " BAD " + Long.toHexString(fn) + " " + r; return 0; }
        for (int i = 4; i <= 11; i++) if (e.readRegister("r" + i) != 0x11110000L + i) want += " REG r" + i;
        if (e.readRegister("sp") != SP) want += " SP";
        return Integer.parseInt(r.substring(4));
    }
    // hardware side of one IN packet: FIFO-empty interrupt, then transfer-complete interrupt
    String collect(EmulatorHelper e, int ep) throws Exception {
        want = "";
        long s = U + ep * 0x2c, regs = USB + 0x900 + ep * 0x20;
        long len = w(e, s + 0x24);
        String data = len > 0 && len <= 64 ? hex(ram(e, w(e, s + 0x20), (int) len)) : "";
        boolean armed = (w(e, regs) >> 31 & 1) == 1, fill = (w(e, USB + 0x834) >> ep & 1) == 1;
        long size = w(e, regs + 0x10);
        pw(e, USB + 0x818, 1L << ep); if (ep > 0 && len > 0 && (w(e, USB + 0x81c) >> ep & 1) == 0) want += " BAD irq masked"; if (ep == 0) pw(e, USB + 0x81c, w(e, USB + 0x81c) | 1L << ep);
        pw(e, regs + 0x18, 20);
        pw(e, regs + 8, 0x80); go(e, 0x08019E14L, U, 0);
        long count = w(e, s + 0x28), last = w(e, USB + 0x1000 * (ep + 1));
        pw(e, regs, w(e, regs) & 0x7fffffffL);
        pw(e, USB + 0x818, 1L << ep); pw(e, regs + 8, 1); go(e, 0x08019E14L, U, 0);
        pw(e, regs + 8, 0);
        return data + "\tarmed=" + armed + " fill=" + fill + " size=" + Long.toHexString(size) + " count=" + count + " fifo=" + String.format("%08x", last) + want;
    }
    String setup(EmulatorHelper e, byte[] req, byte[] data) throws Exception {
        want = "";
        e.writeMemory(toAddr(U + 0x2d4), req);
        poke(e, U + 0x19, 0); poke(e, U + 0x179, 0); poke(e, U + 0x304, 0);
        int n = go(e, 0x080195CCL, U, 0);
        if (ram(e, U + 0x19, 1)[0] == 1) return "STALL" + want;
        StringBuilder in = new StringBuilder();
        for (int k = 0; k < 8 && ram(e, U + 0x304, 1)[0] == 2; k++) {
            long len = w(e, U + 0x24);
            if (len > 0) in.append(hex(ram(e, w(e, U + 0x20), (int) len)));
            String keep = want; String r = collect(e, 0); if (r.contains("BAD") || r.contains("REG") || r.contains(" SP")) keep += r; want = keep;
        }
        if (ram(e, U + 0x304, 1)[0] == 3 && data != null) {
            e.writeMemory(toAddr(w(e, U + 0x180)), data);
            pw(e, U + 0x188, data.length);
            n += go(e, 0x08019548L, U, 0);
            return "OUT steps=" + n + want;
        }
        return "IN " + in + want;
    }

    // Start-up code of the patched image, up to where the official one begins
    String boot(EmulatorHelper e) throws Exception {
        long start = w(e, 0x08005204L) & ~1L;
        if (start == 0x080054F8L) return "stock";
        e.writeRegister("sp", 0x2000E078L); e.writeRegister("lr", 0xFFFFFFFFL);
        e.start(start);
        for (int n = 0; n < 60000; n++) {
            if (e.pc() == 0x080054F8L) return e.readRegister("sp") <= 0x2000E078L ? "started" : "BAD stack";
            if (!e.step()) return "BAD " + e.err;
        }
        return "BAD endless";
    }
    // The 8 kHz lighting timer fires n times
    String tick(EmulatorHelper e, int n) throws Exception {
        want = ""; int most = 0; long all = 0;
        if (w(e, 0x08005204L) == 0x080054F9L) n = Math.min(n, 20);          // nothing of interest in the official image
        for (int i = 0; i < n && want.isEmpty(); i++) {
            pw(e, 0x4000100CL, 1); pw(e, 0x40001010L, 1);
            int k = go(e, w(e, 0x08005318L) & ~1L, 0, 0); most = Math.max(most, k); all += k;
        }
        return "steps=" + most + "\t" + all / Math.max(n, 1) + want;
    }

    // Key changes every <every> steps of USB time, the main loop running four times per step. Starts at the two real calls.
    // Reports which step each report was sent in, and the last key state the PC got.
    // RATE <setting> <steps> <first frame number> <speed bits> <every> <1 or 2 = endpoint> <steps the endpoint stays busy> <quiet steps at the end>
    String rate(EmulatorHelper e, int setting, int steps, int first, int speed, int every, int ep, int busy, int quiet) throws Exception {
        long[] calls = {0x0801665EL, 0x08006324L};
        StringBuilder sent = new StringBuilder();
        String data = "", bad = ""; int state = 0, free = 0, most = 0;
        boolean flying = false;
        poke(e, 0x20007FCEL, setting); poke(e, 0x20000018L, 0); poke(e, 0x20000022L, 1, 1); poke(e, U + 0x308, 3);
        pw(e, 0x20007864L, USB);
        for (int f = 0; f < steps; f++) {
            pw(e, USB + 0x808, (long) (first + f & 0x3FFF) << 8 | (long) speed << 1);
            if (flying && f >= free) { String r = collect(e, ep); data = r.split("\t")[0]; if (r.contains("BAD") || r.contains("REG") || r.contains(" SP")) bad += r; flying = false; }
            for (int k = 0; k < 4; k++) {
                if (k == 1 && every > 0 && f % every == 0 && f < steps - quiet) {
                    state = state % 250 + 1;
                    poke(e, ep == 1 ? 0x20000048L + 2 : 0x20007D68L + 2, state);
                    poke(e, 0x20000018L, ram(e, 0x20000018L, 1)[0] | (ep == 1 ? 0x20 : 0x40));
                }
                // where the call leads, by running the branch itself
                e.writeRegister("lr", RET | 1); e.start(calls[k & 1]); e.step();
                want = ""; most = Math.max(most, go(e, e.pc(), 0, 0)); bad += want;
                boolean armed = ram(e, 0x20000022L + ep - 1, 1)[0] == 0;
                if (armed && !flying) { sent.append(sent.length() == 0 ? "" : ",").append(f); flying = true; free = f + busy; }
            }
        }
        if (flying) data = collect(e, ep).split("\t")[0];
        return sent + "\t" + state + "\t" + data + "\t" + most + bad;
    }

    // The knob is turned <n> steps, or a macro types <n> letters with 1 ms between all events, while the main loop runs once per
    // 125 us. Reports the bytes the PC got and when. skip = 1 calls the stock routine directly, past our wrapper.
    // BURST <knob or macro> <setting> <n> <steps> <skip>
    String burst(EmulatorHelper e, String kind, int setting, int n, int steps, int skip) throws Exception {
        boolean knob = kind.equals("knob");
        poke(e, 0x20007FCEL, setting); poke(e, 0x20000018L, 0); poke(e, 0x20000022L, 1, 1); poke(e, U + 0x308, 3);
        pw(e, 0x20007864L, USB); poke(e, 0x20000472L, 6); poke(e, 0x20007FD1L, 0); poke(e, 0x200080B2L, 0); poke(e, 0x20000487L, 0);
        e.writeMemory(toAddr(0x20007D68L), new byte[16]); e.writeMemory(toAddr(0x20007FA4L), new byte[12]);
        e.writeMemory(toAddr(0x20007D50L), new byte[20]); e.writeMemory(toAddr(0x20007C50L), new byte[256]);
        if (knob) { pw(e, 0x200080B8L + 0x174, 0x00E90003L); poke(e, 0x20007FA7L, n); }                   // volume up
        else {
            pw(e, 0x20007D54L, 1); pw(e, 0x20007D5CL, 1); poke(e, 0x20007D61L, 1); poke(e, 0x20007C50L, 1, 0);      // once
            for (int i = 0; i < n; i++) poke(e, 0x20007C52L + 4 * i, 4 + i, 0x81, 4 + i, 1);
        }
        long site = knob ? 0x0801667AL : 0x08016676L, stock = knob ? 0x0801A628L : 0x0800D584L;
        StringBuilder sent = new StringBuilder(); String bad = "";
        for (int f = 0; f < steps; f++) {
            pw(e, USB + 0x808, (long) (9 + f) << 8);
            e.writeRegister("lr", RET | 1); e.start(0x0801665EL); e.step();
            want = ""; go(e, e.pc(), 0, 0); bad += want;
            if (ram(e, 0x20000023L, 1)[0] == 0) {
                String r = collect(e, 2); sent.append(sent.length() == 0 ? "" : ",").append(f).append(':').append(r.split("\t")[0]);
                if (r.contains("BAD") || r.contains("REG") || r.contains(" SP")) bad += r;
            }
            if (f % 8 == 7) {
                if (skip == 1) e.start(stock); else { e.writeRegister("lr", RET | 1); e.start(site); e.step(); }
                want = ""; go(e, e.pc(), 0, 0); bad += want;
            }
        }
        return sent + "\t" + bad;
    }

    // ---- keys. The key routine starts at 08011FFC; its second instruction is reached once for every press or release that counts.
    static final long KEYBITS = 0x20007DF4L, TRAVEL = 0x20002440L;
    StringBuilder log;
    int goKeys(EmulatorHelper e, long fn, long... args) throws Exception {
        for (int i = 4; i <= 11; i++) e.writeRegister("r" + i, 0x11110000L + i);
        for (int i = 0; i < args.length; i++) e.writeRegister("r" + i, args[i]);
        e.writeRegister("sp", SP); e.writeRegister("lr", RET | 1);
        e.start(fn);
        for (int n = 0; n < 200000; n++) {
            long pc = e.pc();
            if (pc == RET) {
                for (int i = 4; i <= 11; i++) if (e.readRegister("r" + i) != 0x11110000L + i) want += " REG r" + i;
                if (e.readRegister("sp") != SP) want += " SP";
                return n;
            }
            if (pc == 0x08012000L) {
                long layer = e.readRegister("r2"), slot = e.readRegister("r0") * 6 + e.readRegister("r1");
                log.append(e.readRegister("r3") != 0 ? '+' : '-').append(slot).append(layer == 0 ? "" : "/" + layer).append(' ');
            }
            if (!e.step()) { want += " BAD " + Long.toHexString(pc) + " " + e.err; return 0; }
        }
        want += " BAD limit@" + Long.toHexString(e.pc()); return 0;
    }
    // Settings as after a factory reset, all keys up, our own memory cleared by the start-up code
    void keysFresh(EmulatorHelper e, byte[] map) throws Exception {
        e.writeMemory(toAddr(0x20000454L), new byte[0x100]); poke(e, 0x20000472L, 6); poke(e, 0x20000018L, new int[12]);
        e.writeMemory(toAddr(0x20000048L), new byte[16]); e.writeMemory(toAddr(0x20007FCCL), new byte[0xEC]);
        e.writeMemory(toAddr(0x20001480L), new byte[0x6400]); e.writeMemory(toAddr(0x20007D50L), new byte[0x120]);
        e.writeMemory(toAddr(0x200080B8L), new byte[0xC00]); e.writeMemory(toAddr(0x200080B8L), map); poke(e, 0x20009084L + 0x79C, 0);
        e.writeMemory(toAddr(0x08033800L), new byte[0x4000]);
        pw(e, 0x20000004L, 0); go(e, 0x0800FD7CL, 0, 0);                     // the stock code fills in the switch settings
        boot(e);
    }
    // KEYS <start level> <events>: per event what reached the rest of the firmware, which keys are past their actuation point, and the report.
    //   s:1 / s:0  the stock code noticed that slot s was pressed or released      s@d  slot s is now d deep (200 = 1 mm)
    //   m          a ms passes      p<n> profile n      t<s>=<d> set a depth only  M<s>=<hex> switch mode of a key
    void keys(EmulatorHelper e, String events) throws Exception {
        int most = 0; StringBuilder all = new StringBuilder(); want = "";
        for (String ev : events.split(",")) {
            log = new StringBuilder();
            char c = ev.charAt(0);
            if (c == 'm') { e.writeRegister("lr", RET | 1); e.start(0x08016676L); e.step(); most = Math.max(most, goKeys(e, e.pc())); }
            else if (c == 'p') poke(e, 0x20007FCCL, Integer.parseInt(ev.substring(1)));
            else if (c == 't') { String[] v = ev.substring(1).split("="); int d = Integer.parseInt(v[1]); poke(e, TRAVEL + 2 * Integer.parseInt(v[0]), d, d >> 8); }
            else if (c == 'M') { String[] v = ev.substring(1).split("="); poke(e, 0x20001480L + Integer.parseInt(v[0]), Integer.parseInt(v[1], 16)); }
            else if (ev.contains("@")) {
                int s = Integer.parseInt(ev.split("@")[0]), d = Integer.parseInt(ev.split("@")[1]);
                pw(e, 0x20000008L, d); most = Math.max(most, goKeys(e, 0x0800F5A4L, s % 6, s / 6, d));
                poke(e, TRAVEL + 2 * s, d, d >> 8);
            } else {
                int s = Integer.parseInt(ev.split(":")[0]), on = Integer.parseInt(ev.split(":")[1]), b = ram(e, KEYBITS + s / 6, 1)[0];
                poke(e, KEYBITS + s / 6, on == 1 ? b | 1 << s % 6 : b & ~(1 << s % 6));
                most = Math.max(most, goKeys(e, 0x08011FFCL, s / 6, s % 6, 0, on));
            }
            all.append(all.length() == 0 ? "" : ";").append(log.toString().trim()).append('|').append(hex(ram(e, KEYBITS, 21)))
               .append('|').append(hex(ram(e, 0x20000048L, 8)));
        }
        out.println("KEYS\t" + most + want + "\t" + all); out.flush();
    }

    @Override
    public void run() throws Exception {
        MemoryBlock fb = currentProgram.getMemory().getBlock("FLASH");
        flash = new byte[(int) fb.getSize()];
        fb.getBytes(fb.getStart(), flash);
        out = new PrintWriter(new FileWriter(getScriptArgs()[0]));
        EmulatorHelper e = fresh();
        e.writeMemory(toAddr(0x40001000L), new byte[0x40]); e.writeMemory(toAddr(0x40020000L), new byte[0x8000]);
        e.writeMemory(toAddr(0x40003000L), new byte[0x1000]); pw(e, 0x40023C10L, 0x80);     // flash locked and idle
        pw(e, 0x08004804L, 0x4B4F3537L);                                                    // firmware already confirmed
        e.writeMemory(toAddr(USB), new byte[0x6000]);
        e.writeMemory(toAddr(U), new byte[0x330]);
        e.writeRegister("r0", w(e, 0x08023AC0L)); e.writeRegister("r1", 0x20000000L); e.writeRegister("r2", w(e, 0x08023AC8L));
        out.println("RAMINIT\t" + call(e, 0x0800541CL, 200000) + "\t" + hex(ram(e, 0x20000000L, 0x454)));
        pw(e, U, USB); pw(e, U + 4, w(e, 0x080144F0L)); pw(e, U + 8, w(e, 0x080144ECL));
        for (int i = 0; i < 8; i++) {
            poke(e, U + 0x0c + i * 0x2c, i, i, 0);
            poke(e, U + 0x16c + i * 0x2c, i, i, 1);
        }
        pw(e, U + 0x14, 64); pw(e, U + 0x174, 64); poke(e, U + 0x308, 1); pw(e, USB + 0x810, 9); pw(e, USB + 0x814, 9);
        for (String ln : java.nio.file.Files.readAllLines(java.nio.file.Path.of(getScriptArgs()[1]))) {
            String[] f = ln.split(" ");
            if (f[0].equals("SETUP")) out.println(ln.substring(0, Math.min(ln.length(), 60)) + "\t" + setup(e, un(f[1]), f.length > 2 ? un(f[2]) : null));
            else if (f[0].equals("COLLECT")) out.println("COLLECT\t" + collect(e, Integer.parseInt(f[1])));
            else if (f[0].equals("BOOT")) out.println("BOOT\t" + boot(e));
            else if (f[0].equals("TICK")) out.println("TICK\t" + tick(e, Integer.parseInt(f[1])));
            else if (f[0].equals("RATE")) {
                int[] v = new int[8]; for (int i = 0; i < 8; i++) v[i] = Integer.parseInt(f[i + 1]);
                out.println("RATE\t" + rate(e, v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7])); out.flush();
            }
            else if (f[0].equals("BURST")) { out.println("BURST\t" + burst(e, f[1], Integer.parseInt(f[2]), Integer.parseInt(f[3]), Integer.parseInt(f[4]), Integer.parseInt(f[5]))); out.flush(); }
            else if (f[0].equals("KEYMAP")) { keysFresh(e, un(f[1])); out.println("KEYMAP\t-"); }
            else if (f[0].equals("KEYS")) keys(e, f[1]);
            else if (f[0].equals("POKE")) { e.writeMemory(toAddr(Long.parseLong(f[1], 16)), un(f[2])); out.println("POKE\t-"); }
            else if (f[0].equals("MEM")) out.println("MEM " + f[1] + "\t" + hex(ram(e, Long.parseLong(f[1], 16), Integer.parseInt(f[2]))));
            else if (f[0].equals("HASH")) {
                byte[] m = ram(e, 0x20000000L, 0xDE00);
                out.println("HASH\t" + hex(MessageDigest.getInstance("SHA-256").digest(m)).substring(0, 24));
            } else if (f[0].equals("HANDLER")) out.println("HANDLER\t" + call(e, HANDLER, 20000));
            else if (f[0].equals("RENDER")) {
                int bad = 0;
                for (int k = 0; k < 108; k++) { poke(e, LED, 1); if (!call(e, RENDER, 12000).startsWith("ret:")) bad++; }
                out.println("RENDER\t" + bad + "\t" + hex(ram(e, SPIBUF, 2016)));
            }
        }
        out.close();
        println("RyDirect: done");
    }
}
