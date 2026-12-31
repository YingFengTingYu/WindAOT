// The .NET Apple PAL's NwConnectionStart installs a state handler on a
// per-connection dispatch queue. NwConnectionCancel only *requests* a close.
// A synchronous disposer can otherwise see an empty scheduler before the
// corresponding ConnectionCancelled callback has entered managed code.
//
// Account for that one outstanding notification, never the connection's
// lifetime. Connection handles and the opaque context cookies come from the
// original PAL call. Ownership and GCHandle lifetime remain with CoreLib.
namespace dn2cpp_apple_network
{
using Status = void (*)(intptr_t, int32_t, intptr_t, intptr_t, void*);
constexpr int32_t connectionCancelled = 103; // PAL_NwStatusUpdates_ConnectionCancelled

struct Connection
{
    intptr_t handle;
    intptr_t context;
    bool closing;
};

struct Registry
{
    std::mutex mutex;
    std::vector<Connection> connections;
    Status callback = nullptr;

    // Caller holds mutex. A stale handle alone cannot retire a new context.
    bool remove(intptr_t context, intptr_t handle = 0)
    {
        for (auto it = connections.begin(); it != connections.end(); ++it)
            if (it->context == context && (!handle || it->handle == handle))
            {
                bool pending = it->closing;
                connections.erase(it);
                return pending;
            }
        return false;
    }
};

Registry& registry()
{
    static Registry& state = dn2cpp_never_destroyed<Registry>();
    return state;
}

void status(intptr_t context, int32_t update, intptr_t data1, intptr_t data2, void* error)
{
    struct Completion
    {
        bool pending = false;
        ~Completion() { if (pending) dn2cpp_native_task_leave(); }
    } completion;

    auto& state = registry();
    Status callback;
    {
        std::lock_guard<std::mutex> lock(state.mutex);
        callback = state.callback;
        if (update == connectionCancelled)
            completion.pending = state.remove(context);
    }
    // Never enter a callback with the registry locked. It can complete the
    // close task, release the cookie and start a new operation immediately.
    callback(context, update, data1, data2, error);
}
}

int32_t dn2cpp_apple_nw_init(int32_t (*initialize)(void*, void*, void*), void* status, void* write, void* challenge)
{
    auto& state = dn2cpp_apple_network::registry();
    {
        std::lock_guard<std::mutex> lock(state.mutex);
        state.callback = reinterpret_cast<dn2cpp_apple_network::Status>(status);
    }
    return initialize(reinterpret_cast<void*>(&dn2cpp_apple_network::status), write, challenge);
}

int32_t dn2cpp_apple_nw_start(int32_t (*start)(intptr_t, intptr_t), intptr_t connection, intptr_t context)
{
    // The state callback may run before start returns. Only a successful
    // start can subsequently deliver a cancellation notification.
    auto& state = dn2cpp_apple_network::registry();
    bool registered = false;
    {
        std::lock_guard<std::mutex> lock(state.mutex);
        if (state.callback && connection && context)
        {
            state.connections.push_back({connection, context, false});
            registered = true;
        }
    }
    int32_t result = start(connection, context);
    if (result != 0 && registered)
    {
        bool pending = false;
        {
            std::lock_guard<std::mutex> lock(state.mutex);
            pending = state.remove(context, connection);
        }
        if (pending) dn2cpp_native_task_leave();
    }
    return result;
}

void dn2cpp_apple_nw_cancel(void (*cancel)(intptr_t), intptr_t connection)
{
    auto& state = dn2cpp_apple_network::registry();
    {
        std::lock_guard<std::mutex> lock(state.mutex);
        for (auto& entry : state.connections)
            if (entry.handle == connection && !entry.closing)
            {
                entry.closing = true;
                dn2cpp_native_task_join();
                break;
            }
    }
    cancel(connection);
}
