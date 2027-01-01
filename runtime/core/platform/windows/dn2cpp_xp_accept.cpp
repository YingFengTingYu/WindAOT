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
// each pending BCL pipe or socket accept its own issuer. It does no other I/O
// and stays alive until the real IOCP callback retires the request.
struct Accept
{
    HANDLE file;
    std::condition_variable changed;
    BOOL result = FALSE;
    DWORD error = 0;
    DWORD cancellation = ERROR_NOT_FOUND;
    bool issued = false, cancel = false, attempted = false, done = false;
};
std::mutex gate;
std::map<OVERLAPPED*, std::shared_ptr<Accept>> accepts;

void issue(std::shared_ptr<Accept> job, OVERLAPPED* operation, dn2cpp_xp::StartAccept start, void* parameters)
{
    std::unique_lock<std::mutex> lock(gate);
    job->result = start(parameters);
    job->error = ::GetLastError();
    job->issued = true;
    job->changed.notify_all();
    if (job->result || job->error != ERROR_IO_PENDING)
    {
        accepts.erase(operation);
        return;
    }
    job->changed.wait(lock, [&] { return job->done || job->cancel; });
    if (job->done) return;
    job->cancellation = ::CancelIo(job->file) ? ERROR_SUCCESS : ::GetLastError();
    job->attempted = true;
    job->changed.notify_all();
    job->changed.wait(lock, [&] { return job->done; });
}
}

void dn2cpp_xp::complete_accept(OVERLAPPED* operation)
{
    std::lock_guard<std::mutex> lock(gate);
    auto found = accepts.find(operation);
    if (found == accepts.end()) return;
    found->second->done = true;
    found->second->changed.notify_all();
    accepts.erase(found);
}

BOOL dn2cpp_xp::cancel_accept(HANDLE file, OVERLAPPED* operation)
{
    DWORD error = ERROR_CALL_NOT_IMPLEMENTED;
    {
        std::unique_lock<std::mutex> lock(gate);
        auto found = accepts.find(operation);
        if (found != accepts.end() && found->second->file == file)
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

BOOL dn2cpp_xp::issue_accept(HANDLE file, OVERLAPPED* operation, StartAccept start, void* parameters)
{
    BOOL result = FALSE;
    DWORD error = ERROR_NO_SYSTEM_RESOURCES;
    try
    {
        auto job = std::make_shared<Accept>();
        job->file = file;
        std::unique_lock<std::mutex> lock(gate);
        if (!accepts.emplace(operation, job).second) error = ERROR_INVALID_PARAMETER;
        else
        {
            // The caller retains parameters until start returns and the
            // issuer publishes both the return value and last error.
            try { std::thread(issue, job, operation, start, parameters).detach(); }
            catch (...) { accepts.erase(operation); throw; }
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
    static auto cancel = dn2cpp_xp::kernel<FARPROC>("CancelIoEx");
    if (cancel || !operation) return ::ConnectNamedPipe(pipe, operation);
    struct Args { HANDLE pipe; OVERLAPPED* operation; } args{pipe, operation};
    return dn2cpp_xp::issue_accept(pipe, operation, [](void* arg) -> BOOL {
        auto p = static_cast<Args*>(arg);
        return ::ConnectNamedPipe(p->pipe, p->operation);
    }, &args);
}
#endif
