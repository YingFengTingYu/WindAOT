#include "dn2cpp_xp.h"

#ifdef DN2CPP_WIN32_XP
#include <condition_variable>
#include <map>
#include <memory>
#include <mutex>
#include <thread>

namespace
{
// XP CancelIo is scoped to the issuing thread, not the OVERLAPPED. Give
// each pending BCL pipe or socket request its own issuer. It does no other I/O
// and stays alive until IOCP or GetOverlappedResult retires the request.
struct PendingIo
{
    HANDLE file;
    std::condition_variable changed;
    BOOL result = FALSE;
    DWORD error = 0;
    DWORD cancellation = ERROR_NOT_FOUND;
    bool issued = false, cancel = false, attempted = false, done = false;
};
std::mutex gate;
std::map<OVERLAPPED*, std::shared_ptr<PendingIo>> requests;

void issue(std::shared_ptr<PendingIo> job, OVERLAPPED* operation, dn2cpp_xp::StartIo start, void* parameters)
{
    std::unique_lock<std::mutex> lock(gate);
    job->result = start(parameters);
    job->error = ::GetLastError();
    job->issued = true;
    if (job->result || job->error != ERROR_IO_PENDING)
    {
        // Cancellation can start as soon as the request is in the map.
        // For an immediate result it must not wait for a future callback.
        job->done = true;
        requests.erase(operation);
        job->changed.notify_all();
        return;
    }
    job->changed.notify_all();
    job->changed.wait(lock, [&] { return job->done || job->cancel; });
    if (job->done) return;
    job->cancellation = ::CancelIo(job->file) ? ERROR_SUCCESS : ::GetLastError();
    job->attempted = true;
    job->changed.notify_all();
    job->changed.wait(lock, [&] { return job->done; });
}
}

void dn2cpp_xp::complete_io(OVERLAPPED* operation)
{
    std::lock_guard<std::mutex> lock(gate);
    auto found = requests.find(operation);
    if (found == requests.end()) return;
    found->second->done = true;
    found->second->changed.notify_all();
    requests.erase(found);
}

BOOL dn2cpp_xp::cancel_io(HANDLE file, OVERLAPPED* operation)
{
    DWORD error = ERROR_CALL_NOT_IMPLEMENTED;
    {
        std::unique_lock<std::mutex> lock(gate);
        auto found = requests.find(operation);
        if (found != requests.end() && found->second->file == file)
        {
            auto job = found->second;
            job->cancel = true;
            job->changed.notify_all();
            job->changed.wait(lock, [&] { return job->attempted || job->done; });
            error = job->cancellation;
        }
    }
    // Never cancel unrelated file, socket or pipe operations.
    ::SetLastError(error);
    return error == ERROR_SUCCESS;
}

BOOL dn2cpp_xp::issue_io(HANDLE file, OVERLAPPED* operation, StartIo start, void* parameters)
{
    BOOL result = FALSE;
    DWORD error = ERROR_NO_SYSTEM_RESOURCES;
    try
    {
        auto job = std::make_shared<PendingIo>();
        job->file = file;
        std::unique_lock<std::mutex> lock(gate);
        if (!requests.emplace(operation, job).second) error = ERROR_INVALID_PARAMETER;
        else
        {
            // The caller retains parameters until start returns and the
            // issuer publishes both the return value and last error.
            try { std::thread(issue, job, operation, start, parameters).detach(); }
            catch (...) { requests.erase(operation); throw; }
            job->changed.wait(lock, [&] { return job->issued; });
            result = job->result;
            error = job->error;
        }
    }
    catch (const std::bad_alloc&) { error = ERROR_NOT_ENOUGH_MEMORY; }
    catch (const std::system_error&) { error = ERROR_NO_SYSTEM_RESOURCES; }
    ::SetLastError(error);
    return result;
}

extern "C" int32_t WINAPI dn2cpp_win_ConnectNamedPipe(intptr_t file, void* overlapped)
{
    HANDLE pipe = reinterpret_cast<HANDLE>(file);
    auto operation = static_cast<OVERLAPPED*>(overlapped);
    DN2CPP_LOCAL_STATIC(auto, cancel, dn2cpp_xp::kernel<FARPROC>("CancelIoEx"));
    if (cancel || !operation) return ::ConnectNamedPipe(pipe, operation);
    return dn2cpp_xp::issue_io(pipe, operation, [=] { return ::ConnectNamedPipe(pipe, operation); });
}

namespace
{
template<bool write>
BOOL transfer(intptr_t file, void* buffer, int32_t size, intptr_t count, void* overlapped)
{
    HANDLE handle = reinterpret_cast<HANDLE>(file);
    auto operation = static_cast<OVERLAPPED*>(overlapped);
    auto transferred = reinterpret_cast<LPDWORD>(count);
    auto start = [=] {
        return write ? ::WriteFile(handle, buffer, size, transferred, operation)
                     : ::ReadFile(handle, buffer, size, transferred, operation);
    };
    // Process multiplexing and RandomAccess mark the low bit of hEvent
    // to suppress IOCP. They observe terminal status via GetOverlappedResult,
    // including when a line iterator is disposed on a different thread.
    // An ordinary event does not guarantee either retirement path.
    DN2CPP_LOCAL_STATIC(auto, cancel, dn2cpp_xp::kernel<FARPROC>("CancelIoEx"));
    if (cancel || !operation || (operation->hEvent && !(reinterpret_cast<uintptr_t>(operation->hEvent) & 1))
        || ::GetFileType(handle) != FILE_TYPE_PIPE)
        return start();
    return dn2cpp_xp::issue_io(handle, operation, start);
}
}

extern "C" int32_t WINAPI dn2cpp_win_GetOverlappedResult(intptr_t file, void* overlapped,
    void* count, int32_t wait)
{
    auto operation = static_cast<OVERLAPPED*>(overlapped);
    BOOL result = ::GetOverlappedResult(reinterpret_cast<HANDLE>(file), operation,
        static_cast<LPDWORD>(count), wait);
    DWORD error = ::GetLastError();
    if (operation && (reinterpret_cast<uintptr_t>(operation->hEvent) & 1)
        && (result || (error != ERROR_IO_INCOMPLETE && HasOverlappedIoCompleted(operation))))
        dn2cpp_xp::complete_io(operation);
    ::SetLastError(error);
    return result;
}

extern "C" int32_t WINAPI dn2cpp_win_ReadFile(intptr_t file, void* buffer, int32_t size,
    intptr_t count, void* overlapped)
{
    return transfer<false>(file, buffer, size, count, overlapped);
}

extern "C" int32_t WINAPI dn2cpp_win_WriteFile(intptr_t file, void* buffer, int32_t size,
    intptr_t count, void* overlapped)
{
    return transfer<true>(file, buffer, size, count, overlapped);
}
#endif
