using Microsoft.Extensions.Configuration.Binder.Tests;
var test = new ConfigurationBinderTests();
(string name, Action run)[] rows = [
 ("CanReadAllSupportedTypes/Decimal", () => test.CanReadAllSupportedTypes("79228162514264337593543950335", typeof(decimal))),
 ("CanReadAllSupportedTypes/DateTime", () => test.CanReadAllSupportedTypes("2015-12-24T07:34:42-5:00", typeof(DateTime))),
 ("CanReadAllSupportedTypes/DateTimeOffset", () => test.CanReadAllSupportedTypes("12/24/2015 13:44:55 +4", typeof(DateTimeOffset))),
 ("CanReadAllSupportedTypes/TimeSpan", () => test.CanReadAllSupportedTypes("99.22:22:22.1234567", typeof(TimeSpan))),
 ("CanReadAllSupportedTypes/Uri", () => test.CanReadAllSupportedTypes("http://www.bing.com", typeof(Uri))),
 ("ConsistentExceptionOnFailedBinding/Decimal", () => test.ConsistentExceptionOnFailedBinding(typeof(decimal))),
 ("ConsistentExceptionOnFailedBinding/DateTime", () => test.ConsistentExceptionOnFailedBinding(typeof(DateTime))),
 ("ConsistentExceptionOnFailedBinding/DateTimeOffset", () => test.ConsistentExceptionOnFailedBinding(typeof(DateTimeOffset))),
 ("ConsistentExceptionOnFailedBinding/TimeSpan", () => test.ConsistentExceptionOnFailedBinding(typeof(TimeSpan)))
];
int fail = 0;
foreach(var (name,run) in rows) {
 try { run(); Console.WriteLine("PASS "+name); }
 catch(Exception ex) { fail++; Console.WriteLine("FAIL "+name+" "+ex); }
}
return fail==0?0:1;
