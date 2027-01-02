#pragma once

// On x86, MSVC 19.16 /O2 /fp:strict can reuse !(a > b) for a <= b.
// Those predicates differ on unordered inputs. Split the two ordered
// cases without relaxing /fp:strict or evaluating either operand twice.
template<class A, class B>
inline bool dn2cpp_win_fp_le(A a, B b)
{
#if defined(_M_IX86) && defined(_MSC_VER) && _MSC_VER < 1920 && !defined(__clang__)
    return a < b || a == b;
#else
    return a <= b;
#endif
}
