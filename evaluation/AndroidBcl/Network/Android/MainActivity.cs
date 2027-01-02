using Android.App;
using Android.OS;
using Android.Util;
using Android.Widget;

namespace AndroidNetwork;

[Activity(MainLauncher = true, Exported = true)]
public sealed class MainActivity : Activity
{
    protected override void OnCreate(Bundle? state)
    {
        base.OnCreate(state);
        var output = new TextView(this);
        SetContentView(output);
        _ = Task.Run(() => Cases.Run(line =>
        {
            Log.Info("WindNetwork", line);
            RunOnUiThread(() => output.Append(line + "\n"));
        }));
    }
}
