using Flipside.Game;
TrackContent.LoadInstalled();
switch (args.Length > 0 ? args[0] : "physics")
{
#if FLIPSIDE_EXTENDED
    case "editor" when args.Length == 2:
        MenuFrames.Editor(args[1]);
        break;
    case "registry":
        RegistryChecks.Run();
        break;
    case "opening":
        OpeningChecks.Run();
        break;
    case "audio-priority":
        AudioPriorityChecks.Run();
        break;
    case "gamepad":
        GamepadChecks.Run();
        break;
    case "frame-rate":
        FrameRateChecks.Run();
        break;
    case "pressure":
        PressureChecks.Run();
        break;
#endif
    case "menus" when args.Length == 2:
        MenuFrames.Run(args[1]);
        break;
#if FLIPSIDE_LAYOUT_ACTIONS
    case "layout-actions":
        LayoutActions.Run();
        break;
#endif
    case "layout":
        LayoutChecks.Run();
        break;
    case "languages":
        LanguageChecks.Run();
        break;
    case "scores":
        ScoresChecks.Run();
        break;
    case "player" when args.Length == 2:
        PlayerChecks.Run([args[1]]);
        break;
    case "tracks":
        TrackChecks.Run([]);
        break;
    case "replay":
        ReplayChecks.Run();
        break;
    case "finish":
        FinishChecks.Run(false, 1, null);
        FinishChecks.Run(true, 1, null);
        break;
    case "physics":
        AiChecks.Run();
        MotionChecks.Run();
        NumericsChecks.Run();
        ToiChecks.Run();
        break;
    default:
        return 2;
}
return 0;
