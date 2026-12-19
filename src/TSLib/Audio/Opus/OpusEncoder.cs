// Managed Opus wrapper for TSLib, backed by the pure-C# Concentus codec.
// Original TSLib wrapper (C) 2012 John Carruthers, MIT license.
// Using a managed codec removes the native libopus.dll dependency so the
// client ships without any extra native codec DLL or architecture issue.

using System;
using System.Runtime.InteropServices;
using Concentus;
using Concentus.Enums;

namespace TSLib.Audio.Opus
{
	/// <summary>Opus encoder wrapper with the same public surface as TSLib's original native wrapper.</summary>
	public sealed class OpusEncoder : IDisposable
	{
		public static OpusEncoder Create(int inputSamplingRate, int inputChannels, Application application)
		{
			if (inputSamplingRate != 8000 && inputSamplingRate != 12000 && inputSamplingRate != 16000
				&& inputSamplingRate != 24000 && inputSamplingRate != 48000)
				throw new ArgumentOutOfRangeException(nameof(inputSamplingRate));
			if (inputChannels != 1 && inputChannels != 2)
				throw new ArgumentOutOfRangeException(nameof(inputChannels));

			var codec = OpusCodecFactory.CreateEncoder(inputSamplingRate, inputChannels, (OpusApplication)(int)application);
			return new OpusEncoder(codec, inputSamplingRate, inputChannels, application);
		}

		private readonly IOpusEncoder encoder;
		private bool disposed;

		private OpusEncoder(IOpusEncoder encoder, int inputSamplingRate, int inputChannels, Application application)
		{
			this.encoder = encoder;
			InputSamplingRate = inputSamplingRate;
			InputChannels = inputChannels;
			Application = application;
		}

		/// <summary>Encodes 16-bit PCM into an Opus packet. <paramref name="sampleLength"/> is kept for API compatibility.</summary>
		public Span<byte> Encode(ReadOnlySpan<byte> inputPcmSamples, int sampleLength, Span<byte> outputEncodedBuffer)
		{
			if (disposed)
				throw new ObjectDisposedException(nameof(OpusEncoder));

			int frames = FrameCount(inputPcmSamples.Length);
			if (frames <= 0)
				return Span<byte>.Empty;

			var pcm = MemoryMarshal.Cast<byte, short>(inputPcmSamples);
			int encodedLength = encoder.Encode(pcm, frames, outputEncodedBuffer, outputEncodedBuffer.Length);
			if (encodedLength < 0)
				throw new Exception("Encoding failed - " + (Errors)encodedLength);
			return outputEncodedBuffer.Slice(0, encodedLength);
		}

		public int FrameCount(int bufferSize)
		{
			const int bitrate = 16;
			int bytesPerSample = (bitrate / 8) * InputChannels;
			return bufferSize / bytesPerSample;
		}

		public int FrameByteCount(int frameCount)
		{
			const int bitrate = 16;
			int bytesPerSample = (bitrate / 8) * InputChannels;
			return frameCount * bytesPerSample;
		}

		public int InputSamplingRate { get; }
		public int InputChannels { get; }
		public Application Application { get; }

		public int Bitrate
		{
			get
			{
				if (disposed) throw new ObjectDisposedException(nameof(OpusEncoder));
				return encoder.Bitrate;
			}
			set
			{
				if (disposed) throw new ObjectDisposedException(nameof(OpusEncoder));
				encoder.Bitrate = value;
			}
		}

		public bool ForwardErrorCorrection { get; set; }

		~OpusEncoder()
		{
			Dispose();
		}

		public void Dispose()
		{
			if (disposed)
				return;
			GC.SuppressFinalize(this);
			disposed = true;
		}
	}
}