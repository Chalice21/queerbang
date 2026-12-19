using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using RNNoise.NET;
using TSLib.Audio;
using TSLib.Full;

namespace QueErBang.Business
{
    /// <summary>
    /// Captures the microphone, encodes Opus through TSLib's EncoderPipe, and plays remote voices
    /// decoded by TSLib's DecoderPipe. All network send/receive is handled by TSLib; this class only
    /// deals with local audio devices, gain, mute, push-to-talk and voice activation.
    /// </summary>
    public sealed class AudioEngine : IDisposable
    {
        private const int SampleRate = 48000;
        private const int FrameBytes = 1920; // 20 ms mono 16-bit @ 48 kHz

        private TsFullClient client;
        private EncoderPipe encoder;
        private readonly object encodeLock = new object();

        // Capture
        private WasapiCapture capture;
        private BufferedWaveProvider captureBuffer;
        private ISampleProvider captureSamples;
        private AutoResetEvent captureSignal;
        private int captureChannels = 1;
        private int captureRate = SampleRate;
        private int captureBlockAlign = 4;
        private Task captureTask;
        private volatile bool running;
        // Serializes Start/Stop/Dispose (callers invoke them from worker threads).
        private readonly object lifecycleLock = new object();
        private MMDevice captureDevice;

        // Playback
        private WasapiOut output;
        private MMDevice outputDevice;
        private VoiceMixerProvider mixer;
        private PlaybackSink playbackSink;
        private AudioPacketReader packetReader;
        private DecoderPipe decoderPipe;

        // Multi-speaker mixing: every remote sender has its own short PCM buffer and the mixer
        // sums one 20 ms frame from each active sender per output frame. Without this, concurrent
        // speakers would be appended one after another (40–60 ms of audio per 20 ms), overflowing
        // the output buffer and turning the conversation into stuttering / robotic audio.
        private const int MixFrameBytes = FrameBytes * 2; // 20 ms stereo 16-bit @ 48 kHz = 3840 bytes
        private const int MixFrameSamples = MixFrameBytes / 2;
        private const int MaxSenderBufferBytes = MixFrameBytes * 10; // up to 200 ms backlog per speaker
        private static readonly long MixIdleKeepTicks = Stopwatch.Frequency * 15;
        private readonly ConcurrentDictionary<int, SpeakerJitterBuffer> senderBuffers = new ConcurrentDictionary<int, SpeakerJitterBuffer>();
        private readonly object mixGate = new object();
        private readonly byte[] mixReadScratch = new byte[MixFrameBytes];
        private readonly int[] mixAccumScratch = new int[MixFrameSamples];
        private long lastSenderCleanupTicks;

        // Settings (written by UI thread, read by audio/network threads)
        private volatile bool micMuted;
        private volatile bool outputMuted;
        private volatile bool pttHeld;
        private volatile int micGainPercent = 100;
        private volatile int outputVolumePercent = 100;
        private volatile int voiceMode = (int)VoiceMode.PushToTalk;
        private volatile int vadThresholdDbTimes10 = -450;
        private volatile int vadHoldMs = 450;
        private volatile bool noiseSuppression = true;

        // Owned exclusively by the capture thread (created/disposed inside CaptureLoop lifetime).
        private Denoiser denoiser;
        private bool denoiseUnavailable;

        private long lastVoiceTicks;
        private long lastLevelNotifyTicks;
        private bool lastNotifiedTransmit;
        private short[] sampleScratch = new short[FrameBytes / 2];
        private int fadeCounter; // 0..5, each step = 20 ms
        private readonly Meta transmitMeta = new Meta { Out = new MetaOut { SendMode = TargetSendMode.Voice } };

        /// <summary>Raised from the capture thread: (normalized input level 0..1, currently transmitting).</summary>
        public event Action<float, bool> InputLevelChanged;
        /// <summary>Raised from TSLib's receive thread when a remote client is speaking.</summary>
        public event Action<int> SpeakerActive;
        /// <summary>Raised when the capture device stops unexpectedly (unplugged, disabled, ...).</summary>
        public event Action InputDeviceLost;
        /// <summary>Raised when the playback device stops unexpectedly (unplugged, disabled, ...).</summary>
        public event Action OutputDeviceLost;

        public bool IsCapturing => capture != null;
        public bool IsPlaying => output != null;

        public bool MicMuted { get => micMuted; set => micMuted = value; }
        public bool OutputMuted
        {
            get => outputMuted;
            set
            {
                outputMuted = value;
                if (value) ClearPlaybackBuffers();
            }
        }
        public bool PttHeld { get => pttHeld; set => pttHeld = value; }
        public double MicGain { get => micGainPercent / 100.0; set => micGainPercent = (int)Math.Round(Math.Max(0, Math.Min(2.0, value)) * 100); }
        public double OutputVolume { get => outputVolumePercent / 100.0; set => outputVolumePercent = (int)Math.Round(Math.Max(0, Math.Min(1.0, value)) * 100); }
        public VoiceMode Mode { get => (VoiceMode)voiceMode; set => voiceMode = (int)value; }
        public double VadThresholdDb { get => vadThresholdDbTimes10 / 10.0; set => vadThresholdDbTimes10 = (int)Math.Round(Math.Max(-60, Math.Min(-10, value)) * 10); }
        public int VadHoldMs { get => vadHoldMs; set => vadHoldMs = Math.Max(100, Math.Min(1500, value)); }
        public bool NoiseSuppression { get => noiseSuppression; set => noiseSuppression = value; }

        /// <summary>True when the last processed frame was transmitted (for UI hint).</summary>
        public bool LastFrameTransmitted { get; private set; }

        // ------------------------------------------------------------------ devices

        public static List<DeviceOption> EnumerateInputDevices() => EnumerateDevices(DataFlow.Capture);
        public static List<DeviceOption> EnumerateOutputDevices() => EnumerateDevices(DataFlow.Render);

        /// <summary>Returns the current default multimedia capture endpoint id (empty if unavailable).</summary>
        public static string GetDefaultInputDeviceId() => GetDefaultDeviceId(DataFlow.Capture);
        /// <summary>Returns the current default multimedia render endpoint id (empty if unavailable).</summary>
        public static string GetDefaultOutputDeviceId() => GetDefaultDeviceId(DataFlow.Render);

        private static string GetDefaultDeviceId(DataFlow flow)
        {
            try
            {
                using (var enumerator = new MMDeviceEnumerator())
                using (var device = enumerator.GetDefaultAudioEndpoint(flow, Role.Multimedia))
                {
                    return device?.ID ?? string.Empty;
                }
            }
            catch
            {
                return string.Empty;
            }
        }

        private static List<DeviceOption> EnumerateDevices(DataFlow flow)
        {
            var result = new List<DeviceOption>();
            try
            {
                using (var enumerator = new MMDeviceEnumerator())
                {
                    foreach (var device in enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active))
                    {
                        try
                        {
                            result.Add(new DeviceOption { Id = device.ID, Name = device.FriendlyName });
                        }
                        finally
                        {
                            device.Dispose();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("枚举音频设备失败：" + ex.Message);
            }
            return result;
        }

        // ------------------------------------------------------------------ attach / detach

        /// <summary>Wires the TSLib receive/transmit pipelines. Must be called before the client connects.</summary>
        public void Attach(TsFullClient fullClient)
        {
            lock (encodeLock)
            {
                try { decoderPipe?.Dispose(); } catch { }
                try { encoder?.Dispose(); } catch { }
                client = fullClient;
                playbackSink = new PlaybackSink(this);
                decoderPipe = new DecoderPipe { OutStream = playbackSink };
                packetReader = new AudioPacketReader { OutStream = decoderPipe };
                client.OutStream = packetReader;
                encoder = new EncoderPipe(TSLib.Codec.OpusVoice) { OutStream = client, Bitrate = 64000 };
            }
        }

        // ------------------------------------------------------------------ start / stop

        /// <summary>Opens the selected (or default) output and input devices. Never throws.</summary>
        public void Start(string inputDeviceId, string outputDeviceId)
        {
            lock (lifecycleLock)
            {
                Stop();
                running = true;

                StartOutput(outputDeviceId);
                StartCapture(inputDeviceId);
            }
        }

        /// <summary>Opens only the microphone (used by the settings page mic test while disconnected).</summary>
        public void StartCaptureOnly(string inputDeviceId)
        {
            lock (lifecycleLock)
            {
                Stop();
                running = true;
                StartCapture(inputDeviceId);
            }
        }

        private void StartOutput(string outputDeviceId)
        {
            try
            {
                using (var enumerator = new MMDeviceEnumerator())
                {
                    MMDevice device = null;
                    if (!string.IsNullOrEmpty(outputDeviceId))
                    {
                        try { device = enumerator.GetDevice(outputDeviceId); } catch { device = null; }
                        if (device != null && device.State != DeviceState.Active)
                        {
                            device.Dispose();
                            device = null;
                        }
                    }
                    if (device == null)
                        device = OpenDefaultDevice(enumerator, DataFlow.Render);
                        if (device == null) { AppLog.Warn("未检测到可用的扬声器设备，将仅接收语音"); return; }

                    outputDevice = device;
                    ClearPlaybackBuffers();
                    mixer = new VoiceMixerProvider(this);
                    output = new WasapiOut(outputDevice, AudioClientShareMode.Shared, false, 80);
                    output.Init(mixer);
                    output.Play();
                    output.PlaybackStopped += OnPlaybackStopped;
                    AppLog.Info("扬声器已就绪：" + SafeDeviceName(outputDevice));
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("无法打开扬声器设备（仍可正常连接与发送语音）：" + ex.Message);
                DisposeOutput();
            }
        }

        private void StartCapture(string inputDeviceId)
        {
            try
            {
                using (var enumerator = new MMDeviceEnumerator())
                {
                    MMDevice device = null;
                    if (!string.IsNullOrEmpty(inputDeviceId))
                    {
                        try { device = enumerator.GetDevice(inputDeviceId); } catch { device = null; }
                        if (device != null && device.State != DeviceState.Active)
                        {
                            device.Dispose();
                            device = null;
                        }
                    }
                    if (device == null)
                        device = OpenDefaultDevice(enumerator, DataFlow.Capture);
                        if (device == null) { AppLog.Warn("未检测到可用的麦克风设备（仍可接收语音，请在系统声音设置中检查录音设备）"); return; }

                    captureDevice = device;
                    capture = new WasapiCapture(captureDevice);
                    captureBuffer = new BufferedWaveProvider(capture.WaveFormat)
                    {
                        BufferDuration = TimeSpan.FromSeconds(2),
                        DiscardOnBufferOverflow = true
                    };
                    captureSignal = new AutoResetEvent(false);
                    captureSamples = captureBuffer.ToSampleProvider();
                    captureChannels = Math.Max(1, capture.WaveFormat.Channels);
                    captureRate = capture.WaveFormat.SampleRate > 0 ? capture.WaveFormat.SampleRate : SampleRate;
                    captureBlockAlign = Math.Max(1, capture.WaveFormat.BlockAlign);
                    lastLevelNotifyTicks = 0;
                    lastNotifiedTransmit = false;
                    lastSpeakerNotify.Clear();
                    denoiser = null;
                    denoiseUnavailable = false;

                    capture.DataAvailable += OnCaptureDataAvailable;
                    capture.RecordingStopped += OnCaptureStopped;
                    capture.StartRecording();
                    AppLog.Info("麦克风已就绪：" + SafeDeviceName(captureDevice) + "（" + capture.WaveFormat.SampleRate + " Hz / " + capture.WaveFormat.Channels + " 声道）");

                    captureTask = Task.Factory.StartNew(CaptureLoop, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("无法打开麦克风设备（仍可接收语音，可在设置中更换设备）：" + ex.Message);
                DisposeCapture();
            }
        }

        private void OnCaptureDataAvailable(object sender, WaveInEventArgs e)
        {
            try
            {
                var buffer = captureBuffer;
                if (buffer != null && e.BytesRecorded > 0)
                {
                    buffer.AddSamples(e.Buffer, 0, e.BytesRecorded);
                    captureSignal?.Set();
                }
            }
            catch
            {
                // Device was removed while capturing.
            }
        }

        private void OnCaptureStopped(object sender, StoppedEventArgs e)
        {
            // Stop() clears 'running' before stopping the device; anything else is an unexpected loss.
            if (!running) return;
            if (e.Exception != null)
                AppLog.Warn("麦克风采集中断：" + e.Exception.Message);
            try { InputDeviceLost?.Invoke(); } catch { }
        }

        private void OnPlaybackStopped(object sender, StoppedEventArgs e)
        {
            if (!running) return;
            if (e.Exception != null)
                AppLog.Warn("扬声器播放中断：" + e.Exception.Message);
            try { OutputDeviceLost?.Invoke(); } catch { }
        }

        /// <summary>
        /// Event-driven capture consumer. Waits for the WASAPI callback instead of polling in a tight loop;
        /// downmixes to mono, resamples to 48 kHz and emits one 20 ms frame at a time.
        /// </summary>
        private void CaptureLoop()
        {
            const int FrameSamples = FrameBytes / 2;
            var pcmFrame = new byte[FrameBytes];
            var frameAcc = new float[FrameSamples];
            int frameCount = 0;

            float[] raw = null;
            var mono = new float[16384];
            int monoCount = 0;
            double resamplePos = 0;
            double resampleStep = captureRate == SampleRate ? 1.0 : (double)captureRate / SampleRate;

            while (running)
            {
                var samples = captureSamples;
                var signal = captureSignal;
                if (samples == null || signal == null) break;

                int channels = Math.Max(1, captureChannels);
                int rawLen = 2048 * channels;
                if (raw == null || raw.Length < rawLen) raw = new float[rawLen];

                // NAudio's WaveToSampleProvider zero-fills when the underlying buffer is empty instead
                // of returning 0, so gate every read on the bytes actually available in the ring buffer.
                int availableBytes = captureBuffer?.BufferedBytes ?? 0;
                if (availableBytes < captureBlockAlign)
                {
                    // Sleep until the next WASAPI chunk arrives (or wake up to observe shutdown).
                    try { signal.WaitOne(50); } catch { }
                    continue;
                }

                int availableFrames = availableBytes / captureBlockAlign;
                int wantFrames = Math.Min(availableFrames, rawLen / channels);
                if (wantFrames <= 0) continue;

                int read;
                try
                {
                    read = samples.Read(raw, 0, wantFrames * channels);
                }
                catch (Exception ex)
                {
                    if (running) AppLog.Warn("麦克风读取失败：" + ex.Message);
                    break;
                }

                if (read <= 0)
                {
                    try { signal.WaitOne(50); } catch { }
                    continue;
                }

                int frames = channels > 1 ? read / channels : read;
                if (frames <= 0) continue;

                if (resampleStep != 1.0)
                {
                    int drop = (int)resamplePos;
                    if (drop > 0)
                    {
                        int remain = monoCount - drop;
                        if (remain > 0) Array.Copy(mono, drop, mono, 0, remain);
                        monoCount = Math.Max(0, remain);
                        resamplePos -= drop;
                    }
                }
                if (monoCount + frames > mono.Length)
                {
                    // Defensive bound for abnormal device rates; discard oldest samples.
                    int drop = monoCount + frames - mono.Length;
                    int remain = monoCount - drop;
                    if (remain > 0) Array.Copy(mono, drop, mono, 0, remain);
                    monoCount = Math.Max(0, remain);
                }

                if (channels == 1)
                {
                    Array.Copy(raw, 0, mono, monoCount, frames);
                }
                else
                {
                    float scale = 1f / channels;
                    for (int f = 0; f < frames; f++)
                    {
                        float sum = 0;
                        int b = f * channels;
                        for (int c = 0; c < channels; c++) sum += raw[b + c];
                        mono[monoCount + f] = sum * scale;
                    }
                }
                monoCount += frames;

                if (resampleStep == 1.0)
                {
                    int consumed = 0;
                    while (consumed < monoCount)
                    {
                        int take = Math.Min(FrameSamples - frameCount, monoCount - consumed);
                        Array.Copy(mono, consumed, frameAcc, frameCount, take);
                        frameCount += take;
                        consumed += take;
                        if (frameCount >= FrameSamples)
                        {
                            frameCount = 0;
                            EmitFrame(frameAcc, pcmFrame);
                            if (!running) break;
                        }
                    }
                    if (consumed > 0)
                    {
                        int remain = monoCount - consumed;
                        if (remain > 0) Array.Copy(mono, consumed, mono, 0, remain);
                        monoCount = Math.Max(0, remain);
                    }
                }
                else
                {
                    // Linear interpolation is plenty for voice capture; avoids NAudio's zero-filling WDL provider.
                    while (resamplePos + 1.0 < monoCount)
                    {
                        int i = (int)resamplePos;
                        float frac = (float)(resamplePos - i);
                        float s = mono[i] + (mono[i + 1] - mono[i]) * frac;
                        resamplePos += resampleStep;
                        frameAcc[frameCount++] = s;
                        if (frameCount >= FrameSamples)
                        {
                            frameCount = 0;
                            EmitFrame(frameAcc, pcmFrame);
                            if (!running) break;
                        }
                    }
                }
            }
        }

        private void EmitFrame(float[] frameAcc, byte[] pcmFrame)
        {
            const int FrameSamples = FrameBytes / 2;

            // RNNoise works on 48 kHz mono float frames of 480 samples; our 20 ms frame is exactly 960.
            if (NoiseSuppression && !denoiseUnavailable)
            {
                if (denoiser == null)
                {
                    try
                    {
                        denoiser = new Denoiser();
                        AppLog.Info("AI 降噪已启用（RNNoise）。");
                    }
                    catch (Exception ex)
                    {
                        denoiseUnavailable = true;
                        AppLog.Warn("降噪组件初始化失败，将发送原始麦克风声音：" + ex.Message);
                    }
                }
                if (denoiser != null)
                {
                    try
                    {
                        denoiser.Denoise(frameAcc.AsSpan(), false);
                    }
                    catch (Exception ex)
                    {
                        denoiseUnavailable = true;
                        try { denoiser.Dispose(); } catch { }
                        denoiser = null;
                        AppLog.Warn("降噪处理异常，已回退为原始音频：" + ex.Message);
                    }
                }
            }

            for (int i = 0; i < FrameSamples; i++)
            {
                double v = frameAcc[i] * 32767.0;
                if (v > 32767) v = 32767;
                else if (v < -32768) v = -32768;
                short s = (short)Math.Round(v);
                pcmFrame[i * 2] = (byte)(s & 0xFF);
                pcmFrame[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
            }

            try { ProcessFrame(pcmFrame); }
            catch (Exception ex)
            {
                if (running) AppLog.Warn("语音处理异常：" + ex.Message);
            }
        }

        private void ProcessFrame(byte[] frame)
        {
            // 16-bit mono PCM -> RMS level
            int count = FrameBytes / 2;
            if (sampleScratch.Length < count) sampleScratch = new short[count];
            Buffer.BlockCopy(frame, 0, sampleScratch, 0, FrameBytes);

            double sumSquares = 0;
            for (int i = 0; i < count; i++)
            {
                double v = sampleScratch[i];
                sumSquares += v * v;
            }
            double rms = Math.Sqrt(sumSquares / count);
            double db = rms <= 1 ? -90 : 20 * Math.Log10(rms / 32768.0);
            float level = (float)Math.Max(0, Math.Min(1, (db + 60) / 60));

            var now = Stopwatch.GetTimestamp();
            if (db > VadThresholdDb && db > -70)
                lastVoiceTicks = now;

            bool vadTriggered = false;
            if (Mode == VoiceMode.VoiceActivation)
            {
                double elapsedMs = (now - lastVoiceTicks) * 1000.0 / Stopwatch.Frequency;
                vadTriggered = elapsedMs < VadHoldMs;
            }

            bool wantTransmit = !MicMuted && (Mode == VoiceMode.VoiceActivation ? vadTriggered : PttHeld);
            LastFrameTransmitted = wantTransmit;

            int fade;
            if (wantTransmit)
            {
                fadeCounter = Math.Min(5, fadeCounter + 1);
                fade = fadeCounter;
            }
            else if (MicMuted)
            {
                fadeCounter = 0;
                fade = 0;
            }
            else
            {
                fadeCounter = Math.Max(0, fadeCounter - 1);
                fade = fadeCounter; // fade-out tail, then silence
            }

            if (fade > 0)
            {
                double gain = MicGain * (fade / 5.0);
                if (Math.Abs(gain - 1.0) > 0.001)
                {
                    for (int i = 0; i < count; i++)
                    {
                        double v = sampleScratch[i] * gain;
                        if (v > 32767) v = 32767;
                        else if (v < -32768) v = -32768;
                        sampleScratch[i] = (short)v;
                    }
                    Buffer.BlockCopy(sampleScratch, 0, frame, 0, FrameBytes);
                }

                lock (encodeLock)
                {
                    if (encoder != null)
                        encoder.Write(frame, transmitMeta);
                }
            }

            // Throttle UI notifications to 20 Hz (or immediately when transmit state flips);
            // posting every 20 ms frame to the dispatcher is unnecessary for a level meter.
            if (lastNotifiedTransmit != wantTransmit || now - lastLevelNotifyTicks >= Stopwatch.Frequency / 20)
            {
                lastLevelNotifyTicks = now;
                lastNotifiedTransmit = wantTransmit;
                try { InputLevelChanged?.Invoke(level, wantTransmit); } catch { }
            }
        }

        /// <summary>Called by TSLib's receive pipeline with decoded 48 kHz 16-bit stereo PCM.</summary>
        private void PlayDecoded(ReadOnlySpan<byte> data, Meta meta)
        {
            int sender = 0;
            try { sender = meta?.In.Sender.Value ?? 0; } catch { }
            if (sender != 0) NotifySpeaker(sender);

            if (outputMuted || OutputVolume <= 0.001 || mixer == null) return;
            if (data.Length < 2) return;

            int usable = data.Length & ~1;
            SpeakerJitterBuffer buffer = senderBuffers.GetOrAdd(sender, _ => new SpeakerJitterBuffer(MaxSenderBufferBytes, MixFrameBytes));
            buffer.Write(data.Slice(0, usable));
        }

        /// <summary>Mixes one 20 ms stereo frame from all remote speakers into <paramref name="dest"/>.</summary>
        private void MixNextFrame(byte[] dest)
        {
            lock (mixGate)
            {
                int samples = MixFrameSamples;
                double volume = OutputVolume;
                if (outputMuted || volume <= 0.001)
                {
                    // Keep nothing queued while silent so unmuting starts with fresh audio.
                    ClearPlaybackBuffers();
                    Array.Clear(dest, 0, MixFrameBytes);
                    return;
                }

                Array.Clear(mixAccumScratch, 0, samples);
                foreach (var entry in senderBuffers)
                {
                    int got = entry.Value.Read(mixReadScratch, 0, MixFrameBytes);
                    if (got < 2) continue;
                    int count = got / 2;
                    for (int i = 0; i < count; i++)
                    {
                        short s = (short)(mixReadScratch[i * 2] | (mixReadScratch[i * 2 + 1] << 8));
                        mixAccumScratch[i] += s;
                    }
                }

                for (int i = 0; i < samples; i++)
                {
                    double scaled = VoiceMix.SoftClip(mixAccumScratch[i] * volume);
                    int v = (int)Math.Round(scaled);
                    if (v > 32767) v = 32767;
                    else if (v < -32768) v = -32768;
                    dest[i * 2] = (byte)(v & 0xFF);
                    dest[i * 2 + 1] = (byte)((v >> 8) & 0xFF);
                }

                var now = Stopwatch.GetTimestamp();
                if (now - lastSenderCleanupTicks > Stopwatch.Frequency)
                {
                    lastSenderCleanupTicks = now;
                    foreach (var entry in senderBuffers)
                    {
                        if (entry.Value.IsIdle(now, MixIdleKeepTicks))
                        {
                            ((ICollection<KeyValuePair<int, SpeakerJitterBuffer>>)senderBuffers).Remove(entry);
                        }
                    }
                }
            }
        }

        private void ClearPlaybackBuffers()
        {
            try { senderBuffers.Clear(); } catch { }
        }

        /// <summary>NAudio pull source that produces real-time mixed 48 kHz stereo frames.</summary>
        private sealed class VoiceMixerProvider : IWaveProvider
        {
            private readonly AudioEngine engine;
            private readonly byte[] frame = new byte[MixFrameBytes];
            private int framePos = MixFrameBytes;

            public VoiceMixerProvider(AudioEngine engine)
            {
                this.engine = engine;
            }

            public WaveFormat WaveFormat { get; } = new WaveFormat(SampleRate, 16, 2);

            public int Read(byte[] buffer, int offset, int count)
            {
                if (count <= 0) return 0;
                int written = 0;
                while (written < count)
                {
                    if (framePos >= MixFrameBytes)
                    {
                        try { engine.MixNextFrame(frame); }
                        catch { Array.Clear(frame, 0, MixFrameBytes); }
                        framePos = 0;
                    }
                    int take = Math.Min(MixFrameBytes - framePos, count - written);
                    Buffer.BlockCopy(frame, framePos, buffer, offset + written, take);
                    framePos += take;
                    written += take;
                }
                return written;
            }
        }

        private readonly ConcurrentDictionary<int, long> lastSpeakerNotify = new ConcurrentDictionary<int, long>();

        private void NotifySpeaker(int sender)
        {
            var now = Environment.TickCount;
            if (lastSpeakerNotify.TryGetValue(sender, out var last) && unchecked(now - last) < 450)
                return;
            lastSpeakerNotify[sender] = now;
            try { SpeakerActive?.Invoke(sender); } catch { }
        }

        private static string SafeDeviceName(MMDevice device)
        {
            try { return device.FriendlyName; } catch { return "未知设备"; }
        }

        /// <summary>
        /// Returns the system default endpoint for the given flow. If Windows has no explicit default
        /// (some virtual/remote audio setups), falls back to the first active endpoint for that flow.
        /// </summary>
        private static MMDevice OpenDefaultDevice(MMDeviceEnumerator enumerator, DataFlow flow)
        {
            try
            {
                var def = enumerator.GetDefaultAudioEndpoint(flow, Role.Multimedia);
                if (def != null) return def;
            }
            catch
            {
                // E_NOTIMPL is returned when no default endpoint is configured for the flow.
            }
            try
            {
                foreach (var candidate in enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active))
                {
                    if (candidate.State == DeviceState.Active) return candidate;
                    candidate.Dispose();
                }
            }
            catch
            {
                // Enumeration failure is reported as "no device" below.
            }
            return null;
        }

        /// <summary>Stops capture and playback but keeps the network pipeline attached.</summary>
        public void Stop()
        {
            lock (lifecycleLock)
            {
                running = false;
                fadeCounter = 0;
                LastFrameTransmitted = false;
                pttHeld = false;

                DisposeCapture();
                DisposeOutput();
            }
        }

        private void DisposeCapture()
        {
            try { if (capture != null) capture.DataAvailable -= OnCaptureDataAvailable; } catch { }
            try { if (capture != null) capture.RecordingStopped -= OnCaptureStopped; } catch { }
            try { captureSignal?.Set(); } catch { }
            try { capture?.StopRecording(); } catch { }
            try { capture?.Dispose(); } catch { }
            capture = null;
            captureBuffer = null;
            captureSamples = null;

            try { captureDevice?.Dispose(); } catch { }
            captureDevice = null;

            bool captureFinished = true;
            try { if (captureTask != null) captureFinished = captureTask.Wait(600); } catch { }
            captureTask = null;
            if (captureFinished)
            {
                try { denoiser?.Dispose(); } catch { }
                denoiser = null;
            }

            try { captureSignal?.Dispose(); } catch { }
            captureSignal = null;
        }

        private void DisposeOutput()
        {
            var o = output;
            output = null;
            if (o != null)
            {
                try { o.PlaybackStopped -= OnPlaybackStopped; } catch { }
                try { o.Stop(); } catch { }
                try { o.Dispose(); } catch { }
            }
            mixer = null;
            ClearPlaybackBuffers();
            try { outputDevice?.Dispose(); } catch { }
            outputDevice = null;
        }

        public void Dispose()
        {
            lock (lifecycleLock)
            {
                running = false;
                DisposeCapture();
                DisposeOutput();
                lock (encodeLock)
                {
                    try { if (client != null) client.OutStream = null; } catch { }
                    try { encoder?.Dispose(); } catch { }
                    encoder = null;
                    client = null;
                }
                try { decoderPipe?.Dispose(); } catch { }
                decoderPipe = null;
                playbackSink = null;
                packetReader = null;
            }
        }

        // ------------------------------------------------------------------ helper pipes

        /// <summary>Adapter so TSLib's decoder can push PCM straight into NAudio.</summary>
        private sealed class PlaybackSink : IAudioPassiveConsumer
        {
            private readonly AudioEngine engine;
            public PlaybackSink(AudioEngine engine) { this.engine = engine; }
            public bool Active => true;

            public void Write(Span<byte> data, Meta meta)
            {
                try
                {
                    if (data.Length == 0) return;
                    engine.PlayDecoded(data, meta);
                }
                catch
                {
                    // Never let a playback glitch kill the receive thread.
                }
            }
        }
    }
}




