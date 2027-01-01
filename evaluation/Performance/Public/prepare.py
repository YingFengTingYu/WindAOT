"""Extract only the pinned benchmark source blobs from two local Git clones."""
import argparse
from pathlib import Path
import subprocess


def extract(repo, commit, root, paths, dest):
    for path in paths.split():
        source = f"{commit}:{root}/{path}"
        data = subprocess.check_output(["git", "-C", repo, "cat-file", "blob", source])
        with (dest / Path(path).name).open("xb") as f:
            f.write(data)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("performance", type=Path)
    parser.add_argument("bdn", type=Path)
    parser.add_argument("out", type=Path)
    args = parser.parse_args()
    args.out.mkdir(parents=True)
    extract(args.performance, "e9a1472b46311f667a12cd691e6bafd513322194", "src/benchmarks/micro", """
        Categories.cs
        libraries/System.Threading/Perf.Interlocked.cs
        libraries/System.Threading/Perf.Monitor.cs
        runtime/BenchmarksGame/binarytrees-2.cs
        runtime/Benchstones/BenchI/AddArray.cs
        runtime/Devirtualization/GuardedTwoClassInterface.cs
        runtime/Devirtualization/GuardedTwoClassVirtual.cs
        runtime/GC/Perf_GC.cs
        runtime/perflab/CastingPerf.cs
        runtime/perflab/DelegatePerf.cs
        runtime/SciMark/SparseCompRow.cs
    """, args.out)
    extract(args.bdn, "8905ee695955ec2b6d8417fa2674ea11fc878dc6", "samples/BenchmarkDotNet.Samples",
            "IntroSmokeStringBuilder.cs IntroArrayParam.cs", args.out)
