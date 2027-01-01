using System.IO.MemoryMappedFiles.Tests;
(string name,Action<MemoryMappedFileTests_CreateFromFile> test)[] tests = [
    ("InvalidArguments_Path", t => t.InvalidArguments_Path()),
    ("InvalidArguments_Mode", t => t.InvalidArguments_Mode()),
    ("InvalidArguments_Mode_Truncate", t => t.InvalidArguments_Mode_Truncate()),
    ("InvalidArguments_Access", t => t.InvalidArguments_Access()),
    ("InvalidArguments_FileStream", t => t.InvalidArguments_FileStream()),
    ("InvalidArguments_SafeFileHandle", t => t.InvalidArguments_SafeFileHandle()),
    ("FileDoesNotExist_OpenFileMode", t => t.FileDoesNotExist_OpenFileMode()),
    ("FileAlreadyExists", t => t.FileAlreadyExists()),
    ("FileSizeExpandsToCapacity", t => t.FileSizeExpandsToCapacity())
];
int fail=0;
foreach (var (name,test) in tests)
{
    try { using var instance = new MemoryMappedFileTests_CreateFromFile(); test(instance); Console.WriteLine("PASS "+name); }
    catch(Exception e) { fail++; Console.WriteLine("FAIL "+name+" "+e.GetType().FullName+" "+e.Message); }
}
return fail == 0 ? 0 : 1;
