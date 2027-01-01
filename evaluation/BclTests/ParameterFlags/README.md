# ParameterInfo flag parity (Linux x64)

.NET 11.0.1 CoreCLR versus WindAOT native, both exit 0, 9/9 exact output lines. Cecil rewrites ECMA flags of an ordinary parameter and sequence-zero return parameter to exercise LCID and Retval. Reference and native output SHA-256: `385e5d4235a637fb92995cc75585b266cbef702f9af08e231fbb9a255ace6c80`.
