package org.windaot.host;

import android.app.Activity;
import android.content.Context;
import android.content.res.AssetManager;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.util.JsonReader;
import android.util.Log;
import android.widget.ScrollView;
import android.widget.TextView;

import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.InputStreamReader;
import java.lang.ref.WeakReference;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;

/** One native application per process. A recreated Activity only observes that run. */
public class MainActivity extends Activity {
    private static final Handler UI = new Handler(Looper.getMainLooper());
    private static final int MAX_CHARS = 65536;
    private static final StringBuilder OUTPUT = new StringBuilder();
    private static WeakReference<MainActivity> visible = new WeakReference<>(null);
    private static boolean started;
    private static boolean pendingUpdate;
    private static int phase = R.string.starting;
    private static int exitCode;

    private TextView status;
    private TextView console;
    private ScrollView scroll;

    private static native int nativeMain(String workingDirectory, String[] args);

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        setContentView(R.layout.activity_main);
        status = findViewById(R.id.status);
        console = findViewById(R.id.console);
        scroll = findViewById(R.id.scroll);
    }

    @Override
    protected void onStart() {
        super.onStart();
        visible = new WeakReference<>(this);
        display();
        if (!started) {
            started = true;
            Context app = getApplicationContext();
            new Thread(() -> runApplication(app), "WindAOT-main").start();
        }
    }

    @Override
    protected void onStop() {
        if (visible.get() == this) visible.clear();
        super.onStop();
    }

    private static void runApplication(Context app) {
        try {
            File root = new File(app.getFilesDir().getCanonicalFile(), "windaot");
            copyAssets(app.getAssets(), "windaot", root, root, new byte[32768]);
            System.loadLibrary("windaot_app");
            setPhase(R.string.running, 0);
            int result = nativeMain(root.getPath(), readArguments(app));
            setPhase(R.string.finished, result);
        } catch (IOException | RuntimeException | LinkageError error) {
            Log.e("WindAOT", "Native application failed", error);
            onOutput("\n" + error + "\n");
            setPhase(R.string.failed, 0);
        }
    }

    private static String[] readArguments(Context app) throws IOException {
        ArrayList<String> args = new ArrayList<>();
        try (InputStream in = app.getResources().openRawResource(R.raw.windaot_arguments);
             JsonReader reader = new JsonReader(new InputStreamReader(in, StandardCharsets.UTF_8))) {
            reader.beginArray();
            while (reader.hasNext()) args.add(reader.nextString());
            reader.endArray();
        }
        return args.toArray(new String[0]);
    }

    private static void copyAssets(AssetManager assets, String path, File root,
                                   File target, byte[] buffer) throws IOException {
        if (!target.getCanonicalFile().equals(target)) {
            throw new IOException("Unexpected asset path " + target);
        }
        String[] children = assets.list(path);
        if (children == null) throw new IOException("Cannot list " + path);
        if (target.equals(root) || children.length > 0) {
            if (!target.isDirectory() && !target.mkdirs()) {
                throw new IOException("Cannot create " + target);
            }
            for (String name : children) {
                copyAssets(assets, path + "/" + name, root, new File(target, name), buffer);
            }
            return;
        }

        // Replace only packaged files. Leave application-created data untouched.
        File staged = File.createTempFile("wind-", ".tmp", target.getParentFile());
        try {
            try (InputStream in = assets.open(path, AssetManager.ACCESS_STREAMING);
                 FileOutputStream out = new FileOutputStream(staged)) {
                int count;
                while ((count = in.read(buffer)) != -1) out.write(buffer, 0, count);
            }
            if (!staged.renameTo(target)) throw new IOException("Cannot replace " + target);
        } finally {
            if (staged.exists() && !staged.delete()) Log.w("WindAOT", "Cannot remove " + staged);
        }
    }

    // JNI may call this from any thread. Coalesce output without retaining an Activity.
    public static synchronized void onOutput(String text) {
        if (text == null || text.isEmpty()) return;
        if (text.length() >= MAX_CHARS) OUTPUT.setLength(0);
        OUTPUT.append(text, Math.max(0, text.length() - MAX_CHARS), text.length());
        if (OUTPUT.length() > MAX_CHARS) OUTPUT.delete(0, OUTPUT.length() - MAX_CHARS);
        if (Character.isLowSurrogate(OUTPUT.charAt(0))) OUTPUT.deleteCharAt(0);
        requestUpdate();
    }

    private static synchronized void setPhase(int value, int code) {
        phase = value;
        exitCode = code;
        requestUpdate();
    }

    private static void requestUpdate() {
        if (pendingUpdate) return;
        pendingUpdate = true;
        UI.postDelayed(() -> {
            MainActivity activity = visible.get();
            synchronized (MainActivity.class) { pendingUpdate = false; }
            if (activity != null) activity.display();
        }, 50);
    }

    private void display() {
        String text;
        int current;
        int result;
        synchronized (MainActivity.class) {
            text = OUTPUT.toString();
            current = phase;
            result = exitCode;
        }
        status.setText(current == R.string.finished ? getString(current, result) : getString(current));
        boolean follow = !scroll.canScrollVertically(1);
        console.setHint(current == R.string.finished || current == R.string.failed
                ? R.string.console_empty : R.string.console_hint);
        console.setText(text);
        // fullScroll also moves focus. A delayed console update can otherwise
        // take the input connection away from the window's active editor.
        if (follow) scroll.post(() -> {
            if (scroll.isShown()) scroll.scrollTo(0, console.getBottom());
        });
        programStatus(current, result);
    }

    // Delivered on the UI thread, including after Activity recreation.
    protected void programStatus(int state, int code) {}
}
