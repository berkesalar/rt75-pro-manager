//Prepare an RY5088 (AT32F405) raw flash image: memory map, Thumb mode, vector-table entry points.
//@category RT75
import ghidra.app.script.GhidraScript;
import ghidra.program.model.address.Address;
import ghidra.program.model.lang.Register;
import ghidra.program.model.mem.Memory;
import ghidra.program.model.mem.MemoryBlock;
import ghidra.program.model.symbol.SourceType;
import java.math.BigInteger;

public class RyPrep extends GhidraScript {

    private void block(String name, long start, long size, boolean vol) throws Exception {
        Memory mem = currentProgram.getMemory();
        Address a = toAddr(start);
        if (mem.getBlock(a) != null) {
            println("block exists at " + a + ", skipping " + name);
            return;
        }
        MemoryBlock b = mem.createUninitializedBlock(name, a, size, false);
        b.setRead(true);
        b.setWrite(true);
        b.setExecute(false);
        b.setVolatile(vol);
    }

    @Override
    public void run() throws Exception {
        Memory mem = currentProgram.getMemory();
        MemoryBlock flash = mem.getBlock(toAddr(0x08000000L));
        long flashEnd = flash.getEnd().getOffset() + 1;
        flash.setName("FLASH");
        flash.setExecute(true);
        flash.setWrite(false);

        block("FLASH_REST", flashEnd, 0x08040000L - flashEnd, false);   // free space, config, keymaps
        block("SRAM", 0x20000000L, 0x18000, false);
        block("PERIPH", 0x40000000L, 0x80000, true);                    // APB1/APB2/AHB1
        block("AHB2", 0x50000000L, 0x80000, true);                      // USB OTG
        block("SCS", 0xE0000000L, 0x100000, true);                      // NVIC, SysTick, SCB

        Register tmode = currentProgram.getRegister("TMode");
        if (tmode != null) {
            currentProgram.getProgramContext().setValue(tmode, flash.getStart(), flash.getEnd(), BigInteger.ONE);
        }
        setAnalysisOption(currentProgram, "ARM Aggressive Instruction Finder", "true");

        long[] tables = {0x08000000L, 0x08005200L};
        String[] prefix = {"boot", "app"};
        int made = 0;
        for (int t = 0; t < tables.length; t++) {
            for (int i = 1; i < 128; i++) {
                long v = mem.getInt(toAddr(tables[t] + 4L * i)) & 0xFFFFFFFFL;
                if ((v & 1) == 0 || v < 0x08000000L || v >= flashEnd) {
                    continue;
                }
                Address f = toAddr(v & ~1L);
                String name = prefix[t] + (i == 1 ? "_Reset" : "_vec" + i);
                disassemble(f);
                if (getFunctionAt(f) == null) {
                    createFunction(f, name);
                    made++;
                } else {
                    createLabel(f, name, false, SourceType.USER_DEFINED);
                }
            }
        }
        println("RyPrep: flash end 0x" + Long.toHexString(flashEnd) + ", vector functions created: " + made);
    }
}
