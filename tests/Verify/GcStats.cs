using System.Text.Json;

internal static class GcStats
{
    internal static Result Check(string project, Result result, bool windows, bool stress, HeapOptions heap)
    {
        void Require(bool valid, string reason)
        {
            if (!valid) throw new InvalidDataException($"{project}: {reason}\n{result.Error}");
        }

        const string prefix = "[WindAOT-gc] ";
        int start = result.Error.IndexOf(prefix, StringComparison.Ordinal);
        Require(start >= 0 && start == result.Error.LastIndexOf(prefix, StringComparison.Ordinal), "Expected one GC report.");
        int end = result.Error.IndexOf('\n', start);
        Require(end > start, "Truncated GC report.");
        using var report = JsonDocument.Parse(result.Error[(start + prefix.Length)..end]);
        ulong Read(string name) => report.RootElement.GetProperty(name).GetUInt64();

        void CheckTimes(string histogram, string count, string total, string maximum)
        {
            var bins = report.RootElement.GetProperty(histogram).EnumerateArray().Select(x => x.GetUInt64()).ToArray();
            Require(bins.Length == 27 && bins.Aggregate(0UL, (a, b) => a + b) == Read(count), $"Incorrect {histogram} count.");
            ulong max = Read(maximum);
            Require(Read(total) >= max && (Read(count) != 0 || Read(total) == 0), $"Incorrect {total}.");
            if (Read(count) == 0) return;
            int index = 0;
            while (index + 1 < bins.Length && max > (Read("histogram_first_ns") << index)) ++index;
            Require(index == Array.FindLastIndex(bins, n => n != 0), $"Incorrect {maximum} bucket.");
        }

        Require(Read("version") == 1 && Read("histogram_first_ns") == 125, "Unexpected GC report format.");
        CheckTimes("pause_histogram", "collections", "pause_ns", "max_pause_ns");
        CheckTimes("heap_lock_wait_histogram", "heap_lock_acquires", "heap_lock_wait_ns", "max_heap_lock_wait_ns");
        Require(Read("pause_ns") == Read("roots_ns") + Read("trace_ns") + Read("sweep_ns"), "Inconsistent GC phase times.");
        Require(Read("interior_ns") <= Read("roots_ns") && Read("interior_skipped_batches") <= Read("interior_batches") &&
                Read("interior_batches") <= Read("interior_roots") &&
                Read("interior_roots") <= Read("root_slots") && Read("interior_hits") <= Read("interior_scanned_objects"),
            "Inconsistent interior root counters.");
        Require(Read("allocations") >= Read("freed_objects") &&
                Read("allocated_bytes") >= Read("allocations") * Read("object_header_bytes") &&
                Read("allocated_bytes") >= Read("peak_heap_bytes") && Read("peak_heap_bytes") >= Read("heap_bytes") &&
                Read("peak_heap_bytes") >= Read("peak_live_bytes"), "Inconsistent allocation counters.");
        Require(Read("pool_reuses") <= Read("freed_objects") && Read("pool_cached_bytes") <= Read("peak_pool_cached_bytes") &&
                Read("peak_pool_cached_bytes") <= Read("pool_limit_bytes") &&
                Read("post_gc_pool_bytes_sum") >= Read("peak_pool_cached_bytes"), "Inconsistent small object cache.");
        Require(Read("pool_limit_bytes") == (heap.SmallPool == true ? 512UL * 1024 : 0), "Unexpected small object pool policy.");
        Require(heap.InteriorRange || Read("interior_skipped_batches") == 0, "Unexpected skipped interior batches.");
        Require((Read("heap_lock_acquires") != 0) == windows, "Unexpected heap gate activity.");
        Require(!stress || Read("collections") >= Read("allocations"), "Missing stress collections.");
        if (project == "Buffers")
        {
            Require(Read("interior_batches") > 1 && Read("interior_hits") > 0, "Missing heap slices.");
            if (heap.SmallPool == true && stress) Require(Read("pool_reuses") != 0, "Expected small object reuse.");
        }
        if (project == "Workers" && result.Exit == 0)
        {
            // Two worker loops collect five times each; main explicitly collects once.
            Require(Read("collections") == 11 + (stress ? Read("allocations") : 0) && Read("heap_lock_acquires") > 1,
                "Lost worker collections or counted the shutdown GC.");
        }

        // Preserve every byte of application stderr for the existing comparison.
        return result with { Error = result.Error.Remove(start, end + 1 - start) };
    }
}
