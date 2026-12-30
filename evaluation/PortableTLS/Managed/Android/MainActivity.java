package org.windaot.host;

import java.util.Arrays;

// Shell test host for a disposable Android emulator. The entry point and
// library load order are the same as the generated console Activity.
public final class MainActivity {
    private static native int nativeMain(String directory, String[] args);

    private static void onOutput(String text) {
        System.err.print(text);
    }

    public static void main(String[] args) {
        String root = args[0];
        System.load(root + "/libSystem.Security.Cryptography.Native.Android.so");
        System.load(root + "/libwindaot_app.so");
        System.exit(nativeMain(root, Arrays.copyOfRange(args, 1, args.length)));
    }
}
