using System.IO.MemoryMappedFiles;
var directory=Path.Combine(Path.GetTempPath(),"WindAOT-mmap-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(directory);
try
{
 string path=Path.Combine(directory,"map.bin");
 File.WriteAllBytes(path,new byte[256]);
 using(var map=MemoryMappedFile.CreateFromFile(path)) { using var view=map.CreateViewAccessor(); view.Write(0,(byte)42); view.Flush(); }
 Console.WriteLine("one:"+File.ReadAllBytes(path)[0]+":"+new FileInfo(path).Length);
 using(var map=MemoryMappedFile.CreateFromFile(path,FileMode.Open,null)) { using var view=map.CreateViewAccessor(); Console.WriteLine("three:"+view.ReadByte(0)); }
 MemoryMappedFile.CreateFromFile(path,FileMode.Open,null,512).Dispose();
 Console.WriteLine("four:"+new FileInfo(path).Length);
 try { using var map=MemoryMappedFile.CreateFromFile(path,FileMode.Open,"named",512); Console.WriteLine("named:unexpected"); } catch(PlatformNotSupportedException){Console.WriteLine("named:PlatformNotSupportedException");}
}
finally { Directory.Delete(directory,true); }
