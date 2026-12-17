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

public class RyEmu extends GhidraScript {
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

    @Override
    public void run() throws Exception {
        MemoryBlock fb = currentProgram.getMemory().getBlock("FLASH");
        flash = new byte[(int) fb.getSize()];
        fb.getBytes(fb.getStart(), flash);
        out = new PrintWriter(new FileWriter(getScriptArgs()[0]));
        // A. every opcode, three argument patterns, good and bad checksum: full RAM hash and saved registers
        for (int op = 0; op < 256 && !monitor.isCancelled(); op++) {
            for (int v = 0; v < 4; v++) {
                EmulatorHelper e = fresh();
                int[] r = report(op, v == 1 ? 0xFF : v, v == 2 ? 6 : 0, v * 5);
                packet(e, r, v == 3 ? 0 : (op == 7 || op == 8 ? 8 : 7));
                if (v == 3) { r[7] = 0; poke(e, PACKET + 9, 0); }
                String end = call(e, HANDLER, 12000);
                byte[] mem = ram(e, 0x20000000L, 0xDF00);   // below the test stack
                String h = hex(MessageDigest.getInstance("SHA-256").digest(mem)).substring(0, 24);
                out.println("OP\t" + op + "\t" + v + "\t" + end + "\t" + h + "\t" + saved(e));
                e.dispose();
            }
        }
        // B. stream rejections: page 7, page 255, guard set, bad checksum, then one good page
        String[] names = {"page7", "page255", "guard", "badsum", "good"};
        for (int t = 0; t < names.length; t++) {
            EmulatorHelper e = fresh();
            int page = t == 0 ? 7 : t == 1 ? 255 : 3;
            int[] r = report(0x13, 0x21, page, 1);
            packet(e, r, 7);
            if (t == 2) poke(e, GUARD, 1);
            if (t == 3) poke(e, PACKET + 9, (r[7] + 1) & 0xFF);
            byte[] a = ram(e, 0x20000000L, 0xDF00);
            String end = call(e, HANDLER, 12000);
            byte[] b = ram(e, 0x20000000L, 0xDF00);
            StringBuilder d = new StringBuilder();
            for (int i = 0; i < a.length; i++) if (a[i] != b[i]) d.append(Integer.toHexString(i)).append(' ');
            out.println("REJ\t" + names[t] + "\t" + end + "\t" + d);
            e.dispose();
        }
        // C. query
        EmulatorHelper q = fresh();
        int[] qr = new int[64];
        qr[0] = 0x93;
        packet(q, qr, 7);
        out.println("QUERY\t" + call(q, HANDLER, 12000) + "\t" + hex(ram(q, PACKET + 2, 64)));
        q.dispose();
        // E. bootloader entry: 0xC5 0x3A, then 0x7F 55 AA 55 AA. Expect mailbox written and a reset request.
        EmulatorHelper z = fresh();
        z.writeMemory(toAddr(0x08004800L), new byte[] {-1, -1, -1, -1});
        z.writeMemory(toAddr(0xE000ED0CL), new byte[4]);
        int[] p1 = new int[64];
        p1[0] = 0xC5; p1[1] = 0x3A;
        packet(z, p1, 7);
        String z1 = call(z, HANDLER, 20000);
        int[] p2 = new int[64];
        p2[0] = 0x7F; p2[1] = 0x55; p2[2] = 0xAA; p2[3] = 0x55; p2[4] = 0xAA;
        packet(z, p2, 7);
        String z2 = call(z, HANDLER, 600000);
        out.println("BOOT\t" + z1 + "\t" + z2 + "\t" + hex(z.readMemory(toAddr(0x08004800L), 4)) + "\t" + hex(z.readMemory(toAddr(0xE000ED0CL), 4)));
        // D. end to end: two frames of seven pages, then picture mode draws each of them
        EmulatorHelper e = fresh();
        poke(e, CONFIG + 8, 13);
        poke(e, LED + 0x1c, 0);
        poke(e, LED + 0x20, 75);
        poke(e, LED + 1, 0, 0);
        poke(e, LED + 0x79c, 0);
        for (int f = 0; f < 2; f++) {
            byte[] before = ram(e, 0x20000000L, 0xDF00);
            for (int p = 0; p < 7; p++) {
                int[] r = report(0x13, f * 7 + p, p, 100 + f * 91);
                packet(e, r, 7);
                String end = call(e, HANDLER, 12000);
                out.println("PAGE\t" + f + "\t" + p + "\t" + end + "\t" + hex(ram(e, PACKET, 10)) + "\t" + hex(ram(e, PACKET + 10, 56)));
            }
            byte[] after = ram(e, 0x20000000L, 0xDF00);
            int lo = (int) (PICTURE - 0x20000000L), hi = lo + 384, pk = (int) (PACKET - 0x20000000L);
            int stray = 0;
            for (int i = 0; i < after.length; i++)
                if (before[i] != after[i] && !(i >= lo && i < hi) && !(i >= pk && i < pk + 66)) stray++;
            out.println("PIC\t" + f + "\t" + stray + "\t" + hex(ram(e, PICTURE, 384)));
            int bad = 0;
            long steps = 0;
            for (int k = 0; k < 108; k++) {
                poke(e, LED, 1);
                String end = call(e, RENDER, 12000);
                if (end.startsWith("ret:")) steps += Long.parseLong(end.substring(4)); else { bad++; out.println("RENDERFAIL\t" + end); }
            }
            out.println("LEDS\t" + f + "\t" + bad + "\t" + steps + "\t" + hex(ram(e, SPIBUF, 2016)));
        }
        e.dispose();
        out.close();
        println("RyEmu: done");
    }
}
