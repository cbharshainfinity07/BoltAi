namespace Bolt.Shell.Core;

/// <summary>Loudness 0..1 of the microphone while Bolt listens, or of Bolt's voice while it speaks (read every frame).</summary>
public static class VoiceLevel
{
    static float _v;
    public static float Value { get => Volatile.Read(ref _v); set => Volatile.Write(ref _v, Math.Clamp(value, 0, 1)); }
}
