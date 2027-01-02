// Environment.WorkingSet returns zero if its native process query failed.
// Compare a stable transcript without assuming a particular machine size.
long bytes = Environment.WorkingSet;
if (bytes <= 0 || bytes % Environment.SystemPageSize != 0)
    throw new InvalidOperationException("Invalid process working set");
Console.WriteLine("Process working set is positive and page aligned");
