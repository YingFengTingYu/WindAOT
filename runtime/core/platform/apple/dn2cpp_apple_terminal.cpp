// System.Native installs an atexit handler when it initializes the terminal.
// A generated process uses _Exit to avoid racing detached GC workers, so it
// must explicitly restore termios if this image can initialize the console.
#ifdef DN2CPP_APPLE_TERMINAL
extern "C" void SystemNative_UninitializeTerminal();
#endif

void dn2cpp_apple_shutdown_process()
{
#ifdef DN2CPP_APPLE_TERMINAL
    SystemNative_UninitializeTerminal();
#endif
}
