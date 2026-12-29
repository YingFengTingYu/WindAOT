package @PACKAGE@;

public final class @ACTIVITY@ extends android.app.Activity {
    // The original managed IL calls Activity.onCreate nonvirtually via JNI.
    @android.annotation.SuppressLint("MissingSuperCall")
    @Override
    protected void onCreate(android.os.Bundle state) {
        org.windaot.host.ActivityBridge.create(this, state);
    }

    @Override
    protected void onDestroy() {
        try {
            super.onDestroy();
        } finally {
            org.windaot.host.ActivityBridge.destroy(this);
        }
    }
}
