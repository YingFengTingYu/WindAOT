// Evaluation-only public CA snapshot: no trust admission or chain acceptance.
#pragma once
#include <string>
#include <vector>
namespace chain_eval {
struct CertCandidate {
    std::vector<unsigned char> der;
    bool same_encoded_name;
};
struct SystemSnapshot {
    bool complete = true; // Complete inventory only, never a trust decision.
    size_t malformed = 0, aux = 0, duplicate_files = 0, duplicate_certs = 0;
    size_t non_pem = 0, errors = 0;
    std::vector<CertCandidate> certificates;
};
// Explicitly selected public CA files/directories; no default fallback or user stores.
SystemSnapshot scan_public_ca(const std::string& bundle,const std::vector<std::string>& dirs);
}
