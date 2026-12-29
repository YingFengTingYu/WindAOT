#include <cstring>

extern "C" int historical_probe(float, double, bool);

int main(int argc, char** argv) {
    if (argc == 1) return historical_probe(1.5f, -5.0, false);
    if (argc == 2 && std::strcmp(argv[1], "--stat") == 0) return historical_probe(1.5f, -5.0, true);
    return 1;
}
