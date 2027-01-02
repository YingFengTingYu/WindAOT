// A dedicated section identifies this constructor even after local symbols
// are stripped. Keep the compiler's instruction mode, including explicit -marm.
#if defined(__thumb__)
#define WIND_INIT_SECTION "__TEXT,__wind_thumb,regular,pure_instructions"
#else
#define WIND_INIT_SECTION "__TEXT,__wind_arm,regular,pure_instructions"
#endif

static volatile int initialized;
__attribute__((constructor, noinline, used, section(WIND_INIT_SECTION)))
static void wind_init()
{
    initialized = 1;
}

int main()
{
    return initialized == 1 ? 0 : 1;
}
