// Managed Opus decoder wrapper for TSLib, backed by the pure-C# Concentus codec.
// Original TSLib wrapper (C) 2012 John Carruthers, MIT license.

using System;
using System.Runtime.InteropServices;
using Concentus;

namespace TSLib.Audio.Opus
{
	/// <summary>Opus audio decoder with the same public surface as TSLib's original native wrapper.</summary>
	public sealed class OpusDecoder : IDisposable
	{
		public static OpusDecoder Create(int outputSampleRate, int outputChannels)
		{
			if (outputSampleRate != 8000 && outputSampleRate != 12000 && outputSampleRate != 16000
				&& outputSampleRate != 24000 && outputSampleRate != 48000)
				throw new ArgumentOutOfRangeException(nameof(outputSampleRate));
			if (outputChannels != 1 && outputChannels != 2)
				throw new ArgumentOutOfRangeException(nameof(outputChannels));

			var codec = OpusCodecFactory.CreateDecoder(outputSampleRate, outputChannels);
			return new OpusDecoder(codec, outputSampleRate, outputChannels);
		}

		private IOpusDecoder? decoder;
		private readonly int outputSamplingRate;
		private readonly int outputChannels;
		private bool disposed;

		private OpusDecoder(IOpusDecoder decoder, int outputSamplingRate, int outputChannels)
		{
			this.decoder = decoder;
			this.outputSamplingRate = outputSamplingRate;
			this.outputChannels = outputChannels;
			OutputSamplingRate = outputSamplingRate;
			OutputChannels = outputChannels;
		}

		/// <summary>Decodes an Opus packet into 16-bit PCM samples.</summary>
		public Span<byte> Decode(Span<byte> inputOpusData, Span<byte> outputDecodedBuffer)
		{
			if (disposed || decoder is null || inputOpusData.Length == 0)
				return Span<byte>.Empty;

			int frameSize = FrameCount(outputDecodedBuffer.Length);
			if (frameSize <= 0)
				return Span<byte>.Empty;

			try
			{
				var output = MemoryMarshal.Cast<byte, short>(outputDecodedBuffer);
				int length = decoder.Decode(inputOpusData, output, frameSize, ForwardErrorCorrection);
				if (length <= 0)
				{
					if (length < 0)
						ResetDecoder();
					return Span<byte>.Empty;
				}

				var decodedLength = length * 2 * OutputChannels;
				if (decodedLength > outputDecodedBuffer.Length)
					decodedLength = outputDecodedBuffer.Length;
				return outputDecodedBuffer.Slice(0, decodedLength);
			}
			catch (Exception)
			{
				// Decoding runs on TSLib's socket thread. A malformed, truncated or unusual Opus packet
				// (or a desynchronised decoder state) must never be allowed to tear down the process:
				// drop this frame, rebuild the decoder and keep the connection alive.
				ResetDecoder();
				return Span<byte>.Empty;
			}
		}

		private void ResetDecoder()
		{
			try
			{
				decoder = OpusCodecFactory.CreateDecoder(outputSamplingRate, outputChannels);
			}
			catch
			{
				decoder = null;
			}
		}

		public int FrameCount(int bufferSize)
		{
			const int bitrate = 16;
			int bytesPerSample = (bitrate / 8) * OutputChannels;
			return bufferSize / bytesPerSample;
		}

		public int OutputSamplingRate { get; }
		public int OutputChannels { get; }
		public bool ForwardErrorCorrection { get; set; }

		~OpusDecoder()
		{
			Dispose();
		}

		public void Dispose()
		{
			if (disposed)
				return;
			GC.SuppressFinalize(this);
			disposed = true;
			decoder = null;
		}
	}
}