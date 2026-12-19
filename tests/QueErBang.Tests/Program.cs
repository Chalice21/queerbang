using System;
using System.Text;
using System.Threading;
using QueErBang.Business;

namespace QueErBang.Tests
{
    internal static class Program
    {
        private static int passed;
        private static int failed;

        private static int Main()
        {
            Run("prebuffer holds audio until threshold is met", PrebufferWaitsForThreshold);
            Run("overflow drops oldest samples", OverflowDropsOldest);
            Run("ring buffer wraps around correctly", WrapAroundPreservesOrder);
            Run("underrun emits silence and re-arms prebuffer", UnderrunReArmsPrebuffer);
            Run("stale unprimed blip is discarded", StaleUnprimedBlipIsDiscarded);
            Run("oversized write keeps newest bytes", OversizedWriteKeepsNewest);
            Run("soft clip leaves quiet samples untouched", SoftClipLeavesQuietSamples);
            Run("soft clip bounds loud samples smoothly", SoftClipBoundsLoudSamples);

            Console.WriteLine();
            Console.WriteLine($"Passed: {passed}, Failed: {failed}");
            return failed == 0 ? 0 : 1;
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
                passed++;
                Console.WriteLine($"[PASS] {name}");
            }
            catch (Exception ex)
            {
                failed++;
                Console.WriteLine($"[FAIL] {name}: {ex.Message}");
            }
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition) throw new Exception(message);
        }

        private static byte[] Bytes(string text) => Encoding.ASCII.GetBytes(text);

        private static string Text(byte[] buffer, int offset, int count) =>
            Encoding.ASCII.GetString(buffer, offset, count);

        private static void PrebufferWaitsForThreshold()
        {
            var jb = new SpeakerJitterBuffer(100, 10, 2);
            var output = new byte[10];
            jb.Write(Bytes("0123456789"));
            Assert(jb.Read(output, 0, 10) == 0, "first frame should not play before 2-frame prebuffer");
            jb.Write(Bytes("abcdefghij"));
            int n = jb.Read(output, 0, 10);
            Assert(n == 10, "read should return one frame after prebuffer");
            Assert(Text(output, 0, 10) == "0123456789", "prebuffered first frame should play first");
            Assert(jb.Read(output, 0, 10) == 10, "second frame should also be available");
        }

        private static void OverflowDropsOldest()
        {
            var jb = new SpeakerJitterBuffer(30, 10, 1);
            jb.Write(Bytes("AAAAAAAAAA"));
            jb.Write(Bytes("BBBBBBBBBB"));
            jb.Write(Bytes("CCCCCCCCCC"));
            jb.Write(Bytes("DDDDDDDDDD"));
            Assert(jb.BufferedBytes == 30, "buffer should stay at capacity");
            var output = new byte[30];
            Assert(jb.Read(output, 0, 30) == 30, "full capacity should be readable");
            Assert(Text(output, 0, 30) == "BBBBBBBBBBCCCCCCCCCCDDDDDDDDDD", "oldest frame should be discarded");
        }

        private static void WrapAroundPreservesOrder()
        {
            var jb = new SpeakerJitterBuffer(20, 5, 1);
            var output = new byte[5];
            jb.Write(Bytes("AAAAA"));
            Assert(jb.Read(output, 0, 5) == 5 && Text(output, 0, 5) == "AAAAA", "initial read");
            jb.Write(Bytes("012345678"));
            jb.Write(Bytes("abcdef"));
            Assert(jb.Read(output, 0, 5) == 5 && Text(output, 0, 5) == "01234", "wrapped first half");
            Assert(jb.Read(output, 0, 5) == 5 && Text(output, 0, 5) == "5678a", "wrapped second half");
            Assert(jb.Read(output, 0, 5) == 5 && Text(output, 0, 5) == "bcdef", "wrapped tail");
        }

        private static void UnderrunReArmsPrebuffer()
        {
            var jb = new SpeakerJitterBuffer(40, 5, 2);
            var output = new byte[5];
            jb.Write(Bytes("0123456789"));
            Assert(jb.Read(output, 0, 5) == 5, "first frame after prebuffer");
            Assert(jb.Read(output, 0, 5) == 5, "second frame after prebuffer");
            Assert(jb.Read(output, 0, 5) == 0, "empty buffer yields silence");
            jb.Write(Bytes("abcde"));
            Assert(jb.Read(output, 0, 5) == 0, "after underrun a single frame must wait for prebuffer");
            jb.Write(Bytes("fghij"));
            Assert(jb.Read(output, 0, 5) == 5 && Text(output, 0, 5) == "abcde", "new prebuffer resumes playback");
        }

        private static void StaleUnprimedBlipIsDiscarded()
        {
            var jb = new SpeakerJitterBuffer(40, 5, 2, TimeSpan.FromMilliseconds(30));
            jb.Write(Bytes("old!!"));
            Thread.Sleep(70);
            jb.Write(Bytes("12345"));
            var output = new byte[10];
            Assert(jb.Read(output, 0, 10) == 0, "stale blip should have been discarded");
            jb.Write(Bytes("67890"));
            Assert(jb.Read(output, 0, 10) == 10 && Text(output, 0, 10) == "1234567890",
                "only fresh audio should play after stale reset");
        }

        private static void OversizedWriteKeepsNewest()
        {
            var jb = new SpeakerJitterBuffer(10, 5, 1);
            jb.Write(Bytes("0123456789abcdefghij"));
            var output = new byte[10];
            Assert(jb.Read(output, 0, 10) == 10 && Text(output, 0, 10) == "abcdefghij",
                "oversized burst should keep newest 10 bytes");
        }

        private static void SoftClipLeavesQuietSamples()
        {
            foreach (double v in new[] { 0.0, 1.0, -1.0, 1234.5, -1234.5, VoiceMix.SoftClipThreshold, -VoiceMix.SoftClipThreshold })
                Assert(VoiceMix.SoftClip(v) == v, $"quiet sample {v} should be unchanged");
        }

        private static void SoftClipBoundsLoudSamples()
        {
            double t = VoiceMix.SoftClipThreshold;
            Assert(Math.Abs(VoiceMix.SoftClip(t + 0.01) - t) < 0.01, "soft clip should be continuous at threshold");
            Assert(VoiceMix.SoftClip(40000) > t && VoiceMix.SoftClip(40000) < 32767, "moderate peak stays below ceiling");
            Assert(VoiceMix.SoftClip(1_000_000) < 32767.001 && VoiceMix.SoftClip(1_000_000) > 32766, "huge peak approaches ceiling");
            Assert(Math.Abs(VoiceMix.SoftClip(-40000) + VoiceMix.SoftClip(40000)) < 1e-9, "soft clip is symmetric");
            Assert(Math.Abs(VoiceMix.SoftClip(40000)) <= 32767, "never exceeds 16-bit range");
            Assert(VoiceMix.SoftClip(35000) > VoiceMix.SoftClip(30000) && VoiceMix.SoftClip(40000) > VoiceMix.SoftClip(35000),
                "soft clip is monotonic");
        }
    }
}