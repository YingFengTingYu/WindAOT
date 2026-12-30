package org.windaot.host;

import android.view.Surface;
import java.lang.ref.WeakReference;
import java.util.Arrays;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.FutureTask;
import java.util.concurrent.TimeUnit;

// Same JNI surface as WindowActivity, without Android UI services.
public final class WindowActivity {
    private native int attachWindow(boolean restored);
    private native void publish(int token, int kind, int a, int b, int c, int d, String text);
    private native void surface(int token, Surface view, int width, int height, int format);

    private static native int poll(int[] words, char[] text, int timeout);
    private static native int present(int token, int generation, int length, int width);
    private static native int references();
    private static native int command(int token, int cmd, int request, String text, Throwable expected);

    private final Thread owner = Thread.currentThread();
    private final CountDownLatch entered = new CountDownLatch(1), release = new CountDownLatch(1);
    private final RuntimeException marker = new RuntimeException("callback marker");
    private volatile int calls, lastCommand, lastRequest;
    private volatile String lastText;

    private boolean enqueue(int cmd, int request, String text) throws InterruptedException {
        check(Thread.currentThread() != owner && Thread.currentThread().isDaemon(), "worker attachment");
        ++calls;
        lastCommand = cmd;
        lastRequest = request;
        lastText = text;
        if (request == 91) throw marker;
        if (request == 92) return false;
        if (request == 93) {
            entered.countDown();
            check(release.await(5, TimeUnit.SECONDS), "destroy blocked by enqueue");
        }
        return true;
    }

    private static void check(boolean ok, String message) {
        if (!ok) throw new AssertionError(message);
    }

    private static void reject(Runnable action) {
        try { action.run(); }
        catch (IllegalStateException expected) { return; }
        throw new AssertionError("invalid callback accepted");
    }

    private static final char[] EMPTY = new char[0];
    private static final String MIXED = "A\0\ud83d\ude03中\ud800!";
    private static final String PERMISSION = "android.permission.INTERNET";

    private static int[] next(String text) {
        int[] words = new int[8];
        char[] copy = new char[text.length()];
        check(poll(words, copy, 0) == 1 && words[7] == copy.length && text.equals(new String(copy)),
              "poll payload " + Arrays.toString(words));
        return words;
    }

    private static void event(int kind, int token, int generation, int a, int b, int c, int d, String text) {
        int[] got = next(text);
        check(Arrays.equals(got, new int[] {kind, token, generation, a, b, c, d, text.length()}),
              "unexpected header " + Arrays.toString(got));
    }

    private void lifecycle(int token, int generation, int kind) {
        publish(token, kind, 0, 0, 0, 0, null);
        event(kind, token, generation, 0, 0, 0, 0, "");
    }

    private void queue(int t) throws Exception {
        int[] header = new int[8];
        check(poll(new int[7], EMPTY, 0) == -1 && poll(header, EMPTY, -2) == -1
              && poll(header, EMPTY, 60001) == -1 && poll(header, EMPTY, 1) == 0, "poll bounds");
        FutureTask<Integer> waiting = new FutureTask<>(() -> poll(header, EMPTY, -1));
        Thread consumer = new Thread(waiting);
        consumer.setDaemon(true);
        consumer.start();
        publish(t, 11, 1, 29, 97, 0, null);
        check(waiting.get(5, TimeUnit.SECONDS) == 1 &&
              Arrays.equals(header, new int[] {11, t, 0, 1, 29, 97, 0, 0}), "cross-thread poll");

        publish(t, 12, 2, 4, -1, -1, MIXED);
        check(poll(header, new char[MIXED.length() - 1], 0) == -3 &&
              Arrays.equals(header, new int[] {12, t, 0, 2, 4, -1, -1, MIXED.length()}), "retry header");

        // Fill the queue between polls. The reserved event must survive overflow.
        for (int id = 1; id <= 300; ++id) publish(t, 15, id, 0, 2, 0, null);
        publish(t, 11, 0, 29, 97, 0, null); // Input cannot displace one of the 255 results.
        event(12, t, 0, 2, 4, -1, -1, MIXED);
        event(16, 0, 0, 46, 0, 0, 0, "");
        for (int id = 46; id <= 300; ++id) event(15, t, 0, id, 0, 2, 0, "");

        // Evict the move before a focus change or a key. A producer that
        // keeps pace with the consumer must not starve real events.
        publish(t, 7, 1, 0, 0, 0, null);
        publish(t, 10, 2, 0, 1, 0, null);
        for (int repeat = 1; repeat <= 255; ++repeat) publish(t, 11, 0, 29, 97, repeat, null);
        event(16, 0, 0, 1, 0, 0, 0, "");
        publish(t, 11, 0, 29, 97, 256, null);
        event(7, t, 0, 1, 0, 0, 0, "");
        publish(t, 11, 0, 29, 97, 257, null);
        event(16, 0, 0, 1, 0, 0, 0, "");
        publish(t, 11, 0, 29, 97, 258, null);
        event(11, t, 0, 0, 29, 97, 2, "");
        event(16, 0, 0, 1, 0, 0, 0, "");
        for (int repeat = 4; repeat <= 258; ++repeat) event(11, t, 0, 0, 29, 97, repeat, "");

        String limit = "x".repeat(16384);
        publish(t, 13, 6, 0, 0, 0, limit);
        event(13, t, 0, 6, 0, 0, 0, limit);
        reject(() -> publish(t, 13, 6, 0, 0, 0, limit + "x"));
        reject(() -> publish(t, 8, 0, 0, 0, 0, null));
        check(command(t, 1, 1, limit + "x", null) == -1 && command(t, 2, 2, MIXED, null) == -1
              && command(t, 3, 3, null, null) == -1 && calls == 0, "command bounds");
    }

    private void commands(int t) {
        check(command(t, 1, 11, MIXED, null) == 0 && lastCommand == 1 && lastRequest == 11
              && MIXED.equals(lastText), "ShowIme UTF-16");
        check(command(t, 3, 12, PERMISSION, null) == 0 && lastCommand == 3 && lastRequest == 12
              && PERMISSION.equals(lastText), "CheckPermission");
        publish(t, 14, 12, 1, 3, 0, PERMISSION);
        event(14, t, 0, 12, 1, 3, 0, PERMISSION);
        check(command(t, 4, 13, PERMISSION, null) == 0 && lastCommand == 4, "RequestPermission");
        publish(t, 14, 13, -3, 4, 0, PERMISSION);
        event(14, t, 0, 13, -3, 4, 0, PERMISSION);
        check(command(t, 2, 91, null, marker) == -4 && command(t, 2, 92, null, null) == -4,
              "callback throw and refusal");
        check(command(t, 2, 14, null, null) == 0 && lastText == null && calls == 6, "callback recovery");
    }

    private static int available(int t) {
        int[] words = next("");
        int g = words[2];
        check(g > 0 && Arrays.equals(words, new int[] {8, t, g, 3, 2, 1, 0, 0}) && references() == 1,
              "surface acquired");
        return g;
    }

    private void frames(int t) {
        Surface view = new Surface();
        surface(t, view, 3, 2, 1);
        // The first move in a full queue must not evict the only surface
        // dimensions or a down/up transition.
        for (int i = 0; i < 255; ++i) publish(t, 10, i % 2, 0, 0, 0, null);
        publish(t, 10, 2, 0, 1, 0, null);
        event(16, 0, 0, 1, 0, 0, 0, "");
        int g = available(t);
        for (int i = 0; i < 255; ++i) event(10, t, g, i % 2, 0, 0, 0, "");
        publish(t, 10, 1, 0, 1, 0, null);
        event(10, t, g, 1, 0, 1, 0, "");
        check(present(t, g, 27, 3) == 0 && present(t, g, 26, 3) == -3
              && present(t, g, 27, 2) == -5, "frame geometry");
        publish(t, 10, 2, 1, 0, 1, null);
        publish(t, 10, 2, 1, 2, 1, null);
        publish(t, 10, 2, 2, 1, 0, null);
        event(10, t, g, 2, 1, 2, 1, "");
        event(10, t, g, 2, 2, 1, 0, "");
        lifecycle(t, g, 4);
        check(present(t, g, 27, 3) == -6, "background frame");
        lifecycle(t, g, 3);
        surface(t, view, 3, 2, 1);
        event(9, t, g, 0, 0, 0, 0, "");
        int replacement = available(t);
        check(g != replacement && present(t, g, 27, 3) == -2
              && present(t, replacement, 27, 3) == 0, "stale generation");
        surface(t, null, 0, 0, 0);
        event(9, t, replacement, 0, 0, 0, 0, "");
        check(references() == 0 && present(t, replacement, 27, 3) == -5, "surface lost");
    }

    private void retire(int t) throws Exception {
        surface(t, new Surface(), 3, 2, 1);
        int g = available(t);
        FutureTask<Integer> pending = new FutureTask<>(() -> command(t, 5, 93, null, null));
        new Thread(pending).start();
        try {
            check(entered.await(5, TimeUnit.SECONDS), "callback not entered");
            publish(t, 6, 1, 0, 0, 0, null);
            event(9, t, g, 0, 0, 0, 0, "");
            event(6, t, 0, 1, 0, 0, 0, "");
        } finally {
            release.countDown();
        }
        check(pending.get(5, TimeUnit.SECONDS) == 0 && references() == 0, "command in flight");
        publish(t, 3, 0, 0, 0, 0, null);
        surface(t, new Surface(), 3, 2, 1);
        check(present(t, g, 27, 3) == -2 && command(t, 2, 20, null, null) == -2
              && references() == 0 && poll(new int[8], EMPTY, 0) == 0, "retired token");
    }

    private static WeakReference<WindowActivity> orphan() {
        WindowActivity peer = new WindowActivity();
        int token = peer.attachWindow(false);
        check(token > 0, "attach weak peer");
        peer.surface(token, new Surface(), 3, 2, 1);
        return new WeakReference<>(peer);
    }

    public static void main(String[] args) throws Exception {
        System.load(args[0]);
        WindowActivity first = new WindowActivity(), second = new WindowActivity();
        int t = first.attachWindow(false);
        check(t > 0, "token");
        event(1, t, 0, 0, 0, 0, 0, "");
        first.lifecycle(t, 0, 2);
        first.lifecycle(t, 0, 3);
        reject(() -> second.publish(t, 6, 0, 0, 0, 0, null));
        reject(() -> second.surface(t, new Surface(), 3, 2, 1));
        first.queue(t);
        first.commands(t);
        first.frames(t);
        first.retire(t);
        int u = second.attachWindow(true);
        check(u > t && command(t, 2, 21, null, null) == -2 && command(u, 2, 22, null, null) == 0
              && second.calls == 1, "recreated activity");
        event(1, u, 0, 1, 0, 0, 0, "");
        second.lifecycle(u, 0, 6);

        WeakReference<WindowActivity> weak = orphan();
        int token = next("")[1];
        available(token);
        for (int i = 0; i < 8 && weak.get() != null; ++i) System.gc();
        check(weak.get() == null && command(token, 2, 23, null, null) == -2, "weak peer");
        check(references() == 0 && poll(new int[8], EMPTY, 0) == 0, "unfinished work");
        System.out.println("PASS window utf16 retry overflow token permission callback surface retire gc");
    }
}
