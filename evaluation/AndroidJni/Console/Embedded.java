package example.embed;

public final class Embedded {
    private static native void bind();
    private static native int launch(String directory, String[] arguments);
    private static final RuntimeException failure = new RuntimeException("worker failed");
    private static final StringBuffer output = new StringBuffer();
    private static final Thread caller = Thread.currentThread();

    private static void onOutput(String text) {
        if (text.equals("first") || text.equals("background")) {
            if (Thread.currentThread() == caller || !Thread.currentThread().isDaemon())
                throw new AssertionError("expected attached worker");
            if (text.equals("first")) throw failure;
        }
        output.append(text);
    }

    public static void main(String[] args) {
        System.load(args[0]);
        bind();
        String mode = args[1], directory = args[2];
        try {
            int code = launch(directory, new String[]{mode, "", "空 格😀"});
            if (!mode.equals("success") || code != 23 || !output.toString().equals("a\0b你好😀background"))
                throw new AssertionError("unexpected output or exit code");
        } catch (RuntimeException thrown) {
            if (!mode.equals("background") || thrown != failure || output.length() != 0) throw thrown;
        }
        try {
            launch(directory, null);
            throw new AssertionError("second launch accepted");
        } catch (IllegalStateException expected) {
            if (!expected.getMessage().startsWith("WindAOT already started")) throw expected;
        }
        System.out.println("PASS embedded " + mode);
    }
}
