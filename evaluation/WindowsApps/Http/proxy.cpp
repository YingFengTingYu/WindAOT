// Use the production filter factory and WinHttpOpen access selector.
// No HTTP request, proxy discovery or network connection is needed.
#ifdef TEST_WINDOWS_WEB_HTTP
#include "../../../src/WindAOT/templates/windows/WindowsWebHttp.cpp"
#else
#include "../../../src/WindAOT/templates/windows/WindowsHttp.cpp"
#endif

extern "C" __declspec(dllexport) int32_t proxy_enabled(int32_t options)
{
#ifdef TEST_WINDOWS_WEB_HTTP
    try
    {
        Apartment apartment;
        auto filter = createFilter(HttpVersion_Http11, options);
        ComPtr<IHttpBaseProtocolFilter> settings;
        check(filter.As(&settings), "Reading filter settings");
        boolean enabled = false;
        check(settings->get_UseProxy(&enabled), "Reading UseProxy");
        return enabled ? 1 : 0;
    }
    catch (const Failure& error) { return error.hr; }
    catch (...) { return E_FAIL; }
#else
    DWORD access = proxyAccess(options);
    if (access == WINHTTP_ACCESS_TYPE_NO_PROXY) return 0;
    if (access == WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY) return 1;
    return E_INVALIDARG;
#endif
}
