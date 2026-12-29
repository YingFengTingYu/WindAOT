namespace LifecycleProbe;

[Activity(MainLauncher = true, Label = "@string/title")]
public sealed class MainActivity : Activity
{
    private const int Failed = -1, Constructed = 1, New = 2, Restored = 3, Restarted = 4;
    private const int StartingNew = 5, StartingRestored = 6, StartingAgain = 7;
    private const int Resumed = 8, Paused = 9, Stopped = 10, Destroyed = 11;
    private int _phase;

    public MainActivity()
    {
        _phase = Constructed;
    }

    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state);
        SetContentView(Resource.Layout.starting);
        if (_phase != Constructed)
            _phase = Failed;
        else
            _phase = state is null ? New : Restored;
    }

    protected override void OnStart()
    {
        base.OnStart();
        if (_phase == New)
            _phase = StartingNew;
        else if (_phase == Restored)
            _phase = StartingRestored;
        else if (_phase == Restarted)
            _phase = StartingAgain;
        else
            _phase = Failed;
    }

    protected override void OnResume()
    {
        base.OnResume();
        if (_phase == StartingNew)
            SetContentView(Resource.Layout.created);
        else if (_phase == StartingRestored)
            SetContentView(Resource.Layout.restored);
        else if (_phase == StartingAgain)
            SetContentView(Resource.Layout.restarted);
        else if (_phase != Paused)
        {
            SetContentView(Resource.Layout.error);
            _phase = Failed;
            return;
        }
        // A brief interruption can resume directly without a stop or restart.
        _phase = Resumed;
    }

    protected override void OnPause()
    {
        base.OnPause();
        _phase = _phase == Resumed ? Paused : Failed;
    }

    protected override void OnStop()
    {
        base.OnStop();
        _phase = _phase == Paused ? Stopped : Failed;
    }

    protected override void OnRestart()
    {
        base.OnRestart();
        _phase = _phase == Stopped ? Restarted : Failed;
    }

    protected override void OnDestroy()
    {
        base.OnDestroy();
        _phase = Destroyed;
    }
}
