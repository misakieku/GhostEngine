using Ghost.Core;

namespace Ghost.AssetForge.Core.Bakers;

public sealed class AudioBakeSettings : IBakeSettings
{
    public const int VERSION = 1;

    public int Version { get; set; } = VERSION;
    public AudioLoadMode LoadMode { get; set; } = AudioLoadMode.Sample;
    public AudioBus DefaultBus { get; set; } = AudioBus.SFX;
    public uint LoopStartSamples { get; set; }
    public uint LoopEndSamples { get; set; }
}
