package org.windaot.host;

// A command-line class with the exact name exported by the console JNI host.
// This fixture does not instantiate an Android Activity.
public final class MainActivity {
    private static native int nativeMain(String directory, String[] args);
    private static final StringBuilder output = new StringBuilder();
    private static int calls;

    public static synchronized void onOutput(String chunk) {
        ++calls;
        output.append(chunk);
    }

    public static void main(String[] args) throws Exception {
        String mode = args[0];
        String abi = args[3];
        String text = args[4];
        if (!"中文🌱".equals(text) || text.getBytes("UTF-8").length != 10
                || !"riscv64".equals(System.getProperty("os.arch"))
                || !"Dalvik".equals(System.getProperty("java.vm.name"))) {
            throw new AssertionError("Wrong VM, architecture or text");
        }
        if ("smoke".equals(mode)) {
            System.out.println("ART smoke PASS " + text);
            return;
        }
        System.load(args[1]);
        if ("load".equals(mode)) {
            System.out.println("ART load PASS");
            return;
        }
        int code = nativeMain(args[2], new String[] { abi, text });
        String want = "target=" + abi
                + " process=RiscV64 rid=windaot-experimental-android-riscv64 width=8\n"
                + "AndroidRuntime PASS " + abi + " " + text + "\n";
        synchronized (MainActivity.class) {
            System.out.println("nativeMain=" + code + " callbacks=" + calls);
            System.out.print(output);
            if (code != 0 || calls == 0 || !output.toString().equals(want)) {
                throw new AssertionError("Managed output mismatch");
            }
        }
        if ("twice".equals(mode)) {
            try {
                nativeMain(args[2], new String[] { abi, text });
                throw new AssertionError("Second call accepted");
            } catch (IllegalStateException ex) {
                if (!"WindAOT already started in this process".equals(ex.getMessage())) throw ex;
            }
        } else if (!"single".equals(mode)) {
            throw new AssertionError(mode);
        }
        System.out.println("ART " + mode + " PASS");
    }
}
