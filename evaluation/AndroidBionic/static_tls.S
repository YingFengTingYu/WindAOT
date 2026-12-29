// The NDK's pre-29 crtbegin_static.o predates Bionic's ARM TLS slot alignment.
// Its static libc.a can nevertheless contribute native TLS. Reserve no bytes:
// retain only the alignment of eight pointer-sized slots, as in AOSP crtbegin.c.
#if defined(__ANDROID__) && __ANDROID_API__ < 29 && (defined(__arm__) || defined(__aarch64__))
.section .tdata.bionic_alignment,"awTR",%progbits
.balign 8 * __SIZEOF_POINTER__
#endif
