using Android.Views;
using Java.Interop;

namespace AndroidSdkPeer;

// The only long-lived strong reference to this peer comes from JNI.
// A new managed wrapper for the same Java object must not pass the test.
public sealed class ProbePeer : Java.Lang.Object
{
    public int Checks { get; set; }
}

[Activity(Label = "@string/app_name", MainLauncher = true, Exported = true)]
public sealed class MainActivity : Activity, View.IOnClickListener
{
    private TextView? _status;
    private JniObjectReference _global;
    private WeakReference<ProbePeer>? _original;
    private int _resumes, _pauses, _stops, _clicks;
    private string _peer = "pending", _exception = "pending";

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        SetContentView(Resource.Layout.activity_main);
        _status = FindViewById<TextView>(Resource.Id.status)!;
        FindViewById<Button>(Resource.Id.run_checks)!.SetOnClickListener(this);
        var peer = new ProbePeer();
        _global = peer.PeerReference.NewGlobalRef();
        _original = new WeakReference<ProbePeer>(peer, trackResurrection: true);
        Show("created");
    }

    protected override void OnResume()
    {
        base.OnResume();
        _resumes++;
        Show("resumed");
    }

    protected override void OnPause()
    {
        _pauses++;
        Show("paused");
        base.OnPause();
    }

    protected override void OnStop()
    {
        _stops++;
        Show("stopped");
        base.OnStop();
    }

    protected override void OnDestroy()
    {
        JniObjectReference.Dispose(ref _global);
        _status = null;
        base.OnDestroy();
    }

    public void OnClick(View? view)
    {
        _clicks++;
        try
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            var resolved = JniEnvironment.Runtime.ValueManager.PeekValue(_global);
            if (_original!.TryGetTarget(out var peer) && ReferenceEquals(peer, resolved))
                _peer = ++peer.Checks == _clicks ? "same" : "state lost";
            else
                _peer = "lost";
        }
        catch (Exception ex) { _peer = ex.GetType().Name; }

        try
        {
            _ = Java.Lang.Integer.ParseInt("invalid");
            _exception = "missing";
        }
        catch (Java.Lang.NumberFormatException)
        {
            // The JNI exception must have been cleared before the next call.
            _exception = Java.Lang.Integer.ParseInt("42") == 42 ? "caught + cleared" : "bad result";
        }
        catch (Exception ex) { _exception = ex.GetType().Name; }
        Show("clicked");
    }

    private void Show(string state)
    {
        if (_status is not null)
            _status.Text = $"state={state}\nresume={_resumes} pause={_pauses} stop={_stops}\n" +
                $"clicks={_clicks}\npeer={_peer}\njava={_exception}";
    }
}
