// Keyboard / mouse click removal: a small neural network, trained to tell a voice from keypresses, that turns the
// keypresses down in each frequency band. It works on sounds a rule can't separate: a key hit on a desk that holds the
// microphone rings for 50 ms or more in the middle of the voice's range, often louder than the voice itself.
//
// 1024-point frames every 512 samples (sqrt-Hann in and out) → the level in 45 bands up to 8 kHz → dense → two GRU
// layers → one gain per band. The network sees 2 frames ahead. Sound comes out DELAY samples (53 ms) late.
// The weights are in KeyFilterWeights.cs (8-bit, one scale per row).
using System;

namespace AppToMic
{
    class KeyFilter
    {
        const int N = 1024, H = 512, BINS = N / 2 + 1, AHEAD = 2, TOP = 170;
        public const int DELAY = N + AHEAD * H;
        // band centres, in bins of 46.9 Hz: single bins up to 1 kHz, then wider and wider
        static readonly int[] C = { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 24, 26, 28, 31, 34, 37,
            41, 45, 49, 54, 59, 65, 71, 78, 86, 95, 105, 116, 128, 141, 155, TOP };
        static readonly int NB = C.Length;
        static readonly double[] win = MakeWindow();

        // Strength 0–1; Curve above 1 removes more, below 1 less; Floor is the lowest gain
        public double Strength = 1, Curve = 1, Floor = 0.03;
        public int Removed;   // keypresses found so far

        readonly double[][] inBuf = { new double[N], new double[N] }, outAcc = { new double[N], new double[N] }, outFifo = { new double[H], new double[H] };
        readonly double[][][] sRe = new double[2][][], sIm = new double[2][][];   // [channel][frame slot][bin]
        readonly double[] re = new double[N], im = new double[N], gain = new double[BINS];
        readonly float[] feat, bandGain;
        readonly KeyNet net = new KeyNet();
        int pos, frames, lastPress = -9;
        double lastCut;

        static double[] MakeWindow()
        {
            var w = new double[N];
            for (int i = 0; i < N; i++) w[i] = Math.Sqrt(0.5 - 0.5 * Math.Cos(2 * Math.PI * i / N));
            return w;
        }

        public KeyFilter()
        {
            feat = new float[2 * NB]; bandGain = new float[NB];
            for (int c = 0; c < 2; c++)
            {
                sRe[c] = new double[AHEAD + 1][]; sIm[c] = new double[AHEAD + 1][];
                for (int m = 0; m <= AHEAD; m++) { sRe[c][m] = new double[BINS]; sIm[c][m] = new double[BINS]; }
            }
        }

        // one stereo sample at input[at], input[at + 1]
        public void Process(float[] input, float[] output, int at)
        {
            float l = input[at], r = input[at + 1];
            if (float.IsNaN(l) || float.IsInfinity(l)) l = 0;   // would stay in the network's memory for good
            if (float.IsNaN(r) || float.IsInfinity(r)) r = 0;
            output[at] = (float)outFifo[0][pos]; output[at + 1] = (float)outFifo[1][pos];
            inBuf[0][N - H + pos] = l; inBuf[1][N - H + pos] = r;
            if (++pos < H) return;
            pos = 0;
            Frame();
            for (int c = 0; c < 2; c++) Array.Copy(inBuf[c], H, inBuf[c], 0, N - H);
        }

        void Frame()
        {
            int slot = frames % (AHEAD + 1), center = (frames + 1) % (AHEAD + 1);   // center: the oldest frame kept
            frames++;
            for (int c = 0; c < 2; c++)
            {
                for (int i = 0; i < N; i++) { re[i] = inBuf[c][i] * win[i]; im[i] = 0; }
                Fft.Run(re, im, false);
                Array.Copy(re, sRe[c][slot], BINS); Array.Copy(im, sIm[c][slot], BINS);
            }

            // the level in each band (triangles between the band centres), and how much it changed since the last frame
            double total = 0;
            for (int b = 0; b < NB; b++)
            {
                double sum = 0, weight = 0;
                int from = b > 0 ? C[b - 1] + 1 : 0, to = b < NB - 1 ? C[b + 1] - 1 : TOP;
                for (int k = from; k <= to; k++)
                {
                    double w = k < C[b] ? (double)(k - C[b - 1]) / (C[b] - C[b - 1]) : k > C[b] ? (double)(C[b + 1] - k) / (C[b + 1] - C[b]) : 1;
                    sum += w * Power(slot, k); weight += w;
                }
                total += sum;
                float f = (float)((Math.Log10(sum / weight + 1e-9) + 3) / 2);
                feat[NB + b] = frames > 1 ? f - feat[b] : 0; feat[b] = f;
            }
            net.Run(feat, bandGain);

            for (int b = 0; b < NB - 1; b++)
                for (int k = C[b]; k <= C[b + 1]; k++)
                {
                    double t = (double)(k - C[b]) / (C[b + 1] - C[b]);
                    gain[k] = bandGain[b] * (1 - t) + bandGain[b + 1] * t;
                }
            double high = 0;   // above 8 kHz: as the top bands
            for (int b = NB - 5; b < NB; b++) high += bandGain[b] / 5;
            for (int k = TOP + 1; k < BINS; k++) gain[k] = high;

            double before = 0, after = 0;
            for (int k = 0; k < BINS; k++)
            {
                double p = Power(center, k), g = Math.Pow(gain[k], Curve);
                before += p; after += p * g * g;
                g = 1 - Strength * (1 - g);
                gain[k] = g < Floor ? Floor : g;
            }
            // a keypress: what is taken out jumps up, and it is most of the sound
            double cut = before - after;
            if (cut > 1e-5 && cut > 4 * lastCut && after < before * 0.5 && frames - lastPress > 4) { Removed++; lastPress = frames; }
            lastCut = Math.Max(cut, lastCut * 0.6);

            for (int c = 0; c < 2; c++)
            {
                double[] cr = sRe[c][center], ci = sIm[c][center], acc = outAcc[c];
                for (int k = 0; k < BINS; k++) { re[k] = cr[k] * gain[k]; im[k] = ci[k] * gain[k]; }
                for (int k = 1; k < N / 2; k++) { re[N - k] = re[k]; im[N - k] = -im[k]; }
                Fft.Run(re, im, true);
                for (int i = 0; i < N; i++) acc[i] += re[i] / N * win[i];   // sqrt-Hann² at 50% overlap sums to 1
                Array.Copy(acc, 0, outFifo[c], 0, H);
                Array.Copy(acc, H, acc, 0, N - H);
                Array.Clear(acc, N - H, H);
            }
        }

        double Power(int slot, int k)   // both channels averaged; the scale the network was trained with
        {
            double a = sRe[0][slot][k], b = sIm[0][slot][k], c = sRe[1][slot][k], d = sIm[1][slot][k];
            return (a * a + b * b + c * c + d * d) * (0.5 / 65536);
        }
    }

    // The network itself: dense (tanh) → GRU → GRU → dense (sigmoid) on both GRU states.
    class KeyNet
    {
        static readonly object gate = new object();
        static float[][] w;   // the weights, shared by every node: read once
        readonly float[] x, a, b, t = new float[3 * KeyFilterWeights.STATE], u = new float[3 * KeyFilterWeights.STATE];

        public KeyNet()
        {
            lock (gate) if (w == null) w = Load();
            x = new float[KeyFilterWeights.HIDDEN]; a = new float[KeyFilterWeights.STATE]; b = new float[KeyFilterWeights.STATE];
        }

        // Each table: rows × columns signed bytes and one float scale per row; bias tables are plain floats.
        static float[][] Load()
        {
            byte[] d = Convert.FromBase64String(string.Concat(KeyFilterWeights.Data));
            var all = new float[KeyFilterWeights.Shapes.Length / 2][];
            int p = 0;
            for (int n = 0; n < all.Length; n++)
            {
                int rows = KeyFilterWeights.Shapes[2 * n], cols = KeyFilterWeights.Shapes[2 * n + 1];
                if (cols == 0) { all[n] = new float[rows]; for (int i = 0; i < rows; i++, p += 4) all[n][i] = BitConverter.ToSingle(d, p); continue; }
                var m = all[n] = new float[rows * cols];
                for (int r = 0; r < rows; r++)
                {
                    float scale = BitConverter.ToSingle(d, p); p += 4;
                    for (int c = 0; c < cols; c++) m[r * cols + c] = scale * (sbyte)d[p++];
                }
            }
            return all;
        }

        public void Run(float[] input, float[] output)
        {
            Mul(w[0], w[1], input, x);
            for (int i = 0; i < x.Length; i++) x[i] = (float)Math.Tanh(x[i]);
            Gru(2, x, a);
            Gru(6, a, b);
            int n = a.Length;
            for (int o = 0; o < output.Length; o++)
                output[o] = Sigmoid(w[11][o] + Dot(w[10], o * 2 * n, a) + Dot(w[10], o * 2 * n + n, b));
        }

        // the GRU as PyTorch defines it; the rows are the reset, update and new-state parts, one after the other
        void Gru(int at, float[] input, float[] h)
        {
            int n = h.Length;
            Mul(w[at], w[at + 2], input, t);
            Mul(w[at + 1], w[at + 3], h, u);
            for (int i = 0; i < n; i++)
            {
                float reset = Sigmoid(t[i] + u[i]), keep = Sigmoid(t[n + i] + u[n + i]);
                float fresh = (float)Math.Tanh(t[2 * n + i] + reset * u[2 * n + i]);
                h[i] = (1 - keep) * fresh + keep * h[i];
            }
        }

        static float Sigmoid(float v) { return (float)(1 / (1 + Math.Exp(-v))); }

        static void Mul(float[] m, float[] bias, float[] v, float[] result)
        {
            for (int r = 0; r < bias.Length; r++) result[r] = bias[r] + Dot(m, r * v.Length, v);
        }

        static float Dot(float[] m, int at, float[] v)
        {
            float s0 = 0, s1 = 0, s2 = 0, s3 = 0; int i = 0;
            for (; i + 3 < v.Length; i += 4)
            {
                s0 += m[at + i] * v[i]; s1 += m[at + i + 1] * v[i + 1];
                s2 += m[at + i + 2] * v[i + 2]; s3 += m[at + i + 3] * v[i + 3];
            }
            for (; i < v.Length; i++) s0 += m[at + i] * v[i];
            return s0 + s1 + s2 + s3;
        }
    }
}
