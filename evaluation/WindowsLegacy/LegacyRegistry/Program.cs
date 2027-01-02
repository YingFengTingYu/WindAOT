using Microsoft.Win32;
using System.Runtime.Versioning;

[assembly: SupportedOSPlatform("windows")]

const RegistryOptions temporary = RegistryOptions.Volatile;
using RegistryKey software = Registry.CurrentUser.OpenSubKey("Software", true) ??
    throw new InvalidOperationException("Missing user Software key");
string name = "WindAOT-Legacy-" + Guid.NewGuid().ToString("N");
if (software.OpenSubKey(name) != null) throw new InvalidOperationException("Unexpected existing key");
try
{
    using RegistryKey root = software.CreateSubKey(name, true, temporary);
    root.SetValue("keep", 42);
    using (RegistryKey branch = root.CreateSubKey("branch", true, temporary))
    {
        branch.SetValue("", "default");
        branch.SetValue("long-" + new string('n', 500), "value");
        using RegistryKey leaf = branch.CreateSubKey("leaf", true, temporary);
        leaf.SetValue("data", new byte[] { 1, 2, 3 });
    }
    try
    {
        root.DeleteSubKey("branch");
        throw new Exception("Deleted a nonempty tree with DeleteSubKey");
    }
    catch (InvalidOperationException) { }
    root.DeleteSubKeyTree("branch");
    if (root.OpenSubKey("branch") != null || (int?)root.GetValue("keep") != 42)
        throw new InvalidOperationException("Unexpected registry contents");
    using (root.CreateSubKey("empty", true, temporary)) { }
    root.DeleteSubKey("empty");
    if (root.SubKeyCount != 0) throw new InvalidOperationException("Subkey not removed");
}
finally
{
    software.DeleteSubKeyTree(name, false);
}
if (software.OpenSubKey(name) != null) throw new InvalidOperationException("Temporary key left behind");
Console.WriteLine("Volatile registry tree removed and sibling value preserved");
