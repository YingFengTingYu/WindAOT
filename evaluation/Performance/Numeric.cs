// Fixed-work numeric kernels inspired by the SciMark workload descriptions.
// The digest uses the raw bits of all results, including the LU pivots.
internal static class Numeric
{
    private struct Input
    {
        private uint state;
        public Input(uint seed) => state = seed;
        public double Next()
        {
            state = unchecked(state * 1664525 + 1013904223);
            return state * (1.0 / 4294967296.0);
        }
        public double[] Row(int n)
        {
            double[] array = new double[n];
            for (int i = 0; i < array.Length; ++i) array[i] = Next();
            return array;
        }
        public double[][] Matrix(int n)
        {
            double[][] rows = new double[n][];
            for (int i = 0; i < n; ++i) rows[i] = Row(n);
            return rows;
        }
    }

    public static long Sparse(int work)
    {
        const int n = 1000, width = 5;
        var rng = new Input(101010);
        double[] x = rng.Row(n), y = new double[n], values = rng.Row(n * width);
        int[] offsets = new int[n + 1], columns = new int[n * width];
        for (int i = 0; i < n; ++i)
        {
            offsets[i + 1] = (i + 1) * width;
            int stride = Math.Max(1, i / width);
            for (int j = 0; j < width; ++j) columns[i * width + j] = j * stride;
        }

        var digest = new Digest();
        for (int pass = 0; pass < work * 1000; ++pass)
        {
            for (int row = 0; row < n; ++row)
            {
                double sum = 0;
                for (int p = offsets[row]; p < offsets[row + 1]; ++p)
                    sum += values[p] * x[columns[p]];
                y[row] = sum;
            }
            digest.Add(y[pass % n]);
        }
        digest.Add(y);
        return digest.Value;
    }

    public static long Relax(int work)
    {
        const int n = 100;
        const double omega = 1.25;
        double[][] grid = new Input(101010).Matrix(n);
        var digest = new Digest();
        for (int step = 0; step < work * 250; ++step)
        {
            for (int i = 1; i < n - 1; i++)
            {
                double[] row = grid[i], above = grid[i - 1], below = grid[i + 1];
                for (int j = 1; j < n - 1; j++)
                {
                    double neighbours = above[j] + below[j] + row[j - 1] + row[j + 1];
                    row[j] = (omega / 4) * neighbours + (1 - omega) * row[j];
                }
            }
            digest.Add(grid[step % n][n / 2]);
        }
        foreach (var row in grid) digest.Add(row);
        return digest.Value;
    }

    private static void Transform(double[] z, bool inverse)
    {
        int n = z.Length / 2;
        for (int i = 1, j = 0; i < n; ++i)
        {
            int bit = n / 2;
            while ((j & bit) != 0)
            {
                j ^= bit;
                bit >>= 1;
            }
            j |= bit;
            if (j <= i) continue;
            int a = i * 2, b = j * 2;
            (z[a], z[b]) = (z[b], z[a]);
            (z[a + 1], z[b + 1]) = (z[b + 1], z[a + 1]);
        }
        for (int half = 1; half < n; half *= 2)
        {
            double angle = (inverse ? Math.PI : -Math.PI) / half;
            double c = Math.Cos(angle), s = Math.Sin(angle);
            double wr = 1, wi = 0;
            for (int k = 0; k < half; ++k)
            {
                for (int i = 2 * k; i < z.Length; i += 4 * half)
                {
                    int j = i + 2 * half;
                    double r = z[j] * wr - z[j + 1] * wi;
                    double im = z[j] * wi + z[j + 1] * wr;
                    z[j] = z[i] - r;
                    z[j + 1] = z[i + 1] - im;
                    z[i] += r;
                    z[i + 1] += im;
                }
                double next = wr * c - wi * s;
                wi = wr * s + wi * c;
                wr = next;
            }
        }
        if (inverse)
            for (int i = 0; i < z.Length; ++i) z[i] /= n;
    }

    public static long Fft(int work)
    {
        double[] original = new Input(101010).Row(8192);
        double[] z = new double[original.Length];
        var digest = new Digest();
        for (int pass = 0; pass < work; ++pass)
        {
            Array.Copy(original, z, original.Length);
            for (int i = 0; i < 100; ++i)
            {
                Transform(z, false);
                digest.Add(z[i]);
                Transform(z, true);
            }
            for (int i = 0; i < z.Length; ++i)
                if (!(Math.Abs(z[i] - original[i]) < 1e-8))
                    throw new InvalidOperationException("FFT round trip failed.");
            digest.Add(z);
        }
        return digest.Value;
    }

    public static long Integrate(int work)
    {
        var rng = new Input(113);
        int inside = 0;
        for (int i = 0; i < work * 100000; ++i)
        {
            double x = rng.Next(), y = rng.Next();
            if (x * x + y * y <= 1) ++inside;
        }
        return inside;
    }

    private static void Decompose(double[][] a, int[] pivots)
    {
        for (int k = 0; k < a.Length; ++k)
        {
            int p = k;
            double largest = Math.Abs(a[k][k]);
            for (int i = k + 1; i < a.Length; ++i)
            {
                double candidate = Math.Abs(a[i][k]);
                if (candidate > largest)
                {
                    largest = candidate;
                    p = i;
                }
            }
            pivots[k] = p;
            if (largest == 0) throw new InvalidOperationException("Singular LU input.");
            (a[p], a[k]) = (a[k], a[p]);
            double[] pivot = a[k];
            double inv = 1 / pivot[k];
            for (int i = k + 1; i < a.Length; ++i)
            {
                double[] row = a[i];
                double scale = row[k] *= inv;
                for (int j = k + 1; j < row.Length; ++j)
                    row[j] -= scale * pivot[j];
            }
        }
    }

    public static long Factor(int work)
    {
        const int n = 100;
        var rng = new Input(101010);
        double[][] original = rng.Matrix(n);
        double[][] a = new double[n][];
        for (int i = 0; i < n; ++i) a[i] = new double[n];
        int[] pivots = new int[n];
        var digest = new Digest();
        for (int pass = 0; pass < 20 * work; pass++)
        {
            for (int i = 0; i < n; ++i) Array.Copy(original[i], a[i], n);
            Decompose(a, pivots);
            foreach (int index in pivots) digest.Add(index);
            foreach (var row in a) digest.Add(row);
        }
        return digest.Value;
    }
}
