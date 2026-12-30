// Evaluation-only read-only store discovery/guard contract (not BCL PAL).
#ifndef WINDAOT_EVAL_STORE_GUARD_H
#define WINDAOT_EVAL_STORE_GUARD_H
#include <string>
namespace chain_eval {
struct TrustPath {
    std::string path;
    bool explicit_environment;
};
struct SystemTrustSources {
    TrustPath directories;
    TrustPath file;
};
// Resolve the exact caller-selected configured defaults, with the real
// SSL_CERT_DIR / SSL_CERT_FILE environment overrides (explicit empty retained).
// This discovers paths only; it does NOT claim that any store was loaded.
SystemTrustSources system_sources(const std::string& default_dirs,const std::string& default_file);
enum class DirectoryState { Missing, NoRelevantFiles, RequiresPkcs12Import, DisallowedFiles, Error };
enum class DirectoryKind { UserPfx, Disallowed };
// Inspect only the actual selected directory path, without reading certs,
// key contents or changing files. Existing PFX requires a real importer;
// unavailable traversal is Error, not empty. All non-directory entries in
// Disallowed are conservatively treated as disallowed.
DirectoryState inspect_directory(const std::string& path,DirectoryKind);
}
#endif
