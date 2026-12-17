//Export every function: a TSV list (entry, name, size, references) and decompiled C.
//@category RT75
import ghidra.app.decompiler.DecompInterface;
import ghidra.app.decompiler.DecompileResults;
import ghidra.app.script.GhidraScript;
import ghidra.program.model.listing.Function;
import ghidra.program.model.listing.FunctionIterator;
import java.io.FileWriter;
import java.io.PrintWriter;

public class RyExport extends GhidraScript {
    @Override
    public void run() throws Exception {
        String outDir = getScriptArgs()[0];
        DecompInterface di = new DecompInterface();
        di.openProgram(currentProgram);
        PrintWriter c = new PrintWriter(new FileWriter(outDir + "/decomp.c"));
        PrintWriter l = new PrintWriter(new FileWriter(outDir + "/functions.tsv"));
        FunctionIterator it = currentProgram.getFunctionManager().getFunctions(true);
        int n = 0, failed = 0;
        while (it.hasNext() && !monitor.isCancelled()) {
            Function f = it.next();
            l.println(f.getEntryPoint() + "\t" + f.getName() + "\t" + f.getBody().getNumAddresses()
                    + "\t" + f.getSymbol().getReferenceCount());
            DecompileResults r = di.decompileFunction(f, 60, monitor);
            c.println("// ==== " + f.getEntryPoint() + " " + f.getName());
            if (r != null && r.decompileCompleted()) {
                c.println(r.getDecompiledFunction().getC());
            } else {
                c.println("// decompile failed: " + (r == null ? "null" : r.getErrorMessage()));
                failed++;
            }
            n++;
        }
        c.close();
        l.close();
        di.dispose();
        println("RyExport: " + n + " functions, " + failed + " failed");
    }
}
