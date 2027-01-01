using CoreGraphics;
using ObjCRuntime;

var handler = new PaletteDelegate();
NSApplication.SharedApplication.Delegate = handler;
NSApplication.Main(args);
GC.KeepAlive(handler);

[Register("PaletteDelegate")]
sealed class PaletteDelegate : NSApplicationDelegate
{
    private NSWindow window = null!;
    private NSTextField label = null!;
    private Palette palette = null!;

    public override void DidFinishLaunching(NSNotification notification)
    {
        window = new NSWindow(new CGRect(0, 0, 360, 220),
            NSWindowStyle.Titled | NSWindowStyle.Closable | NSWindowStyle.Miniaturizable,
            NSBackingStore.Buffered, false) { Title = "Palette" };
        label = NSTextField.CreateLabel("");
        label.Frame = new CGRect(20, 110, 320, 50);
        label.Alignment = NSTextAlignment.Center;
        if (NSFont.BoldSystemFontOfSize(31) is { } titleFont) label.Font = titleFont;
        label.TextColor = NSColor.White;
        var button = new NSButton(new CGRect(110, 38, 140, 34)) {
            Title = "Next color", BezelStyle = NSBezelStyle.Push,
            Target = this, Action = new Selector("advance:")
        };
        window.ContentView!.AddSubview(label);
        window.ContentView.AddSubview(button);
        window.Center();
        window.MakeKeyAndOrderFront(this);
        palette = new Palette(this);
        button.PerformClick(this);
    }

    [Export("advance:")]
    public void Advance(NSObject sender)
    {
        label.StringValue = palette.Advance();
        window.BackgroundColor = palette.Index switch
        {
            0 => NSColor.FromRgb(34, 98, 145),
            1 => NSColor.FromRgb(33, 109, 79),
            _ => NSColor.FromRgb(160, 82, 27)
        };
    }

    public override bool ApplicationShouldTerminateAfterLastWindowClosed(NSApplication sender) => true;
}
