// Keep curl's feature macros and system headers in their usual order, then
// disable the Darwin TCP Fast Open option for deployments before connectx.
#include "curl_setup.h"
#include <sys/socket.h>
#undef CONNECT_DATA_IDEMPOTENT
