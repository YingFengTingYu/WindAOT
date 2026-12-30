// Single-threaded, deterministic inputs. No pooling of the tree nodes.
internal static class General
{
    private sealed class Node
    {
        private readonly Node? left, right;
        public Node(int depth)
        {
            if (depth > 0)
            {
                left = new Node(depth - 1);
                right = new Node(depth - 1);
            }
        }
        public int Count() => left == null ? 1 : 1 + left.Count() + right!.Count();
    }

    public static long Trees(int work)
    {
        const int max = 15, min = 4;
        var digest = new Digest();
        digest.Add(new Node(max + 1).Count());
        var kept = new Node(max);
        for (int depth = min; depth <= max; depth += 2)
        {
            long sum = 0;
            int iterations = work << (max - depth + min);
            for (int n = 0; n < iterations; ++n) sum += new Node(depth).Count();
            if (sum != (long)iterations * ((2 << depth) - 1))
                throw new InvalidOperationException("Lost tree node.");
            digest.Add(sum);
        }
        digest.Add(kept.Count());
        return digest.Value;
    }

    private struct Body
    {
        public double X, Y, Z, Vx, Vy, Vz, Mass;
        public Body(double x, double y, double z, double vx, double vy, double vz, double mass)
        {
            X = x; Y = y; Z = z;
            Vx = vx * 365.24; Vy = vy * 365.24; Vz = vz * 365.24;
            Mass = mass * (4 * Math.PI * Math.PI);
        }
    }

    public static long Orbit(int work)
    {
        // Sun and the four giant planets, positions in astronomical units.
        Body[] bodies =
        [
            new(0, 0, 0, 0, 0, 0, 1),
            new(4.841431442464721, -1.1603200440274284, -0.10362204447112311,
                0.001660076642744037, 0.007699011184197404, -0.0000690460016972063, 0.0009547919384243266),
            new(8.34336671824458, 4.124798564124305, -0.4035234171143214,
                -0.002767425107268624, 0.004998528012349172, 0.00002304172975737639, 0.0002858859806661308),
            new(12.894369562139131, -15.111151401698631, -0.22330757889265573,
                0.002964601375647616, 0.0023784717395948095, -0.00002965895685402376, 0.00004366244043351563),
            new(15.379697114850917, -25.919314609987964, 0.17925877295037118,
                0.002680677724903893, 0.001628241700382423, -0.00009515922545197159, 0.00005151389020466115)
        ];
        ref Body sun = ref bodies[0];
        for (int i = 1; i < bodies.Length; ++i)
        {
            sun.Vx -= bodies[i].Vx * bodies[i].Mass / sun.Mass;
            sun.Vy -= bodies[i].Vy * bodies[i].Mass / sun.Mass;
            sun.Vz -= bodies[i].Vz * bodies[i].Mass / sun.Mass;
        }
        const double dt = 0.01;
        for (int step = 0; step < 100000 * work; ++step)
        {
            for (int i = 0; i < bodies.Length; ++i)
            {
                ref Body a = ref bodies[i];
                for (int j = i + 1; j < bodies.Length; ++j)
                {
                    ref Body b = ref bodies[j];
                    double x = a.X - b.X, y = a.Y - b.Y, z = a.Z - b.Z;
                    double distance2 = x * x + y * y + z * z;
                    double t = dt / (distance2 * Math.Sqrt(distance2));
                    double ma = a.Mass * t, mb = b.Mass * t;
                    a.Vx -= mb * x; a.Vy -= mb * y; a.Vz -= mb * z;
                    b.Vx += ma * x; b.Vy += ma * y; b.Vz += ma * z;
                }
                a.X += dt * a.Vx; a.Y += dt * a.Vy; a.Z += dt * a.Vz;
            }
        }
        var digest = new Digest();
        foreach (ref Body b in bodies.AsSpan())
        {
            digest.Add(b.X); digest.Add(b.Y); digest.Add(b.Z);
            digest.Add(b.Vx); digest.Add(b.Vy); digest.Add(b.Vz);
        }
        return digest.Value;
    }

    public static long Flips(int work)
    {
        const int n = 10;
        int[] current = new int[n], tmp = new int[n], turns = new int[n];
        var digest = new Digest();
        for (int trial = 0; trial < work; trial++)
        {
            for (int k = 0; k < n; k++) current[k] = k;
            int perm = 0, total = 0, largest = 0;
            for (;;)
            {
                if (current[0] != 0)
                {
                    for (int k = 0; k < n; ++k) tmp[k] = current[k];
                    int count = 0;
                    while (tmp[0] != 0)
                    {
                        for (int a = 0, b = tmp[0]; a < b; a++, b--)
                            (tmp[a], tmp[b]) = (tmp[b], tmp[a]);
                        count++;
                    }
                    total += (perm & 1) == 0 ? count : -count;
                    largest = Math.Max(largest, count);
                }
                ++perm;
                int span = 1;
                while (span < n)
                {
                    int front = current[0];
                    for (int i = 0; i < span; i++) current[i] = current[i + 1];
                    current[span] = front;
                    if (++turns[span] <= span) break;
                    turns[span++] = 0;
                }
                if (span == n) break;
            }
            if (perm != 3628800 || largest != 38 || total != 73196)
                throw new InvalidOperationException("Incorrect permutation result.");
            digest.Add(total); digest.Add(largest);
        }
        return digest.Value;
    }

    private static void Multiply(double[] input, double[] output, bool transpose)
    {
        for (int i = 0; i < input.Length; i++)
        {
            double sum = 0;
            for (int j = 0; j < input.Length; j++)
            {
                int s = i + j;
                sum += input[j] / ((s * (s + 1) / 2) + (transpose ? j : i) + 1);
            }
            output[i] = sum;
        }
    }

    public static long Spectral(int work)
    {
        const int n = 2048;
        var u = new double[n];
        var v = new double[n];
        var t = new double[n];
        var digest = new Digest();
        for (int trial = 0; trial < work; ++trial)
        {
            Array.Fill(u, 1.0);
            for (int k = 0; k < 10; k++)
            {
                Multiply(u, t, false); Multiply(t, v, true);
                Multiply(v, t, false); Multiply(t, u, true);
            }
            double uv = 0, vv = 0;
            for (int i = 0; i < n; i++)
            {
                uv += u[i] * v[i]; vv += v[i] * v[i];
            }
            digest.Add(Math.Sqrt(uv / vv));
            digest.Add(u); digest.Add(v);
        }
        return digest.Value;
    }

    public static long Cache(int work)
    {
        const int capacity = 4096;
        var index = new Dictionary<int, LinkedListNode<int>>(capacity);
        var recentlyUsed = new LinkedList<int>();
        var digest = new Digest();
        uint seed = 1729;
        for (int i = 0; i < 100000 * work; i++)
        {
            seed = unchecked(seed * 1664525 + 1013904223);
            int key = (int)(seed >> 19);
            if (index.TryGetValue(key, out var hit))
            {
                recentlyUsed.Remove(hit);
                recentlyUsed.AddFirst(hit);
                digest.Add(key);
            }
            else if (index.Count == capacity)
            {
                var node = recentlyUsed.Last!;
                index.Remove(node.Value);
                recentlyUsed.RemoveLast();
                node.Value = key;
                recentlyUsed.AddFirst(node);
                index.Add(key, node);
            }
            else index.Add(key, recentlyUsed.AddFirst(key));
        }
        if (index.Count != capacity || recentlyUsed.Count != capacity)
            throw new InvalidOperationException("LRU size mismatch.");
        foreach (int key in recentlyUsed) digest.Add(key);
        return digest.Value;
    }
}
