// Darwin sockaddr_dl.sdl_type values required by the pinned MapHardwareType.
// Checked against the tvOS 9.2, watchOS 2.2 simulator and macOS 10.13 SDKs.
// Leave optional identifiers undefined so unrecognized links map to Unknown.
#pragma once

#define IFT_ETHER 6
#define IFT_PPP 23
#define IFT_LOOP 24
#define IFT_SLIP 28
#define IFT_MODEM 48
