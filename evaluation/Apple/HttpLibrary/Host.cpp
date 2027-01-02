// Run with evaluation/ApplePal/check_curl.cjs --http2. Link only the exported .a and .rsp.
#include <cstdint>
#include <cstring>

extern "C" int32_t VerifyLoopbackHttp2(int32_t port, int32_t useIp);

int main(int argc, char** argv)
{
    if (argc != 4 || std::strcmp(argv[1], "--verify-h2") != 0) return 1;
    bool useIp = std::strcmp(argv[2], "127.0.0.1") == 0;
    if (!useIp && std::strcmp(argv[2], "localhost") != 0) return 1;
    int32_t port = 0;
    for (const char* p = argv[3]; *p; ++p)
    {
        if (*p < '0' || *p > '9') return 1;
        port = port * 10 + (*p - '0');
        if (port > 65535) return 1;
    }
    return port ? VerifyLoopbackHttp2(port, useIp) : 1;
}
