package org.windaot.host;

import java.util.concurrent.CyclicBarrier;
import java.util.concurrent.TimeUnit;

public final class MainActivity {
    private static native int nativeMain(String directory, String[] arguments);
    private static native boolean live();
    private static native void entered();
    private static native void nested(Throwable marker);
    private static native String position();

    private static final Thread caller = Thread.currentThread();
    private static final CyclicBarrier both = new CyclicBarrier(2);
    private static final RuntimeException first = new RuntimeException("first");
    private static final RuntimeException other = new RuntimeException("other");
    private static final StringBuffer received = new StringBuffer();

    private static void check(boolean condition) {
        if (!condition) throw new AssertionError();
    }

    // No Android dependencies. Allow concurrent notifications to exercise the host gate.
    public static void onOutput(String text) throws Exception {
        if (text.equals("left") || text.equals("right")) {
            both.await(5, TimeUnit.SECONDS);
            throw text.equals("left") ? first : other;
        }
        if (text.equals("first")) throw first;
        if (text.equals("drain")) {
            entered();
            long deadline = System.nanoTime() + TimeUnit.SECONDS.toNanos(5);
            while (live()) {
                check(System.nanoTime() < deadline);
                Thread.yield();
            }
            throw first;
        }
        received.append(text);
        if (text.equals("background")) {
            check(Thread.currentThread() != caller && Thread.currentThread().isDaemon());
        } else if (!text.equals("reentrant")) {
            check(Thread.currentThread() == caller);
            try {
                nested(other);
                throw new AssertionError("pre-existing exception lost");
            } catch (RuntimeException error) {
                check(error == other);
            }
        }
    }

    public static void main(String[] args) {
        System.load(args[0]);
        String mode = args[1], directory = args[2], before = position();
        String[] input = {mode, "", "空 格😀"};
        String expected = null;
        switch (mode) {
            case "noargs": input = null; break;
            case "nul": input[1] = "x\0y"; expected = "Invalid program argument"; break;
            case "null": input[1] = null; expected = "Invalid program argument"; break;
            case "relative": directory = "."; expected = "Expected an absolute"; break;
            case "missing": directory += "/absent"; expected = "Cannot enter"; break;
            case "prior": expected = "already pending"; break;
            case "native": expected = "Uncaught native exception"; break;
        }
        check(!live());
        try {
            int code = nativeMain(directory, input);
            check(code == 23 && (mode.equals("success") || mode.equals("noargs")));
        } catch (IllegalStateException error) {
            check(expected != null && error.getMessage().startsWith(expected));
        } catch (RuntimeException error) {
            if (mode.equals("overlap")) {
                check(error == first || error == other);
                Throwable[] suppressed = error.getSuppressed();
                check(suppressed.length == 1 && suppressed[0] == (error == first ? other : first));
            } else {
                check(mode.equals("foreground") || mode.equals("background") || mode.equals("drain"));
                check(error == first);
            }
        } finally {
            check(before.equals(position()) && !live());
        }
        check(received.toString().equals(mode.equals("success") ? "a\0b你好😀reentrantbackground" : ""));
        try {
            nativeMain(directory, null);
            throw new AssertionError("second nativeMain accepted");
        } catch (IllegalStateException error) {
            check(error.getMessage().startsWith("WindAOT already started"));
        }
        System.out.println("PASS console " + mode);
    }
}
