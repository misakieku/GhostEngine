using Ghost.Core;
using Ghost.Engine.Audio;
using Ghost.Engine.Audio.Backend;
using Ghost.Engine.Streaming;
using Misaki.HighPerformance.Mathematics;
using System.Buffers.Binary;

namespace Ghost.Editor.Test;

[TestClass]
public class MiniaudioBackendTests
{
    private static byte[] CreateTestWavBytes(int sampleRate = 48000, int durationMs = 250, short channels = 1)
    {
        var frameCount = sampleRate * durationMs / 1000;
        var dataSize = frameCount * channels * sizeof(short);
        var bytes = new byte[44 + dataSize];
        var span = bytes.AsSpan();

        "RIFF"u8.CopyTo(span[..4]);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..8], 36 + dataSize);
        "WAVE"u8.CopyTo(span[8..12]);
        "fmt "u8.CopyTo(span[12..16]);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..20], 16);
        BinaryPrimitives.WriteInt16LittleEndian(span[20..22], 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(span[22..24], channels);
        BinaryPrimitives.WriteInt32LittleEndian(span[24..28], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..32], sampleRate * channels * sizeof(short));
        BinaryPrimitives.WriteInt16LittleEndian(span[32..34], (short)(channels * sizeof(short)));
        BinaryPrimitives.WriteInt16LittleEndian(span[34..36], 16);
        "data"u8.CopyTo(span[36..40]);
        BinaryPrimitives.WriteInt32LittleEndian(span[40..44], dataSize);

        for (var i = 0; i < frameCount; i++)
        {
            var sample = (short)(MathF.Sin(2.0f * MathF.PI * 440.0f * i / sampleRate) * 16000.0f);
            for (var c = 0; c < channels; c++)
            {
                BinaryPrimitives.WriteInt16LittleEndian(span.Slice(44 + (i * channels + c) * 2, 2), sample);
            }
        }

        return bytes;
    }

    [TestMethod]
    public unsafe void MiniaudioBackend_HeadlessPlaybackBusDspAndLifecycle_WorkCleanly()
    {
        var wav = CreateTestWavBytes();
        using var store = new AudioAssetStore(8);
        fixed (byte* pWav = wav)
        {
            var payload = AssetPayload.FromMappedMemory(pWav, wav.Length);
            var clipData = new AudioClipData
            {
                assetId = Guid.NewGuid(),
                header = new AudioContentHeader
                {
                    loadMode = AudioLoadMode.Sample,
                    defaultBus = AudioBus.SFX,
                    channels = 1,
                    bitDepth = 16,
                    sampleRate = 48000,
                    durationSeconds = 0.25f,
                    dataOffset = 0,
                    dataSize = wav.Length,
                },
                contentVersion = 1,
                payload = payload,
            };

            var clipHandle = store.RegisterClip(ref clipData);
            var config = AudioConfig.Default;
            using var backend = new MiniaudioBackend(in config, store, pageReader: null, onLazyVoiceFinished: null, noDevice: true);

            var initRes = backend.Initialize();
            Assert.IsTrue(initRes.IsSuccess, initRes.Message);
            Assert.IsTrue(backend.IsInitialized);

            backend.SetBusVolume(AudioBus.SFX, 0.75f);
            Assert.AreEqual(0.75f, backend.GetBusVolume(AudioBus.SFX), 0.001f);
            backend.SetBusMuted(AudioBus.Music, true);
            Assert.IsTrue(backend.IsBusMuted(AudioBus.Music));
            backend.SetBusEq(AudioBus.SFX, new AudioBusEq { lowGainDb = 3.0f, midGainDb = -1.5f, highGainDb = 2.0f, lowCrossoverHz = 400.0f, highCrossoverHz = 4000.0f });
            backend.SetBusLowPass(AudioBus.SFX, 3200.0f);
            backend.SetListenerTransform(float3.zero, new float3(0, 0, 1), new float3(0, 1, 0));

            var desc = AudioPlayDesc.Default3D(new float3(2, 0, 5), minDistance: 1.0f, maxDistance: 25.0f, bus: AudioBus.SFX);
            desc.loop = true;
            Assert.IsTrue(store.TryGetClipSnapshot(clipHandle, out var snap) && snap.IsLoaded, $"Clip not loaded: valid={snap.payload.IsValid} magic=0x{snap.header.magic:X8}");
            var voice = backend.Play(clipHandle, in desc);
            Assert.IsFalse(voice.IsInvalid, $"Play returned invalid for clip {clipHandle}");
            Assert.IsTrue(backend.IsPlaying(voice));

            Assert.IsTrue(backend.TryGetClipLength(clipHandle, out var clipLen));
            Assert.AreEqual(0.25f, clipLen, 0.02f);

            backend.SetVolume(voice, 0.5f);
            backend.SetPitch(voice, 1.25f);
            backend.SetTransform(voice, new float3(3, 1, 4));
            backend.SetVoiceLowPass(voice, 1800.0f);
            backend.SetPaused(voice, true);
            Assert.AreEqual(AudioVoiceState.Paused, backend.GetVoiceState(voice));
            backend.SetPaused(voice, false);
            Assert.AreEqual(AudioVoiceState.Playing, backend.GetVoiceState(voice));

            backend.Update(0.016f);
            backend.ClearVoiceLowPass(voice);
            backend.ClearBusLowPass(AudioBus.SFX);
            backend.ClearBusEq(AudioBus.SFX);

            backend.Stop(voice);
            Assert.AreEqual(AudioVoiceState.Stopped, backend.GetVoiceState(voice));

            store.ReleaseClip(clipHandle);
        }
    }
}
