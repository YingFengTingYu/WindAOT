# Real WindAOT X509Chain baseline: integration blocker

Linux x64, pinned .NET 11.0.1 / SDK 11.0.101. The existing Chain/Reference.cs was
compiled directly with local Roslyn and reference assemblies; no dependencies
were restored or fetched. Its existing test-only root/intermediate/leaf fixtures
were generated locally. The host trust store was not changed.

Stock CoreCLR: 12/12 passes.
WindAOT (tool 0.3.0-preview.1+7ee4bc2fdf393b0d18785ea4f71a2d0d041323bc):
export terminated with exit 2, before C++ code generation. ILDiet retained
16,472 methods, and diagnosed:

    System.Net.Http.X509ResourceClient.CreateDownloadBytesFunc:
    System.Net.Http.X509ResourceClient::CreateHttpHandler is an
    InternalCall/extern method with no IL body and no intrinsic mapping.

Reachability: X509ResourceClient.CreateDownloadBytesFunc -> its .cctor ->
DownloadAssetCore -> DownloadAssetAsync -> RequestCache.Get ->
OpenSslCertificateAssetDownloader.DownloadAsset -> DownloadCertificate ->
OpenSslX509ChainProcessor.DownloadCertificate -> FindChainViaAia ->
ChainPal.BuildChainCore -> ChainPal.BuildChain -> X509Chain.Build ->
Reference.Check.

Pinned .NET 11 source:
https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/Common/src/System/Net/Http/X509ResourceClient.cs

CreateHttpHandler is a genuine UnsafeAccessor(Constructor) with
return UnsafeAccessorType("System.Net.Http.SocketsHttpHandler, System.Net.Http").
The BCL uses this mechanism to avoid a circular assembly dependency. Existing
WindAOT typed UnsafeAccessor binding should be investigated for resolution of
late-bound assemblies; failure here is a compiler/assembly-closure blocker,
not a reason to stub certificate downloads or skip certificate validation.
The diagnosis occurred despite the test explicitly disabling AIA downloads.

Planned independent diagnostic: explicitly reference the actual Http type in
an evaluation-only variation to see whether the binder can resolve it when
the assembly is rooted. No BCL/source-policy modifications. This variation
was not verified because the cloud executor disconnected during export.

Existing Chain native tests remain an independent 13-case proof of
Mbed TLS verification; this baseline is NOT evidence that WindAOT
X509Chain.Build runs or that its trust policy is implemented.
