// Evaluation-only. No trust promotion, certificate reads or store writes.
#include "store-guard.h"
#include <cerrno>
#include <cstdlib>
#include <cstring>
#include <dirent.h>
#include <fcntl.h>
#include <memory>
#include <sys/stat.h>

namespace chain_eval {
namespace {
TrustPath resolve(const char* name,const std::string& fallback) {
    const char* value=std::getenv(name);
    return {value?std::string(value):fallback,value!=nullptr};
}
bool pfx_name(const char* name) {
    const size_t size=std::strlen(name);
    if(size<=4)return false;
    const char* suffix=name+size-4;
    return suffix[0]=='.' && (suffix[1]=='p'||suffix[1]=='P') &&
        (suffix[2]=='f'||suffix[2]=='F') && (suffix[3]=='x'||suffix[3]=='X');
}
struct DirFree {
    void operator()(DIR* d)const{if(d)closedir(d);}
};
} // namespace
SystemTrustSources system_sources(const std::string& default_dirs,const std::string& default_file) {
    return {resolve("SSL_CERT_DIR",default_dirs),resolve("SSL_CERT_FILE",default_file)};
}
DirectoryState inspect_directory(const std::string& path,DirectoryKind kind) {
    if(path.empty()||path.find('\0')!=std::string::npos ||
       (kind!=DirectoryKind::UserPfx&&kind!=DirectoryKind::Disallowed)) return DirectoryState::Error;
    std::unique_ptr<DIR,DirFree> dir(opendir(path.c_str()));
    if(!dir) {
        // A genuinely absent caller-selected store is distinguishable from
        // a file, unreadable directory, dangling final symlink or other error.
        if(errno!=ENOENT)return DirectoryState::Error;
        struct stat info{};
        if(lstat(path.c_str(),&info)==0)return DirectoryState::Error;
        return errno==ENOENT?DirectoryState::Missing:DirectoryState::Error;
    }
    const int fd=dirfd(dir.get());
    if(fd<0)return DirectoryState::Error;
    for(;;) {
        errno=0;
        const dirent* entry=readdir(dir.get());
        if(!entry)return errno?DirectoryState::Error:DirectoryState::NoRelevantFiles;
        const char* name=entry->d_name;
        if(!std::strcmp(name,".")||!std::strcmp(name,".."))continue;
        if(kind==DirectoryKind::UserPfx&&!pfx_name(name))continue;
        struct stat info{};
        if(kind==DirectoryKind::Disallowed) {
            // Never follow a symlink to assume it is harmless. Conservative
            // evaluation treats all non-directory entries as disallowed.
            if(fstatat(fd,name,&info,AT_SYMLINK_NOFOLLOW)!=0)return DirectoryState::Error;
            if(!S_ISDIR(info.st_mode))return DirectoryState::DisallowedFiles;
        } else {
            // The stock PFX import follows regular file symlinks. Here we
            // identify such data as requiring the not-yet-implemented importer;
            // never open the contents (including any private keys).
            if(fstatat(fd,name,&info,0)!=0)return DirectoryState::Error;
            if(S_ISDIR(info.st_mode))continue;
            if(!S_ISREG(info.st_mode))return DirectoryState::Error;
            return DirectoryState::RequiresPkcs12Import;
        }
    }
}
} // namespace chain_eval
