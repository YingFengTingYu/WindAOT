#if FLIPSIDE_EXTENDED
using System.Text;
using WindEngine.App.Storage;

internal static class RegistryChecks
{
    private const string Name = "settings.json";
    private const string Rate = "flipside.frameRate";
    private const string Vibration = "input.vibration";
    private const string Language = "flipside.language";
    private const string DeadZone = "flipside.gamepadDeadZone";

    internal static void Run()
    {
        var root = Path.Combine(Path.GetTempPath(), "设置 " + Guid.NewGuid().ToString("N"));
        var data = GameStorage.InDirectory(root).UserData;
        data.Write(Name, """{"unrelated":["雪",null,true,{},{"a":1.25e-2}],"flipside.frameRate":30}"""u8);
        var one = new UserDataRegistry(data);
        var two = new UserDataRegistry(data);
        if (one.GetInt(Rate) != 30) throw new InvalidDataException("Initial rate.");
        // Both wrappers must merge into the current document, preserving unknown fields.
        one.SetString(Language, "zh-CN");
        two.SetInt(DeadZone, 20);
        one.SetBool(Vibration, false);
        two.SetInt(Rate, 120);
        var fresh = new UserDataRegistry(data);
        if (fresh.GetInt(Rate) != 120 || fresh.GetBool(Vibration) != false ||
            fresh.GetString(Language) != "zh-CN" || fresh.GetInt(DeadZone) != 20)
            throw new InvalidDataException("Updated registry.");
        byte[] saved = data.Read(Name)!;
        Console.WriteLine(Encoding.UTF8.GetString(saved));
        fresh.SetString(Language, "en");
        if (!saved.AsSpan().SequenceEqual(data.Read(Name + ".bak")))
            throw new InvalidDataException("Registry backup.");
        data.Write(Name, "{broken"u8);
        var restored = new UserDataRegistry(data);
        if (restored.GetString(Language) != "zh-CN" || restored.GetInt(Rate) != 120)
            throw new InvalidDataException("Registry recovery.");
        restored.SetInt(Rate, 60);
        Console.WriteLine(Encoding.UTF8.GetString(data.Read(Name)!));
        if (new UserDataRegistry(data).GetInt(Rate) != 60)
            throw new InvalidDataException("Recovered registry did not persist.");
    }
}
#endif
