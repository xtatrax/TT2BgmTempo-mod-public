using System;

namespace Xtatrax.BgmSpeed
{
    public static class Tempo
    {
        // Waveform similarity overlap-add. All channels use the same alignment.
        public static float[] Stretch(float[] input, int channels, int rate, double speed)
        {
            return Stretch(input, channels, rate, speed, null);
        }
        public static float[] Stretch(float[] input, int channels, int rate, double speed, Func<bool> cancellationRequested)
        {
            if (input == null)
                throw new ArgumentNullException("input");
            if (channels < 1 || rate < 1 || input.Length % channels != 0 || double.IsNaN(speed) || speed < 1 || speed > 2)
                throw new ArgumentException();
            CheckCancellation(cancellationRequested);
            var renderer = new Renderer(input.Length / channels, channels, rate, speed);
            var output = new float[checked(renderer.TotalFrames * channels)];
            renderer.Render(input, output, cancellationRequested);
            return output;
        }

        // Only one analysis window is retained. Input is a prefix of the original
        // recording; samples beyond RequiredInput need not have been filled yet.
        internal sealed class Renderer
        {
            readonly int frames, channels, size, hop, search;
            readonly double speed;
            readonly float[] window;
            int previous, available, readOffset;
            bool seeded;
            public int TotalFrames { get; private set; }
            public int Position { get; private set; }

            public Renderer(int frames, int channels, int rate, double speed)
            {
                if (frames < 0 || channels < 1 || rate < 1 || double.IsNaN(speed) || speed < 1 || speed > 2
                 || (long)frames * channels > int.MaxValue)
                    throw new ArgumentException();
                this.frames = frames;
                this.channels = channels;
                this.speed = speed;
                TotalFrames = (int)Math.Round(frames / speed);
                size = Math.Min(frames, Math.Max(32, (int)((long)rate * 40 / 1000)));
                hop = size / 2;
                search = (int)((long)rate * 10 / 1000);
                window = speed == 1 ? null : new float[checked(size * channels)];
                available = hop < 1 ? TotalFrames : Math.Min(hop, TotalFrames);
            }

            public int RequiredInput(int count)
            {
                long end = (long)Position + count;
                if (count < 0 || end > TotalFrames)
                    throw new ArgumentOutOfRangeException("count");
                if (count == 0)
                    return 0;
                if (speed == 1)
                    return (int)end;
                int seed = Math.Min(size, TotalFrames);
                if (hop < 1 || end <= hop)
                    return seed;
                // Include all candidates of the last window, even if the
                // caller needs only the first sample of that window.
                long dest = (end - 1) / hop * hop;
                long expected = (long)Math.Round(dest * speed);
                return (int)Math.Min(frames, Math.Max(seed, expected + search + size));
            }

            public void Render(float[] input, float[] destination, Func<bool> cancellationRequested = null)
            {
                if (input == null)
                    throw new ArgumentNullException("input");
                if (destination == null)
                    throw new ArgumentNullException("destination");
                if (input.Length % channels != 0 || destination.Length % channels != 0)
                    throw new ArgumentException("Incomplete audio frame");
                int count = destination.Length / channels;
                if (input.Length / channels < RequiredInput(count))
                    throw new ArgumentException("Input prefix is not ready", "input");
                CheckCancellation(cancellationRequested);
                if (count == 0)
                    return;
                if (speed == 1)
                {
                    Array.Copy(input, Position * channels, destination, 0, destination.Length);
                    Position += count;
                    return;
                }
                if (!seeded)
                {
                    Array.Copy(input, window, Math.Min(size, TotalFrames) * channels);
                    seeded = true;
                }
                int written = 0;
                while (written < count)
                {
                    if (readOffset == available)
                    {
                        CheckCancellation(cancellationRequested);
                        RenderWindow(input);
                    }
                    int take = Math.Min(count - written, available - readOffset);
                    Array.Copy(window, readOffset * channels, destination, written * channels, take * channels);
                    readOffset += take;
                    written += take;
                    Position += take;
                }
            }

            void RenderWindow(float[] input)
            {
                Array.Copy(window, hop * channels, window, 0, (size - hop) * channels);
                Array.Clear(window, (size - hop) * channels, hop * channels);
                int expected = (int)Math.Round(Position * speed);
                int lo = Math.Max(previous + 1, expected - search);
                int hi = (int)Math.Min(frames - size, (long)expected + search);
                int best = Math.Max(0, Math.Min(expected, frames - size));
                double scoreBest = double.NegativeInfinity;
                for (int candidate = lo; candidate <= hi; candidate += 4)
                {
                    double dot = 0, a2 = 1e-12, b2 = 1e-12;
                    for (int j = 0; j < hop; j += 8)
                    for (int c = 0; c < channels; c++)
                    {
                        double a = input[(previous + hop + j) * channels + c], b = input[(candidate + j) * channels + c];
                        dot += a * b;
                        a2 += a * a;
                        b2 += b * b;
                    }
                    double score = dot / Math.Sqrt(a2 * b2);
                    if (score > scoreBest)
                    {
                        scoreBest = score;
                        best = candidate;
                    }
                }
                for (int j = 0; j < Math.Min(size, TotalFrames - Position); j++)
                {
                    float blend = j < hop ? (float)j / hop : 1f;
                    for (int c = 0; c < channels; c++)
                    {
                        int o = j * channels + c;
                        window[o] = window[o] * (1 - blend) + input[(best + j) * channels + c] * blend;
                    }
                }
                previous = best;
                readOffset = 0;
                available = Math.Min(hop, TotalFrames - Position);
            }
        }

        static void CheckCancellation(Func<bool> cancellationRequested)
        {
            if (cancellationRequested != null && cancellationRequested())
                throw new OperationCanceledException();
        }
    }
}
