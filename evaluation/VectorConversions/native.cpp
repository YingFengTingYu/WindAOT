// Reads rows from the matching .NET 11 managed program.  Vary the
// lane inputs to exercise both partial and multi-register vectors.
#include "dn2cpp.h"
#include "dn2cpp_vectors.h"
#include <cstdio>
#include <cstring>
#include <vector>

struct Row {
    unsigned long long bits[7];
};

template <int N, class U, class S, class F>
static bool check(const std::vector<Row>& rows) {
    const size_t lanes = N / sizeof(U);
    for (size_t base = 0; base < rows.size(); base += lanes) {
        Dn2CppVec<N> v;
        for (size_t j = 0; j < lanes; ++j)
            dn2cpp_vec_set<U>(v, (int)j, (U)rows[(base + j) % rows.size()].bits[0]);

        const Dn2CppVec<N> results[] = {
            dn2cpp_vec_convert<S, F, N>(v),
            dn2cpp_vec_convert<U, F, N>(v),
            dn2cpp_vec_convert<F, S, N>(v),
            dn2cpp_vec_convert<F, U, N>(v),
            dn2cpp_vec_convert<F, S, N, true>(v),
            dn2cpp_vec_convert<F, U, N, true>(v),
            dn2cpp_vec_convert<S, F, N, true>(v),
            dn2cpp_vec_convert<U, F, N, true>(v)
        };
        for (size_t j = 0; j < lanes; ++j) {
            const Row& expected = rows[(base + j) % rows.size()];
            for (int k = 0; k < 8; ++k) {
                U actual = dn2cpp_vec_get<U>(results[k], (int)j);
                if (actual != expected.bits[k % 6 + 1]) {
                    std::fprintf(stderr, "%d bytes, %d-bit lane %d, input %llx, field %d: %llx != %llx\n",
                        N, (int)(8 * sizeof(U)), (int)j, expected.bits[0], k + 1,
                        (unsigned long long)actual, expected.bits[k % 6 + 1]);
                    return false;
                }
            }
        }
    }
    return true;
}

template <int N>
static bool check(const std::vector<Row>& f, const std::vector<Row>& d) {
    return check<N, uint32_t, int32_t, float>(f) && check<N, uint64_t, int64_t, double>(d);
}

int main() {
    std::vector<Row> f, d;
    char line[256];
    while (std::fgets(line, sizeof(line), stdin)) {
        Row row;
        auto p = row.bits;
        if (std::sscanf(line, "%llx %llx %llx %llx %llx %llx %llx",
                        p, p + 1, p + 2, p + 3, p + 4, p + 5, p + 6) != 7)
            return 2;
        (line[8] == ' ' ? f : d).push_back(row);
    }
    if (f.empty() || d.empty()) return 2;
    return check<8>(f, d) && check<16>(f, d) && check<32>(f, d) && check<64>(f, d) ? 0 : 1;
}
