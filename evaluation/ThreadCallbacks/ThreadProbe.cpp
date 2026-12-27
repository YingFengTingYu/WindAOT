#include <thread>

using Probe = int (__cdecl *)();

extern "C" __declspec(dllexport) int __cdecl thread_probe(Probe probe, int separate)
{
    if (!separate)
        return probe();

    int result = -1;
    std::thread worker([&]() { result = probe(); });
    worker.join();
    return result;
}
