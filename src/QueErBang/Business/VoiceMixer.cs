using System;
using System.Diagnostics;

namespace QueErBang.Business
{
    /// <summary>
    /// Per-speaker PCM jitter buffer used by <see cref="AudioEngine"/>.
    /// Incoming 20 ms frames are queued until a small prebuffer (40 ms by default) is available,
    /// which absorbs normal network jitter and keeps playback continuous. The buffer is bounded:
    /// when a speaker's clock runs faster or a burst arrives, the oldest samples are discarded so
    /// latency never grows without limit.
    /// </summary>
    public sealed class SpeakerJitterBuffer
    {
        private readonly object gate = new object();
        private readonly byte[] buffer;
        private readonly int prebufferBytes;
        private readonly long staleUnprimedTicks;
        private int head;
        private int count;
        private bool primed;
        private long lastWriteTicks;

        public SpeakerJitterBuffer(int capacityBytes, int frameBytes, int prebufferFrames = 2, TimeSpan? staleUnprimedAge = null)
        {
            if (capacityBytes <= 0) throw new ArgumentOutOfRangeException(nameof(capacityBytes));
            if (frameBytes <= 0) throw new ArgumentOutOfRangeException(nameof(frameBytes));
            buffer = new byte[capacityBytes];
            prebufferBytes = Math.Min(capacityBytes, frameBytes * Math.Max(1, prebufferFrames));
            staleUnprimedTicks = (long)((staleUnprimedAge ?? TimeSpan.FromMilliseconds(200)).TotalSeconds * Stopwatch.Frequency);
            lastWriteTicks = Stopwatch.GetTimestamp();
        }

        public int Capacity => buffer.Length;
        public int PrebufferBytes => prebufferBytes;

        public int BufferedBytes
        {
            get { lock (gate) return count; }
        }

        public void Write(ReadOnlySpan<byte> data)
        {
            if (data.IsEmpty) return;
            long now = Stopwatch.GetTimestamp();
            lock (gate)
            {
                // A short talk blip that never reached the prebuffer threshold would otherwise sit
                // in the buffer and be played much later together with the next sentence.
                if (!primed && count > 0 && now - lastWriteTicks > staleUnprimedTicks)
                {
                    head = 0;
                    count = 0;
                }

                if (data.Length >= buffer.Length)
                {
                    // Huge/abnormal burst: keep only the newest audio.
                    data.Slice(data.Length - buffer.Length).CopyTo(buffer);
                    head = 0;
                    count = buffer.Length;
                }
                else
                {
                    int overflow = count + data.Length - buffer.Length;
                    if (overflow > 0)
                    {
                        // Player is behind: drop the oldest samples to keep latency bounded.
                        head = (head + overflow) % buffer.Length;
                        count -= overflow;
                    }
                    int tail = (head + count) % buffer.Length;
                    int first = Math.Min(data.Length, buffer.Length - tail);
                    data.Slice(0, first).CopyTo(buffer.AsSpan(tail));
                    if (first < data.Length)
                        data.Slice(first).CopyTo(buffer.AsSpan(0));
                    count += data.Length;
                }
                lastWriteTicks = now;
            }
        }

        /// <summary>
        /// Reads exactly <paramref name="maxLength"/> bytes when enough audio is buffered.
        /// Returns 0 while prebuffering or during an underrun so the mixer outputs clean silence
        /// instead of a chopped frame; once primed, a single underrun re-arms prebuffering.
        /// </summary>
        public int Read(byte[] destination, int offset, int maxLength)
        {
            if (destination == null) throw new ArgumentNullException(nameof(destination));
            if (maxLength <= 0) return 0;
            lock (gate)
            {
                if (!primed)
                {
                    if (count < prebufferBytes) return 0;
                    primed = true;
                }
                if (count < maxLength)
                {
                    primed = false;
                    return 0;
                }

                int first = Math.Min(maxLength, buffer.Length - head);
                Buffer.BlockCopy(buffer, head, destination, offset, first);
                if (first < maxLength)
                    Buffer.BlockCopy(buffer, 0, destination, offset + first, maxLength - first);
                head = (head + maxLength) % buffer.Length;
                count -= maxLength;
                return maxLength;
            }
        }

        public bool IsIdle(long nowTicks, long idleTicks)
        {
            lock (gate)
            {
                return nowTicks - lastWriteTicks > idleTicks;
            }
        }
    }

    /// <summary>Mixer helpers shared by playback and tests.</summary>
    public static class VoiceMix
    {
        /// <summary>Soft-knee limiter threshold (~ -1.4 dBFS). Peaks above it are compressed smoothly.</summary>
        public const double SoftClipThreshold = 28000.0;

        /// <summary>
        /// Soft limiter for summed multi-speaker samples. Keeps values inside the 16-bit range
        /// without hard clipping flat tops when several loud speakers talk at once.
        /// </summary>
        public static double SoftClip(double sample)
        {
            double magnitude = Math.Abs(sample);
            if (magnitude <= SoftClipThreshold) return sample;
            double range = 32767.0 - SoftClipThreshold;
            double limited = SoftClipThreshold + range * Math.Tanh((magnitude - SoftClipThreshold) / range);
            return sample < 0 ? -limited : limited;
        }
    }
}