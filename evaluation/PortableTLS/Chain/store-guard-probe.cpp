#include "store-guard.h"
#include <cstdlib>
#include <cstdio>
#include <stdexcept>
#include <string>
#include <unistd.h>
using namespace chain_eval;
namespace {
int count=0;
void check(bool ok,const char* what) {
    if(!ok)throw std::runtime_error(what);
    std::printf("PASS %s\n",what);++count;
}
}
int main(int argc,char** argv) {
    try {
        if(argc!=2)return 2;
        const std::string d=std::string(argv[1])+"/";
        // Only this independent process's environment is modified.
        unsetenv("SSL_CERT_DIR");unsetenv("SSL_CERT_FILE");
        auto source=system_sources("configured:dirs","configured-file");
        check(!source.directories.explicit_environment && source.directories.path=="configured:dirs" &&
              !source.file.explicit_environment && source.file.path=="configured-file","unset env preserves exact configured defaults");
        if(setenv("SSL_CERT_DIR","test-a:test-b",1)||setenv("SSL_CERT_FILE","test-file",1))return 3;
        source=system_sources("configured:dirs","configured-file");
        check(source.directories.explicit_environment&&source.directories.path=="test-a:test-b"&&
              source.file.explicit_environment&&source.file.path=="test-file","nonempty env overrides without union or normalization");
        if(setenv("SSL_CERT_DIR","",1)||setenv("SSL_CERT_FILE","",1))return 3;
        source=system_sources("configured:dirs","configured-file");
        check(source.directories.explicit_environment&&source.directories.path.empty()&&
              source.file.explicit_environment&&source.file.path.empty(),"explicit empty env is not unset");
        unsetenv("SSL_CERT_DIR");unsetenv("SSL_CERT_FILE");

        check(inspect_directory(d+"missing",DirectoryKind::UserPfx)==DirectoryState::Missing,"actual absent user directory distinct from empty");
        check(inspect_directory(d+"empty",DirectoryKind::UserPfx)==DirectoryState::NoRelevantFiles,"actual empty user directory");
        check(inspect_directory(d+"nonpfx",DirectoryKind::UserPfx)==DirectoryState::NoRelevantFiles,"unrelated user entries do not become trust");
        check(inspect_directory(d+"mixed-pfx",DirectoryKind::UserPfx)==DirectoryState::RequiresPkcs12Import,"mixed-case actual PFX requires importer, no content read");
        check(inspect_directory(d+"pfx-link",DirectoryKind::UserPfx)==DirectoryState::RequiresPkcs12Import,"regular-file PFX symlink requires importer");
        check(inspect_directory(d+"pfx-dir",DirectoryKind::UserPfx)==DirectoryState::NoRelevantFiles,"directory named pfx not a certificate file");
        check(inspect_directory(d+"bad-pfx-link",DirectoryKind::UserPfx)==DirectoryState::Error,"dangling PFX symlink not empty");
        check(inspect_directory(d+"file",DirectoryKind::UserPfx)==DirectoryState::Error,"non-directory user store not empty");
        check(inspect_directory(d+"dangling",DirectoryKind::UserPfx)==DirectoryState::Error,"dangling store path not missing");
        check(inspect_directory(d+"missing",DirectoryKind::Disallowed)==DirectoryState::Missing,"actual absent Disallowed path");
        check(inspect_directory(d+"empty",DirectoryKind::Disallowed)==DirectoryState::NoRelevantFiles,"actual empty Disallowed directory");
        check(inspect_directory(d+"only-dir",DirectoryKind::Disallowed)==DirectoryState::NoRelevantFiles,"Disallowed nested directory not a top-level file");
        check(inspect_directory(d+"disallowed",DirectoryKind::Disallowed)==DirectoryState::DisallowedFiles,"any actual Disallowed file blocks");
        check(inspect_directory(d+"disallowed-link",DirectoryKind::Disallowed)==DirectoryState::DisallowedFiles,"Disallowed symlink conservatively blocks");
        check(inspect_directory("",DirectoryKind::UserPfx)==DirectoryState::Error,"invalid empty directory path");
        check(inspect_directory(std::string("x\0y",3),DirectoryKind::UserPfx)==DirectoryState::Error,"embedded NUL path rejected");
        if(geteuid()!=0) {
            check(inspect_directory(d+"unreadable",DirectoryKind::UserPfx)==DirectoryState::Error,"unreadable user directory not empty");
            check(inspect_directory(d+"unreadable",DirectoryKind::Disallowed)==DirectoryState::Error,"unreadable Disallowed not empty");
        } else std::printf("SKIP unreadable directory checks as root\n");
        std::printf("Store guard: %d checks\n",count);
        return 0;
    }catch(const std::exception& e){std::fprintf(stderr,"FAIL %s\n",e.what());return 1;}
}
