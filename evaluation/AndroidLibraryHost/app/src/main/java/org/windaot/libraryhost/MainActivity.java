package org.windaot.libraryhost;

import android.app.Activity;
import android.os.Bundle;

public final class MainActivity extends Activity {
    static { System.loadLibrary("host"); }

    private static native boolean dispatch(int event);

    private static void send(int event) {
        if (!dispatch(event)) throw new IllegalStateException("Game callback failed: " + event);
    }

    @Override protected void onCreate(Bundle savedState) {
        super.onCreate(savedState);
        send(1);
    }

    @Override protected void onResume() {
        super.onResume();
        send(2);
    }

    @Override protected void onPause() {
        send(3);
        super.onPause();
    }

    @Override protected void onDestroy() {
        send(4);
        super.onDestroy();
    }
}
