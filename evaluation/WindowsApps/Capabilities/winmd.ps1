# Read the target's metadata as ECMA-335 data. Never load or activate the component.
param([Parameter(Mandatory)][string]$Winmd)
$ErrorActionPreference = 'Stop'
$members = @(
    'Windows.ApplicationModel.Package.get_InstalledLocation'
    'Windows.Storage.ApplicationData.get_LocalFolder'
    'Windows.Storage.StorageFolder.CreateFileAsync'
    'Windows.Storage.StorageFile.OpenAsync'
    'Windows.Storage.FileIO.ReadBufferAsync'
    'Windows.Storage.Streams.IBufferFactory.Create'
    'Windows.Storage.Pickers.FileOpenPicker.PickSingleFileAsync'
    'Windows.System.Threading.ThreadPool.RunAsync'
    'Windows.System.Threading.ThreadPoolTimer.CreateTimer'
    'Windows.System.Launcher.LaunchUriAsync'
    'Windows.System.Diagnostics.ProcessDiagnosticInfo.GetForCurrentProcess'
    'Windows.System.Profile.AnalyticsInfo.get_VersionInfo'
    'Windows.Globalization.Calendar.GetTimeZone'
    'Windows.Globalization.ApplicationLanguages.get_Languages'
    'Windows.Globalization.NumberFormatting.DecimalFormatter.FormatDouble'
    'Windows.Networking.Sockets.StreamSocket.ConnectAsync'
    'Windows.Networking.Sockets.StreamSocket.UpgradeToSslAsync'
    'Windows.Networking.Sockets.StreamSocketInformation.get_ServerCertificate'
    'Windows.Networking.Sockets.DatagramSocket.BindServiceNameAsync'
    'Windows.Networking.Sockets.StreamSocketListener.BindServiceNameAsync'
    'Windows.Networking.Sockets.MessageWebSocket.ConnectAsync'
    'Windows.Web.Http.HttpClient.SendRequestAsync'
    'Windows.Security.Cryptography.CryptographicBuffer.GenerateRandom'
    'Windows.Security.Cryptography.Core.HashAlgorithmProvider.OpenAlgorithm'
    'Windows.Security.Cryptography.Core.MacAlgorithmProvider.OpenAlgorithm'
    'Windows.Security.Cryptography.Core.SymmetricKeyAlgorithmProvider.OpenAlgorithm'
    'Windows.Security.Cryptography.Core.AsymmetricKeyAlgorithmProvider.OpenAlgorithm'
    'Windows.Security.Cryptography.Core.CryptographicEngine.Sign'
    'Windows.Security.Cryptography.Certificates.Certificate.BuildChainAsync'
    'Windows.Security.Cryptography.Certificates.CertificateStores.FindAllAsync'
)
$found = [ordered]@{}
$types = [Collections.Generic.HashSet[string]]::new()
foreach ($member in $members) {
    $found[$member] = $false
    [void]$types.Add($member.Substring(0, $member.LastIndexOf('.')))
}
$file = [IO.File]::OpenRead($Winmd)
try {
    $pe = [System.Reflection.PortableExecutable.PEReader]::new($file)
    try {
        $metadata = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader(
            $pe, [System.Reflection.Metadata.MetadataReaderOptions]::None)
        foreach ($handle in $metadata.TypeDefinitions) {
            $type = $metadata.GetTypeDefinition($handle)
            $name = $metadata.GetString($type.Namespace) + '.' + $metadata.GetString($type.Name)
            if (!$types.Contains($name)) { continue }
            foreach ($methodHandle in $type.GetMethods()) {
                $method = $metadata.GetMethodDefinition($methodHandle)
                $member = $name + '.' + $metadata.GetString($method.Name)
                if ($members -ccontains $member) { $found[$member] = $true }
            }
        }
    } finally { $pe.Dispose() }
} finally { $file.Dispose() }
$found | ConvertTo-Json -Compress
