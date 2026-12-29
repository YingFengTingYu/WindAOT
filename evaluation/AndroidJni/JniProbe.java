import java.lang.ref.WeakReference;

public final class JniProbe {
    private static native Object refs(Object value);
    private static native void pending(RuntimeException marker);
    private static native void worker(RuntimeException marker, boolean daemon);

    private static WeakReference<Object> observed;
    private static Object fresh() {
        Object value = new Object();
        observed = new WeakReference<>(value);
        return value;
    }
    private static boolean collect() {
        // Android 7 System.gc() may only set a flag until finalization.
        // Request collection directly and still require both weak references
        // to clear after the JNI local is released.
        Runtime.getRuntime().gc();
        return observed.get() == null;
    }
    private static void callback(RuntimeException marker, boolean daemon) {
        if (Thread.currentThread().isDaemon() != daemon) throw new AssertionError("daemon state");
        throw marker;
    }

    public static void main(String[] args) {
        System.load(args[0]);
        Object value = new Object();
        if (refs(value) != value || observed.get() != null) throw new AssertionError("reference lifetime");
        RuntimeException marker = new IllegalStateException("original");
        for (int path = 0; path < 3; path++) {
            try {
                if (path == 0) pending(marker);
                else worker(marker, path == 2);
                throw new AssertionError("missing exception");
            } catch (RuntimeException thrown) {
                if (thrown != marker) throw new AssertionError("exception replaced", thrown);
            }
        }
        System.out.println("PASS JNI local global weak frame pending worker daemon detach");
    }
}
