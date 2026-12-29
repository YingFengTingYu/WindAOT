package org.windaot.jniart335;

import android.app.Activity;
import android.os.Bundle;
import android.util.Log;
import android.widget.ScrollView;
import android.widget.TextView;
import java.io.File;
import java.io.FileNotFoundException;
import java.lang.reflect.InvocationTargetException;

public final class MainActivity extends Activity {
    private static final String TAG = "WindAOT-JNI";

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        TextView result = new TextView(this);
        result.setText("Running JNI probe...");
        result.setTextSize(18);
        ScrollView scroll = new ScrollView(this);
        scroll.addView(result);
        setContentView(scroll);

        String directory = getApplicationInfo().nativeLibraryDir;
        new Thread(() -> {
            String message = runProbe(directory);
            runOnUiThread(() -> {
                if (!isDestroyed()) result.setText(message);
            });
        }, TAG).start();
    }

    // JniProbe has one static weak reference. Do not overlap runs after rotation.
    private static synchronized String runProbe(String directory) {
        try {
            if (directory == null) throw new FileNotFoundException("No native library directory");
            File lib = new File(directory, "libprobe.so");
            if (!lib.isAbsolute() || !lib.isFile()) throw new FileNotFoundException(lib.toString());
            Class.forName("JniProbe").getMethod("main", String[].class)
                .invoke(null, (Object) new String[] { lib.getAbsolutePath() });
            String message = "PASS JNI\n" + lib.getAbsolutePath();
            Log.i(TAG, message);
            return message;
        } catch (Throwable failure) {
            if (failure instanceof InvocationTargetException && failure.getCause() != null)
                failure = failure.getCause();
            Log.e(TAG, "JNI probe failed", failure);
            return "FAIL JNI\n" + failure + "\n" + Log.getStackTraceString(failure);
        }
    }
}
