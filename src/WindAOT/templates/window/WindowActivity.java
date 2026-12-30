package org.windaot.host;

import android.content.pm.PackageInfo;
import android.content.pm.PackageManager;
import android.content.pm.PermissionInfo;
import android.graphics.PixelFormat;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.text.Editable;
import android.text.InputFilter;
import android.text.SpanWatcher;
import android.text.Spannable;
import android.text.Spanned;
import android.text.TextUtils;
import android.util.Log;
import android.view.KeyEvent;
import android.view.MotionEvent;
import android.view.Surface;
import android.view.SurfaceHolder;
import android.view.SurfaceView;
import android.view.View;
import android.view.ViewGroup;
import android.view.WindowInsets;
import android.view.inputmethod.BaseInputConnection;
import android.view.inputmethod.EditorInfo;
import android.view.inputmethod.InputMethodManager;
import android.widget.EditText;
import android.widget.LinearLayout;

import java.util.Arrays;

import static android.view.ViewGroup.LayoutParams.MATCH_PARENT;
import static android.view.ViewGroup.LayoutParams.WRAP_CONTENT;

/** All Activity, Surface and editor state belongs to the UI thread. */
public final class WindowActivity extends MainActivity implements SurfaceHolder.Callback {
    private static final int STARTED = 2, RESUMED = 3, PAUSED = 4, STOPPED = 5, DESTROYED = 6, FOCUS = 7;
    private static final int TOUCH = 10, KEY = 11, TEXT = 12, EDITOR_ACTION = 13, PERMISSION = 14, RESULT = 15;
    private static final int SHOW_IME = 1, HIDE_IME = 2, CHECK = 3, REQUEST = 4, FINISH = 5;
    private static final int UNDECLARED = -1, BUSY = -2, CANCELED = -3, INVALID = -4, FAILURE = -5;
    private static final String[] PERMISSIONS = { @WINDOW_PERMISSIONS@ };

    private native int attachWindow(boolean restored);
    private native void publish(int token, int kind, int a, int b, int c, int d, String text);
    private native void surface(int token, Surface view, int width, int height, int format);

    private final Handler ui = new Handler(Looper.getMainLooper());
    private int token;
    private boolean resumed, hasSurface, showKeyboard;
    private View console;
    private LinearLayout panel;
    private SurfaceView screen;
    private Editor editor;

    private void event(int kind, int value) {
        if (token > 0) publish(token, kind, value, 0, 0, 0, null);
    }

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        @CRYPTO_LOAD@
        System.loadLibrary("windaot_app");
        token = attachWindow(state != null);
        if (token <= 0) throw new IllegalStateException("Could not bind the Android window");

        ViewGroup content = findViewById(android.R.id.content);
        console = content.getChildAt(0);
        console.setVisibility(View.GONE);
        panel = new LinearLayout(this);
        panel.setOrientation(LinearLayout.VERTICAL);
        if (Build.VERSION.SDK_INT >= 30) {
            panel.setOnApplyWindowInsetsListener((view, insets) -> {
                android.graphics.Insets edges = insets.getInsets(WindowInsets.Type.systemBars()
                        | WindowInsets.Type.displayCutout() | WindowInsets.Type.ime());
                view.setPadding(edges.left, edges.top, edges.right, edges.bottom);
                return insets;
            });
        } else {
            panel.setFitsSystemWindows(true);
        }

        screen = new SurfaceView(this);
        screen.getHolder().setFormat(PixelFormat.RGBA_8888);
        screen.getHolder().addCallback(this);
        screen.setOnTouchListener(this::touch);
        panel.addView(screen, new LinearLayout.LayoutParams(MATCH_PARENT, 0, 1));
        editor = new Editor();
        panel.addView(editor, new LinearLayout.LayoutParams(MATCH_PARENT, WRAP_CONTENT));
        content.addView(panel, MATCH_PARENT, MATCH_PARENT);
    }

    @Override
    protected void onStart() {
        super.onStart();
        event(STARTED, 0);
    }

    @Override
    protected void onResume() {
        super.onResume();
        resumed = true;
        event(RESUMED, 0);
        if (showKeyboard) ui.post(this::openKeyboard);
    }

    @Override
    protected void onPause() {
        super.onPause();
        resumed = false;
        event(PAUSED, 0);
    }

    @Override
    protected void onStop() {
        super.onStop();
        event(STOPPED, 0);
    }

    @Override
    public void onWindowFocusChanged(boolean focused) {
        super.onWindowFocusChanged(focused);
        event(FOCUS, focused ? 1 : 0);
        if (focused && showKeyboard) ui.post(this::openKeyboard);
    }

    @Override
    protected void programStatus(int state, int code) {
        super.programStatus(state, code);
        if (state == R.string.finished || state == R.string.failed) closePanel();
    }

    private void closePanel() {
        if (panel == null) return;
        if (permissionRequest != 0) completePermission(CANCELED);
        hideEditor();
        editor.setOnEditorActionListener(null);
        screen.setOnTouchListener(null);
        screen.getHolder().removeCallback(this);
        loseSurface();
        if (panel.getParent() != null) ((ViewGroup) panel.getParent()).removeView(panel);
        panel = null;
        screen = null;
        editor = null;
        console.setVisibility(View.VISIBLE);
    }

    @Override
    protected void onDestroy() {
        try {
            closePanel();
        } finally {
            ui.removeCallbacksAndMessages(null);
            int current = token;
            token = 0;
            try {
                if (current > 0) publish(current, DESTROYED, isChangingConfigurations() ? 1 : 0, 0, 0, 0, null);
            } finally {
                super.onDestroy();
            }
        }
    }

    @Override
    public void surfaceCreated(SurfaceHolder holder) {
        // surfaceChanged supplies the first usable size and pixel format.
    }

    @Override
    public void surfaceChanged(SurfaceHolder holder, int format, int width, int height) {
        if (screen == null || holder != screen.getHolder()) return;
        if (!holder.getSurface().isValid() || width <= 0 || height <= 0) {
            loseSurface();
            return;
        }
        // Touch coordinates and the worker framebuffer must use the same pixels.
        if (width != screen.getWidth() || height != screen.getHeight()) {
            Log.w("WindAOT", "Surface size differs from the window view");
            loseSurface();
            return;
        }
        surface(token, holder.getSurface(), width, height, format);
        hasSurface = true;
    }

    @Override
    public void surfaceDestroyed(SurfaceHolder holder) {
        loseSurface();
    }

    private void loseSurface() {
        if (hasSurface) {
            hasSurface = false;
            surface(token, null, 0, 0, 0);
        }
    }

    private boolean touch(View view, MotionEvent input) {
        int action = input.getActionMasked();
        switch (action) {
            case MotionEvent.ACTION_DOWN:
            case MotionEvent.ACTION_POINTER_DOWN:
                pointer(input, input.getActionIndex(), MotionEvent.ACTION_DOWN);
                break;
            case MotionEvent.ACTION_UP:
            case MotionEvent.ACTION_POINTER_UP:
                pointer(input, input.getActionIndex(), MotionEvent.ACTION_UP);
                if (action == MotionEvent.ACTION_UP) view.performClick();
                break;
            case MotionEvent.ACTION_MOVE:
            case MotionEvent.ACTION_CANCEL:
                for (int i = 0; i < input.getPointerCount(); ++i) pointer(input, i, action);
                break;
            default:
                return false;
        }
        return true;
    }

    private void pointer(MotionEvent input, int index, int action) {
        publish(token, TOUCH, action, input.getPointerId(index),
                (int) Math.floor(input.getX(index)), (int) Math.floor(input.getY(index)), null);
    }

    @Override
    public boolean dispatchKeyEvent(KeyEvent key) {
        int action = key.getAction(), code = key.getKeyCode();
        if (panel != null && (action == KeyEvent.ACTION_DOWN || action == KeyEvent.ACTION_UP)
                && code != KeyEvent.KEYCODE_BACK && code != KeyEvent.KEYCODE_VOLUME_DOWN
                && code != KeyEvent.KEYCODE_VOLUME_UP && code != KeyEvent.KEYCODE_VOLUME_MUTE) {
            publish(token, KEY, action, code, key.getUnicodeChar(), key.getRepeatCount(), null);
        }
        return super.dispatchKeyEvent(key);
    }

    // JNI calls from a worker never execute Activity code inline. A task
    // posted during teardown observes a retired token on the UI thread.
    private boolean enqueue(int command, int request, String text) {
        return ui.post(() -> {
            if (token == 0) return;
            boolean canceled = panel == null || isFinishing();
            if (command == CHECK || command == REQUEST) {
                int status = canceled ? CANCELED : permission(command, request, text);
                if (status != PENDING) publish(token, PERMISSION, request, status, command, 0, text);
                return;
            }
            int status = canceled ? CANCELED : execute(command, text);
            publish(token, RESULT, request, status, command, 0, null);
        });
    }

    private int execute(int command, String text) {
        switch (command) {
            case SHOW_IME:
                if (!resumed) return BUSY;
                editor.setVisibility(View.VISIBLE);
                editor.getText().removeSpan(editor);
                editor.setText(text == null ? "" : text);
                if (!editor.requestFocus()) {
                    hideEditor();
                    return FAILURE;
                }
                editor.setSelection(editor.length());
                editor.snapshot(true);
                showKeyboard = true;
                ui.post(this::openKeyboard);
                return 0;
            case HIDE_IME:
                hideEditor();
                return 0;
            case FINISH:
                finish();
                return 0;
            default:
                return INVALID;
        }
    }

    private void openKeyboard() {
        if (!showKeyboard || !resumed || !hasWindowFocus() || !editor.hasFocus()) return;
        showKeyboard = false;
        if (Build.VERSION.SDK_INT >= 30 && editor.getWindowInsetsController() != null) {
            editor.getWindowInsetsController().show(WindowInsets.Type.ime());
        } else {
            getSystemService(InputMethodManager.class).showSoftInput(editor, 0);
        }
    }

    private void hideEditor() {
        showKeyboard = false;
        if (editor.getVisibility() != View.VISIBLE) return;
        editor.snapshot(false);
        if (editor.isAttachedToWindow() && hasWindowFocus()) {
            if (Build.VERSION.SDK_INT >= 30 && editor.getWindowInsetsController() != null) {
                editor.getWindowInsetsController().hide(WindowInsets.Type.ime());
            } else {
                getSystemService(InputMethodManager.class).hideSoftInputFromWindow(editor.getWindowToken(), 0);
            }
        }
        editor.setVisibility(View.GONE);
        editor.clearFocus();
        editor.getText().removeSpan(editor);
    }

    // Composition can move or finish without any text or selection change.
    // Read the complete Editable after spans and selection have settled.
    private final class Editor extends EditText implements SpanWatcher {
        private boolean queued;
        private String previous;
        private int start, end, composingStart, composingEnd;

        Editor() {
            super(WindowActivity.this);
            setSaveEnabled(false);
            setSingleLine(true);
            setFilters(new InputFilter[] { new InputFilter.LengthFilter(16384) });
            setImeOptions(EditorInfo.IME_ACTION_DONE | EditorInfo.IME_FLAG_NO_EXTRACT_UI);
            setVisibility(GONE);
            setOnEditorActionListener((view, action, key) -> {
                if (editor != this || getVisibility() != VISIBLE) return false;
                if (key == null || key.getAction() == KeyEvent.ACTION_DOWN) {
                    snapshot(false);
                    publish(token, EDITOR_ACTION, action, key == null ? 0 : key.getKeyCode(), 0, 0, previous);
                }
                return true;
            });
        }

        private void changed() {
            if (editor != this || getVisibility() != VISIBLE || queued) return;
            queued = true;
            ui.post(() -> {
                queued = false;
                if (editor == this && getVisibility() == VISIBLE) snapshot(false);
            });
        }

        void snapshot(boolean force) {
            Editable text = getText();
            if (text.getSpanStart(this) < 0)
                text.setSpan(this, 0, text.length(), Spanned.SPAN_INCLUSIVE_INCLUSIVE);
            int a = getSelectionStart(), b = getSelectionEnd();
            int c = BaseInputConnection.getComposingSpanStart(text);
            int d = BaseInputConnection.getComposingSpanEnd(text);
            if (!force && a == start && b == end && c == composingStart && d == composingEnd
                    && TextUtils.equals(previous, text)) return;
            start = a;
            end = b;
            composingStart = c;
            composingEnd = d;
            previous = text.toString();
            publish(token, TEXT, a, b, c, d, previous);
        }

        @Override
        protected void onTextChanged(CharSequence text, int start, int before, int count) {
            super.onTextChanged(text, start, before, count);
            changed();
        }

        @Override
        protected void onSelectionChanged(int start, int end) {
            super.onSelectionChanged(start, end);
            changed();
        }

        @Override public void onSpanAdded(Spannable text, Object what, int start, int end) { changed(); }
        @Override public void onSpanRemoved(Spannable text, Object what, int start, int end) { changed(); }
        @Override public void onSpanChanged(Spannable text, Object what, int a, int b, int c, int d) { changed(); }
    }

    // Platform request codes are separate from the managed request ID. A
    // delayed result for a rotated Activity cannot finish its successor's call.
    private static final int PENDING = 2;
    private static int nextPermissionCode;
    private int permissionCode, permissionRequest;
    private String permissionName;

    @SuppressWarnings("deprecation") // The legacy PackageManager overloads support API 24.
    private int permission(int command, int request, String name) {
        if (name == null || !name.matches("android\\.permission\\.[A-Z0-9_]+")) return INVALID;
        if (!Arrays.asList(PERMISSIONS).contains(name)) return UNDECLARED;
        if (command == REQUEST && permissionRequest != 0) return BUSY;
        try {
            PackageManager pm = getPackageManager();
            PackageInfo info = pm.getPackageInfo(getPackageName(), PackageManager.GET_PERMISSIONS);
            if (info.requestedPermissions == null || !Arrays.asList(info.requestedPermissions).contains(name))
                return UNDECLARED;
            PermissionInfo permission;
            try {
                permission = pm.getPermissionInfo(name, 0);
            } catch (PackageManager.NameNotFoundException unsupported) {
                return INVALID;
            }
            if (checkSelfPermission(name) == PackageManager.PERMISSION_GRANTED) return 1;
            if (command == CHECK) return 0;
            if ((permission.protectionLevel & PermissionInfo.PROTECTION_MASK_BASE) != PermissionInfo.PROTECTION_DANGEROUS)
                return INVALID;
            if (!resumed) return BUSY;

            nextPermissionCode = nextPermissionCode % 65535 + 1;
            permissionCode = nextPermissionCode;
            permissionRequest = request;
            permissionName = name;
            requestPermissions(new String[] { name }, permissionCode);
            return PENDING;
        } catch (PackageManager.NameNotFoundException | RuntimeException failure) {
            Log.e("WindAOT", "Android permission operation failed", failure);
            if (command == REQUEST) clearPermission();
            return FAILURE;
        }
    }

    private void clearPermission() {
        permissionRequest = permissionCode = 0;
        permissionName = null;
    }

    private void completePermission(int result) {
        String name = permissionName;
        int request = permissionRequest;
        clearPermission();
        publish(token, PERMISSION, request, result, REQUEST, 0, name);
    }

    @Override
    public void onRequestPermissionsResult(int code, String[] names, int[] results) {
        super.onRequestPermissionsResult(code, names, results);
        if (permissionRequest == 0 || permissionCode != code) return;
        if (names.length == 0 || results.length == 0) completePermission(CANCELED);
        else if (names.length != 1 || results.length != 1 || !permissionName.equals(names[0]))
            completePermission(FAILURE);
        else completePermission(results[0] == PackageManager.PERMISSION_GRANTED ? 1 : 0);
    }
}
