using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

static void CheckModule(string name, string export)
{
    nint module = NativeLibrary.Load(name, typeof(Program).Assembly, DllImportSearchPath.System32);
    try
    {
        if (NativeLibrary.GetExport(module, export) == 0) throw new InvalidOperationException(name);
        Console.WriteLine($"{name} {export}");
    }
    finally { NativeLibrary.Free(module); }
}

// Use a public distinguished name. No certificate store changes, network
// access, private keys or user credentials are needed.
var dn = new X500DistinguishedName("CN=WindAOT");
if (new X500DistinguishedName(dn.RawData).Decode(X500DistinguishedNameFlags.None) != "CN=WindAOT")
    throw new InvalidOperationException("X.500 name round trip");
Console.WriteLine("X.500 name round trip passed");
CheckModule("crypt32.dll", "CertNameToStrW");
CheckModule("secur32.dll", "EnumerateSecurityPackagesW");
CheckModule("winhttp.dll", "WinHttpCloseHandle");
CheckModule("user32.dll", "SendMessageTimeoutW");
CheckModule("shell32.dll", "ShellExecuteExW");
CheckModule("version.dll", "VerQueryValueW");
CheckModule("mswsock.dll", "TransmitFile");
CheckModule("oleaut32.dll", "SysFreeString");
CheckModule("httpapi.dll", "HttpInitialize");
CheckModule("dnsapi.dll", "DnsRecordListFree");
CheckModule("xolehlp.dll", "DtcGetTransactionManagerExW");
