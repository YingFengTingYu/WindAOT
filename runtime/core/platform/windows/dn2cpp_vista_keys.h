#pragma once

// Private to dn2cpp_desktop_crypto.cpp. On Vista a key imported by CNG
// needs caller-owned storage until BCryptDestroyKey succeeds. Preserve
// the real CNG handle for all other operations, including direct imports.
namespace
{
struct KeyStorage
{
    intptr_t handle;
    BYTE* data;
    int32_t size;
    KeyStorage* next;

    ~KeyStorage()
    {
        if (data) ::SecureZeroMemory(data, size);
        delete[] data;
    }
};

std::mutex keyLock;
KeyStorage* keys = nullptr;

void remember_key(KeyStorage* key)
{
    std::lock_guard<std::mutex> guard(keyLock);
    key->next = keys;
    keys = key;
}

KeyStorage* detach_key(intptr_t handle)
{
    std::lock_guard<std::mutex> guard(keyLock);
    for (KeyStorage** link = &keys; *link; link = &(*link)->next)
    {
        KeyStorage* key = *link;
        if (key->handle != handle) continue;
        *link = key->next;
        return key;
    }
    return nullptr;
}
}

extern "C" uint32_t WINAPI dn2cpp_win_BCryptImportKey(intptr_t handle, intptr_t wrapping, void* type,
    void* out, intptr_t object, int32_t size, void* input, int32_t length, int32_t flags)
{
    DN2CPP_LOCAL_STATIC(auto, call, reinterpret_cast<decltype(&dn2cpp_win_BCryptImportKey)>(bcrypt_entry("BCryptImportKey")));
    if (!call)
    {
#ifdef DN2CPP_WIN32_XP
        return import_aes(handle, wrapping, type, out, object, size, input, length, flags);
#else
        return unsupported;
#endif
    }
    uint32_t status = call(handle, wrapping, type, out, object, size, input, length, flags);
    if (status != invalid || object || size || !handle || !out || !type || !input || length <= 0)
        return status;

    wchar_t property[] = L"ObjectLength";
    int32_t bytes = 0, written = 0;
    if (dn2cpp_win_BCryptGetProperty(handle, property, &bytes, sizeof(bytes), &written, 0) ||
        written != sizeof(bytes) || bytes <= 0) return status;

    // Allocate both the record and its buffer before acquiring the key.
    auto key = new (std::nothrow) KeyStorage{};
    if (!key) return noMemory;
    key->size = bytes;
    key->data = new (std::nothrow) BYTE[bytes];
    if (!key->data) { delete key; return noMemory; }
    status = call(handle, wrapping, type, &key->handle, reinterpret_cast<intptr_t>(key->data),
                  bytes, input, length, flags);
    if (status) { delete key; return status; }
    remember_key(key);
    std::memcpy(out, &key->handle, sizeof(key->handle));
    return 0;
}

extern "C" uint32_t WINAPI dn2cpp_win_BCryptDestroyKey(intptr_t handle)
{
    DN2CPP_LOCAL_STATIC(auto, call, reinterpret_cast<decltype(&dn2cpp_win_BCryptDestroyKey)>(bcrypt_entry("BCryptDestroyKey")));
    if (!call)
    {
#ifdef DN2CPP_WIN32_XP
        return destroy_aes(handle);
#else
        return unsupported;
#endif
    }
    // A successful destroy permits immediate handle reuse on another thread.
    // Detach first and never call a provider while holding the registry lock.
    auto key = detach_key(handle);
    uint32_t status = call(handle);
    if (key && status) remember_key(key);
    else delete key;
    return status;
}
