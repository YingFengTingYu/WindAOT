// Native control for LegacyCipher. Only run on Vista and later.
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <bcrypt.h>
#include <cstdio>
#include <vector>

int main()
{
    BCRYPT_ALG_HANDLE provider = nullptr;
    if (BCryptOpenAlgorithmProvider(&provider, BCRYPT_AES_ALGORITHM, nullptr, 0)) return 1;
    wchar_t mode[] = BCRYPT_CHAIN_MODE_CBC;
    if (BCryptSetProperty(provider, BCRYPT_CHAINING_MODE, reinterpret_cast<PUCHAR>(mode), sizeof(mode), 0))
        return 2;
    DWORD bytes = 0, written = 0;
    if (BCryptGetProperty(provider, BCRYPT_OBJECT_LENGTH, reinterpret_cast<PUCHAR>(&bytes),
                          sizeof(bytes), &written, 0) || written != sizeof(bytes) || !bytes) return 3;

    // Public sample data. Compare both forms using the same provider and blob.
    struct Blob { BCRYPT_KEY_DATA_BLOB_HEADER header; BYTE sample[16]; };
    Blob blob = {{BCRYPT_KEY_DATA_BLOB_MAGIC, BCRYPT_KEY_DATA_BLOB_VERSION1, 16}, {}};
    auto data = reinterpret_cast<PUCHAR>(&blob);
    BCRYPT_KEY_HANDLE handle = nullptr;
    auto status = BCryptImportKey(provider, nullptr, BCRYPT_KEY_DATA_BLOB, &handle, nullptr, 0, data, sizeof(blob), 0);
    std::printf("bits=%u automatic=%08lx\n", unsigned(sizeof(void*) * 8), static_cast<unsigned long>(status));
    if (status && static_cast<unsigned long>(status) != 0xc000000d) return 4;
    if (!status && BCryptDestroyKey(handle)) return 5;

    std::vector<BYTE> object(bytes);
    handle = nullptr;
    status = BCryptImportKey(provider, nullptr, BCRYPT_KEY_DATA_BLOB, &handle, object.data(), bytes, data, sizeof(blob), 0);
    std::printf("bytes=%lu supplied=%08lx\n", bytes, static_cast<unsigned long>(status));
    if (status || BCryptDestroyKey(handle)) return 6;
    SecureZeroMemory(object.data(), bytes);
    return BCryptCloseAlgorithmProvider(provider, 0) != 0;
}
