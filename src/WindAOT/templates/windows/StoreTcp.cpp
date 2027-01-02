// Outbound TCP for Store 8.x. StreamSocket is always plain here. A caller
// layering SslStream over NetworkStream owns the protocol and certificates.
#include "dn2cpp_wait_condition.h"
#include <windows.h>
#include <roapi.h>
#include <robuffer.h>
#include <windows.networking.sockets.h>
#include <windows.storage.streams.h>
#include <wrl.h>
#include <wrl/wrappers/corewrappers.h>
#include <memory>

namespace {
using namespace Microsoft::WRL;
using namespace Microsoft::WRL::Wrappers;
using namespace ABI::Windows::Foundation;
using namespace ABI::Windows::Networking;
using namespace ABI::Windows::Networking::Sockets;
using namespace ABI::Windows::Storage::Streams;
using ::Windows::Storage::Streams::IBufferByteAccess;
typedef IAsyncOperationWithProgress<IBuffer*, UINT32> Receive;
typedef IAsyncOperationWithProgress<UINT32, UINT32> Transmit;
typedef IAsyncOperationWithProgressCompletedHandler<IBuffer*, UINT32> Received;
typedef IAsyncOperationWithProgressCompletedHandler<UINT32, UINT32> Transmitted;

void check(HRESULT hr)
{
    if (FAILED(hr)) throw hr;
}

struct Apartment
{
    HRESULT hr;
    Apartment() : hr(RoInitialize(RO_INIT_MULTITHREADED)) {}
    ~Apartment() { if (SUCCEEDED(hr)) RoUninitialize(); }
};

template<class F> int32_t invoke(F action)
{
    try
    {
        Apartment apartment;
        if (apartment.hr != RPC_E_CHANGED_MODE) check(apartment.hr);
        action();
        return 0;
    }
    catch (HRESULT hr)
    {
        if (hr == E_ACCESSDENIED) return 10013; // WSAEACCES
        if (hr == E_INVALIDARG) return 10022; // WSAEINVAL
        if (hr == E_OUTOFMEMORY) return 10055; // WSAENOBUFS
        if (hr == E_ABORT || hr == RO_E_CLOSED || hr == HRESULT_FROM_WIN32(ERROR_CANCELLED))
            return ERROR_OPERATION_ABORTED;
        if (HRESULT_FACILITY(hr) == FACILITY_WIN32 && HRESULT_CODE(hr)) return HRESULT_CODE(hr);
        return hr;
    }
    catch (const std::bad_alloc&) { return 10055; }
    catch (...) { return E_FAIL; }
}

template<class T> ComPtr<T> factory(const wchar_t* name)
{
    ComPtr<T> result;
    check(RoGetActivationFactory(HStringReference(name).Get(), IID_PPV_ARGS(&result)));
    return result;
}

BYTE* bytes(IBuffer* buffer)
{
    ComPtr<IBufferByteAccess> access;
    check(buffer->QueryInterface(IID_PPV_ARGS(&access)));
    BYTE* data = nullptr;
    check(access->Buffer(&data));
    if (!data) throw E_UNEXPECTED;
    return data;
}

// A late completion only owns a wait signal. It cannot access the managed
// buffer, the connection, or the next operation using this direction.
struct Signal
{
    std::mutex mutex;
    Dn2CppCondition changed;
    bool done = false;
    bool cancelled = false;
};

template<class Handler, class Op>
struct Completion : RuntimeClass<RuntimeClassFlags<ClassicCom>, Handler, FtmBase>
{
    std::shared_ptr<Signal> signal;
    HRESULT STDMETHODCALLTYPE Invoke(Op*, AsyncStatus) override
    {
        std::lock_guard<std::mutex> lock(signal->mutex);
        signal->done = true;
        signal->changed.notify_all();
        return S_OK;
    }
};

struct Operation
{
    std::shared_ptr<Signal> signal = std::make_shared<Signal>();
    ComPtr<IAsyncInfo> active;

    void cancel()
    {
        ComPtr<IAsyncInfo> pending;
        {
            std::lock_guard<std::mutex> lock(signal->mutex);
            signal->cancelled = true;
            pending.Swap(active);
            signal->changed.notify_all();
        }
        if (pending) pending->Cancel(); // May dispatch completion inline.
    }

    void checkActive()
    {
        std::lock_guard<std::mutex> lock(signal->mutex);
        if (signal->cancelled) throw E_ABORT;
    }

    template<class Handler, class Op> void wait(const ComPtr<Op>& op)
    {
        auto callback = Make<Completion<Handler, Op>>();
        if (!callback) throw std::bad_alloc();
        callback->signal = signal;
        ComPtr<IAsyncInfo> info;
        check(op.As(&info));
        {
            std::unique_lock<std::mutex> lock(signal->mutex);
            if (signal->cancelled)
            {
                lock.unlock();
                info->Cancel();
                throw E_ABORT;
            }
            active = info;
            signal->done = false;
        }
        check(op->put_Completed(callback.Get()));
        std::unique_lock<std::mutex> lock(signal->mutex);
        signal->changed.wait(lock, [&] { return signal->done || signal->cancelled; });
        active.Reset();
        if (signal->cancelled) throw E_ABORT;
    }
};

struct Connection
{
    std::mutex mutex;
    bool closed = false;
    ComPtr<IStreamSocket> socket;
    std::shared_ptr<Operation> operations[2]; // read, write/connect

    ComPtr<IStreamSocket> connected()
    {
        std::lock_guard<std::mutex> lock(mutex);
        if (closed) throw E_ABORT;
        if (!socket) throw HRESULT_FROM_WIN32(10057); // WSAENOTCONN
        return socket;
    }

    void close()
    {
        ComPtr<IStreamSocket> current;
        std::shared_ptr<Operation> pending[2];
        {
            std::lock_guard<std::mutex> lock(mutex);
            if (closed) return;
            closed = true;
            current.Swap(socket);
            pending[0] = operations[0];
            pending[1] = operations[1];
        }
        for (auto& op : pending) if (op) op->cancel();
        ComPtr<IClosable> closable;
        if (current && SUCCEEDED(current.As(&closable))) closable->Close();
    }
};
} // namespace

extern "C" void* windaot_tcp_create()
{
    try { return new Connection(); }
    catch (...) { return nullptr; }
}

extern "C" void windaot_tcp_close(Connection* connection)
{
    Apartment apartment;
    connection->close();
}

extern "C" void windaot_tcp_free(Connection* connection)
{
    Apartment apartment;
    connection->close();
    delete connection;
}

// The SafeHandle lease extends through unregister and end. Only the owner
// can remove its slot. Closing and cancellation take a separate reference.
extern "C" int32_t windaot_tcp_begin(Connection* connection, int32_t direction)
{
    return invoke([&] {
        std::lock_guard<std::mutex> lock(connection->mutex);
        if (connection->closed) throw E_ABORT;
        if (connection->operations[direction]) throw HRESULT_FROM_WIN32(10036); // WSAEINPROGRESS
        connection->operations[direction] = std::make_shared<Operation>();
    });
}

extern "C" void windaot_tcp_cancel(Connection* connection, int32_t direction)
{
    Apartment apartment;
    std::shared_ptr<Operation> op;
    {
        std::lock_guard<std::mutex> lock(connection->mutex);
        op = connection->operations[direction];
    }
    if (op) op->cancel();
}

extern "C" void windaot_tcp_end(Connection* connection, int32_t direction)
{
    Apartment apartment;
    std::shared_ptr<Operation> op;
    std::lock_guard<std::mutex> lock(connection->mutex);
    op.swap(connection->operations[direction]);
}

extern "C" int32_t windaot_tcp_connect(Connection* connection, const wchar_t* address, const wchar_t* port)
{
    return invoke([&] {
        auto& op = *connection->operations[1];
        op.checkActive();
        ComPtr<IInspectable> instance;
        check(RoActivateInstance(HStringReference(L"Windows.Networking.Sockets.StreamSocket").Get(), &instance));
        ComPtr<IStreamSocket> socket;
        check(instance.As(&socket));
        ComPtr<IHostName> remote;
        check(factory<IHostNameFactory>(L"Windows.Networking.HostName")->CreateHostName(
            HStringReference(address).Get(), &remote));
        ComPtr<IAsyncAction> connecting;
        check(socket->ConnectWithProtectionLevelAsync(remote.Get(), HStringReference(port).Get(),
            SocketProtectionLevel_PlainSocket, &connecting));
        op.wait<IAsyncActionCompletedHandler>(connecting);
        check(connecting->GetResults());
        std::lock_guard<std::mutex> lock(connection->mutex);
        if (connection->closed) throw E_ABORT;
        if (connection->socket) throw HRESULT_FROM_WIN32(10056); // WSAEISCONN
        connection->socket = socket;
    });
}

extern "C" int32_t windaot_tcp_read(Connection* connection, BYTE* data, int32_t length, int32_t* count)
{
    return invoke([&] {
        auto& op = *connection->operations[0];
        op.checkActive();
        auto socket = connection->connected();
        ComPtr<IInputStream> input;
        check(socket->get_InputStream(&input));
        ComPtr<IBuffer> buffer, result;
        check(factory<IBufferFactory>(L"Windows.Storage.Streams.Buffer")->Create(length, &buffer));
        ComPtr<Receive> read;
        check(input->ReadAsync(buffer.Get(), length, InputStreamOptions_Partial, &read));
        op.wait<Received>(read);
        check(read->GetResults(&result));
        UINT32 n;
        check(result->get_Length(&n));
        if (n > static_cast<UINT32>(length)) throw E_UNEXPECTED;
        if (n) memcpy(data, bytes(result.Get()), n);
        *count = static_cast<int32_t>(n);
    });
}

extern "C" int32_t windaot_tcp_write(Connection* connection, const BYTE* data, int32_t length, int32_t* count)
{
    return invoke([&] {
        auto& op = *connection->operations[1];
        op.checkActive();
        auto socket = connection->connected();
        ComPtr<IOutputStream> output;
        check(socket->get_OutputStream(&output));
        ComPtr<IBuffer> buffer;
        check(factory<IBufferFactory>(L"Windows.Storage.Streams.Buffer")->Create(length, &buffer));
        memcpy(bytes(buffer.Get()), data, length);
        check(buffer->put_Length(length));
        ComPtr<Transmit> write;
        check(output->WriteAsync(buffer.Get(), &write));
        op.wait<Transmitted>(write);
        UINT32 n;
        check(write->GetResults(&n));
        if (!n || n > static_cast<UINT32>(length)) throw E_UNEXPECTED;
        *count = static_cast<int32_t>(n);
    });
}
