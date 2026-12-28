// Interop.Sys entry points for System.Console.dll. The managed ConsolePal
// owns terminfo, text encoding, color policy and redirected-stream behavior.
// ABI reference: dotnet/runtime, src/native/libs/System.Native/pal_console.h.
#include "platform/dn2cpp_unix_errno.h"

#include <cerrno>
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <mutex>
#include <poll.h>
#include <sys/ioctl.h>
#include <termios.h>
#include <unistd.h>

extern "C" int32_t SystemNative_Read(intptr_t fd, void* buffer, int32_t size);

namespace
{
struct ConsolePollEvent
{
    int32_t fd;
    int16_t requested;
    int16_t returned;
};
static_assert(sizeof(ConsolePollEvent) == 8 && offsetof(ConsolePollEvent, requested) == 4
              && offsetof(ConsolePollEvent, returned) == 6, "Interop.PollEvent layout");

short poll_flags(short value, bool toNative)
{
    const short bits[] = { POLLIN, POLLPRI, POLLOUT, POLLERR, POLLHUP, POLLNVAL };
    short result = 0;
    for (unsigned i = 0; i < sizeof(bits) / sizeof(bits[0]); ++i)
    {
        const short pal = static_cast<short>(1U << i);
        if (value & (toNative ? pal : bits[i]))
            result |= toNative ? bits[i] : pal;
    }
    return result;
}

// Terminfo supplies one conversion. Check its argument shape before calling
// the variadic C API, including for formats loaded from a custom TERMINFO.
char console_conversion(const char* format)
{
    char conversion = 0;
    for (const char* p = format; *p; ++p)
    {
        if (*p != '%')
            continue;
        if (*++p == '%')
            continue;
        if (conversion)
            return 0;
        p += std::strspn(p, "-+# 0");
        p += std::strspn(p, "0123456789");
        if (*p == '.')
        {
            ++p;
            p += std::strspn(p, "0123456789");
        }
        if (!*p)
            return 0;
        conversion = *p;
    }
    return conversion ? conversion : '%'; // literal text and escaped percents
}

// The managed enum uses Linux's generic termios numbering. Use the host
// constants because even Linux architectures can have different indices.
int control_index(int32_t name)
{
    switch (name)
    {
        case 0: return VINTR;
        case 1: return VQUIT;
        case 2: return VERASE;
        case 3: return VKILL;
        case 4: return VEOF;
        case 5: return VTIME;
        case 6: return VMIN;
#ifdef VSWTC
        case 7: return VSWTC;
#endif
        case 8: return VSTART;
        case 9: return VSTOP;
        case 10: return VSUSP;
        case 11: return VEOL;
#ifdef VREPRINT
        case 12: return VREPRINT;
#endif
#ifdef VDISCARD
        case 13: return VDISCARD;
#endif
#ifdef VWERASE
        case 14: return VWERASE;
#endif
#ifdef VLNEXT
        case 15: return VLNEXT;
#endif
#ifdef VEOL2
        case 16: return VEOL2;
#endif
        default: return -1;
    }
}

struct ConsoleTerminal
{
    std::mutex mutex;
    termios initial{};
    termios current{};
    bool initialized = false;
    bool tty = false;
    bool configured = false;
    bool reading = false;
    bool child = false;
    bool signalForBreak = true;
    bool finished = false;
    int keypadFd = -1;
    char* keypad = nullptr;

    void sendKeypad() const
    {
        if (!keypad || finished)
            return;
        const char* p = keypad;
        size_t left = std::strlen(keypad);
        while (left)
        {
            const ssize_t n = ::write(keypadFd, p, left);
            if (n < 0 && errno == EINTR)
                continue;
            if (n <= 0)
                break;
            p += n;
            left -= static_cast<size_t>(n);
        }
    }

    bool apply(const termios& value, bool backgroundSafe)
    {
        // Avoid stopping a background job during cleanup or SIGCONT recovery.
        if (backgroundSafe)
        {
            const pid_t foreground = ::tcgetpgrp(STDIN_FILENO);
            if (foreground > 0 && foreground != ::getpgrp())
                return false;
        }
        if (::tcsetattr(STDIN_FILENO, TCSANOW, &value) != 0)
            return false;
        current = value;
        configured = true;
        return true;
    }

    bool configure(bool signals, uint8_t minimum, uint8_t timeout, bool forChild, bool force)
    {
        if (!tty || finished)
        {
            errno = ENOTTY;
            return false;
        }
        child = forChild;
        termios next = initial;
        if (signals)
            next.c_lflag |= ISIG;
        else
            next.c_lflag &= ~static_cast<tcflag_t>(ISIG);
        if (!forChild)
        {
            next.c_iflag &= ~static_cast<tcflag_t>(IXON | IXOFF | ICRNL | INLCR | IGNCR);
            next.c_lflag &= ~static_cast<tcflag_t>(ECHO | ICANON | IEXTEN);
        }
        next.c_cc[VMIN] = minimum;
        next.c_cc[VTIME] = timeout;
        if (!force && next.c_iflag == current.c_iflag && next.c_lflag == current.c_lflag
            && next.c_cc[VMIN] == current.c_cc[VMIN] && next.c_cc[VTIME] == current.c_cc[VTIME])
            return true;
        return apply(next, forChild || force);
    }
};

ConsoleTerminal terminal;

void restore_terminal()
{
    std::lock_guard<std::mutex> guard(terminal.mutex);
    if (terminal.finished)
        return;
    if (terminal.configured)
        terminal.apply(terminal.initial, true);
    std::free(terminal.keypad);
    terminal.keypad = nullptr;
    terminal.finished = true;
}
} // namespace

extern "C" {

int32_t SystemNative_IsATty(intptr_t fd)
{
    return ::isatty(static_cast<int>(fd));
}

int32_t SystemNative_GetWindowSize(intptr_t fd, void* output)
{
    if (!output)
    {
        errno = EFAULT;
        return -1;
    }
    // ioctl must not write through a pointer into a GC-protected page.
    uint16_t size[4] = {};
#ifdef TIOCGWINSZ
    struct winsize native;
    const int result = ::ioctl(static_cast<int>(fd), TIOCGWINSZ, &native);
    if (result == 0)
    {
        size[0] = native.ws_row;
        size[1] = native.ws_col;
        size[2] = native.ws_xpixel;
        size[3] = native.ws_ypixel;
    }
#else
    (void)fd;
    errno = ENOTSUP;
    const int result = -1;
#endif
    std::memcpy(output, size, sizeof(size));
    return result;
}

int32_t SystemNative_SNPrintF_1I(char* buffer, int32_t size, const char* format, int32_t value)
{
    if (size < 0 || !format || (!buffer && size))
        return -1;
    switch (console_conversion(format))
    {
        case '%': case 'd': case 'i': case 'c':
            return std::snprintf(buffer, static_cast<size_t>(size), format, static_cast<int>(value));
        case 'o': case 'x': case 'X': case 'u':
            return std::snprintf(buffer, static_cast<size_t>(size), format, static_cast<unsigned>(value));
        default:
            return -1;
    }
}

int32_t SystemNative_SNPrintF_1S(char* buffer, int32_t size, const char* format, const char* value)
{
    if (size < 0 || !format || !value || (!buffer && size))
        return -1;
    const char conversion = console_conversion(format);
    if (conversion != 's' && conversion != '%')
        return -1;
    return std::snprintf(buffer, static_cast<size_t>(size), format, value);
}

int32_t SystemNative_Poll(ConsolePollEvent* events, uint32_t count, int32_t timeout, uint32_t* triggered)
{
    if (!events || !triggered)
        return dn2cpp_pal_error_from_platform(EFAULT);
    if (timeout < -1)
        return dn2cpp_pal_error_from_platform(EINVAL);

    // Keep the ordinary one-descriptor Console path allocation-free.
    struct pollfd local[16];
    struct pollfd* native = local;
    if (count > sizeof(local) / sizeof(local[0]))
    {
        native = static_cast<struct pollfd*>(std::calloc(count, sizeof(struct pollfd)));
        if (!native)
            return dn2cpp_pal_error_from_platform(ENOMEM);
    }
    for (uint32_t i = 0; i < count; ++i)
    {
        native[i].fd = events[i].fd;
        native[i].events = poll_flags(events[i].requested, true);
        native[i].revents = 0;
    }
    int n;
    do { n = ::poll(native, count, timeout); } while (n < 0 && errno == EINTR);
    const int error = n < 0 ? errno : 0;
    if (n >= 0)
        for (uint32_t i = 0; i < count; ++i)
            events[i].returned = poll_flags(native[i].revents, false);
    if (native != local)
        std::free(native);
    *triggered = n < 0 ? 0 : static_cast<uint32_t>(n);
    return dn2cpp_pal_error_from_platform(error);
}

void SystemNative_GetControlCharacters(const int32_t* names, uint8_t* values, int32_t count, uint8_t* disabled)
{
#ifdef _POSIX_VDISABLE
    *disabled = static_cast<uint8_t>(_POSIX_VDISABLE);
#else
    *disabled = 0;
#endif
    if (count <= 0)
        return;
    std::memset(values, *disabled, static_cast<size_t>(count));
    termios settings;
    if (::tcgetattr(STDIN_FILENO, &settings) != 0)
        return;
    for (int32_t i = 0; i < count; ++i)
    {
        const int index = control_index(names[i]);
        if (index >= 0 && index < NCCS)
            values[i] = settings.c_cc[index];
    }
}

// Called by InitializeTerminalAndSignalHandling and by the signal worker
// after SIGCONT. Neither hook is async-signal-safe.
void dn2cpp_console_initialize_terminal()
{
    std::lock_guard<std::mutex> guard(terminal.mutex);
    if (terminal.initialized)
        return;
    terminal.initialized = true;
    terminal.tty = ::tcgetattr(STDIN_FILENO, &terminal.initial) == 0;
    if (terminal.tty)
    {
        terminal.current = terminal.initial;
        terminal.signalForBreak = (terminal.initial.c_lflag & ISIG) != 0;
    }
    std::atexit(restore_terminal);
}

void dn2cpp_console_reinitialize_terminal()
{
    std::lock_guard<std::mutex> guard(terminal.mutex);
    if (terminal.finished || terminal.child)
        return;
    if (terminal.tty)
        terminal.apply(terminal.current, true);
    terminal.sendKeypad();
}

void SystemNative_UninitializeTerminal()
{
    restore_terminal();
}

void SystemNative_SetKeypadXmit(intptr_t fd, const char* text)
{
    std::lock_guard<std::mutex> guard(terminal.mutex);
    if (!text || terminal.finished)
        return;
    const size_t size = std::strlen(text) + 1;
    char* copy = static_cast<char*>(std::malloc(size));
    if (!copy)
        return;
    std::memcpy(copy, text, size);
    std::free(terminal.keypad);
    terminal.keypad = copy;
    terminal.keypadFd = static_cast<int>(fd);
    terminal.sendKeypad();
}

int32_t SystemNative_GetSignalForBreak()
{
    std::lock_guard<std::mutex> guard(terminal.mutex);
    return terminal.signalForBreak ? 1 : 0;
}

int32_t SystemNative_SetSignalForBreak(int32_t enable)
{
    std::lock_guard<std::mutex> guard(terminal.mutex);
    if (!terminal.configure(enable != 0, 1, 0, false, false))
        return 0;
    terminal.signalForBreak = enable != 0;
    return 1;
}

void SystemNative_InitializeConsoleBeforeRead(uint8_t minimum, uint8_t timeout)
{
    std::lock_guard<std::mutex> guard(terminal.mutex);
    terminal.reading = true;
    terminal.configure(terminal.signalForBreak, minimum, timeout, false, false);
}

void SystemNative_UninitializeConsoleAfterRead()
{
    // Match ConsolePal's persistent input mode between successive keystrokes.
    std::lock_guard<std::mutex> guard(terminal.mutex);
    terminal.reading = false;
}

void SystemNative_ConfigureTerminalForChildProcess(int32_t enable)
{
    std::lock_guard<std::mutex> guard(terminal.mutex);
    if (terminal.reading || terminal.finished)
        return;
    if (terminal.configured)
        terminal.configure(terminal.signalForBreak, 1, 0, enable != 0, enable == 0);
    if (!enable)
        terminal.sendKeypad();
}

int32_t SystemNative_StdinReady()
{
    SystemNative_InitializeConsoleBeforeRead(1, 0);
    struct pollfd input = { STDIN_FILENO, POLLIN, 0 };
    const int ready = ::poll(&input, 1, 0);
    SystemNative_UninitializeConsoleAfterRead();
    return ready > 0 ? 1 : 0;
}

int32_t SystemNative_ReadStdin(void* buffer, int32_t size)
{
    if (size < 0)
    {
        errno = EINVAL;
        return -1;
    }
    return SystemNative_Read(STDIN_FILENO, buffer, size);
}

} // extern "C"
