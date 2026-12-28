#pragma once

#include <cstdio>
#include <fcntl.h>
#include <sys/types.h>

// A single transfer. The descriptor may be a socket or a pipe.
ssize_t dn2cpp_write_no_sigpipe(int fd, const void* data, std::size_t count);

// Return the first write error. The caller owns the stream and checks close.
int dn2cpp_file_write_bytes(std::FILE* fp, const void* data, std::size_t count);

#ifdef F_SETNOSIGPIPE
// Console.OpenStandard* also protects the original descriptor used by stdio.
int dn2cpp_console_set_no_sigpipe(int stream, int fd);
#endif
