// ObjectiveCMarshal requires native (never managed) collector callbacks.
#include <cstdint>
#include <cstdlib>

namespace {
bool collecting;
void begin_end() { collecting = !collecting; }

int referenced(void* context)
{
    if (!collecting) std::abort();
    auto* words = static_cast<intptr_t*>(context);
    if (words[0] == -2) return 1;
    if (words[0] == 0) return 0;
    --words[0];
    ++words[1];
    return 1;
}

void queued(void* context)
{
    auto* words = static_cast<intptr_t*>(context);
    if (words[0] == -2 && (words[1] == 1 || words[1] == 2)) return;
    if (words[0] != 0 || words[1] != 3) std::abort();
    words[0] = -1;
}

intptr_t send(intptr_t receiver, intptr_t selector) { return receiver + selector + 42; }
void propagate(intptr_t context) { throw context; }
}

extern "C" void* tracker_callback(int index)
{
    static void* callbacks[] = {
        (void*)&begin_end, (void*)&referenced, (void*)&queued, (void*)&send, (void*)&propagate
    };
    return callbacks[index];
}

extern "C" intptr_t tracker_invoke(void (*entry)())
{
    try { entry(); }
    catch (intptr_t value) { return value; }
    return 0;
}
