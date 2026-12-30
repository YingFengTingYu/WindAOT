package org.windaot.host;

import android.app.Activity;
import android.content.res.Resources;
import android.os.Bundle;

public final class ActivityBridge {
    static {
        @CRYPTO_LOAD@
        System.loadLibrary("windaot_app");
        start();
    }

    private ActivityBridge() {}

    public static native void start();
    public static native void create(Activity activity, Bundle state);
    public static native void lifecycle(Activity activity, int event);
    public static native void destroy(Activity activity);

    public static void setContentView(Activity activity, int id) {
        switch (id) {
@LAYOUT_CASES@
            default:
                throw new Resources.NotFoundException("Unknown SDK layout ID 0x" + Integer.toHexString(id));
        }
    }
}
