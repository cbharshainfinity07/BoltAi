using System.IO;
using Serilog;
using Windows.Media.SpeechSynthesis;
using Windows.Storage.Streams;

namespace Bolt.Shell.Sense;

/// <summary>
/// Bolt's spoken replies, made by the text-to-speech voices built into Windows (the ones Narrator uses).
/// Nothing to download or bundle, no third-party licence, and every Windows 10/11 PC has at least one voice.
/// </summary>
public static class Speech
{
    public sealed record Voice(string Id, string Name, string Language);

    /// <summary>Voices installed on this PC (Settings → Time &amp; language → Speech adds more).</summary>
    public static IReadOnlyList<Voice> Voices()
    {
        try
        {
            return SpeechSynthesizer.AllVoices
                .Select(v => new Voice(v.Id, v.DisplayName.Replace("Microsoft ", ""), v.Language))
                .OrderBy(v => v.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(v => v.Language).ThenBy(v => v.Name).ToList();
        }
        catch (Exception ex) { Log.Warning(ex, "Speech: couldn't list voices"); return []; }
    }

    /// <summary>Bolt's default Windows voice: Zira (US English, on most Windows PCs); Windows' own default if it isn't installed.</summary>
    public const string DefaultName = "Zira";
    /// <summary>Passed as a voice id: Zira / Windows' default (used when the natural voice can't speak).</summary>
    public const string WindowsDefault = "windows:default";

    // ---- natural voices (Kokoro, made and played by the voice agent: agent/natural_voice.py)
    public const string NaturalPrefix = "natural:";
    /// <summary>The default reply voice when natural voices are installed.</summary>
    public const string NaturalDefault = "af_heart";

    /// <summary>The natural voice to use for a Settings voice id, or null for a Windows voice. "" (default) = Heart when installed.</summary>
    public static string? Natural(string voiceId, IReadOnlyCollection<string> installed)
    {
        string? name = voiceId.Length == 0 ? NaturalDefault
                     : voiceId.StartsWith(NaturalPrefix, StringComparison.Ordinal) ? voiceId[NaturalPrefix.Length..] : null;
        return name is not null && installed.Contains(name) ? name : null;
    }

    /// <summary>Natural voices installed on disk (agent/models/kokoro/voices/*.bin), for Settings.</summary>
    public static IReadOnlyList<Voice> NaturalVoices()
    {
        if (VoiceAgent.AgentDir() is not { } dir) return [];
        var d = Path.Combine(dir, "models", "kokoro", "voices");
        if (!Directory.Exists(d) || !File.Exists(Path.Combine(dir, "models", "kokoro", "model_quantized.onnx"))) return [];
        return Directory.GetFiles(d, "*.bin").Select(Path.GetFileNameWithoutExtension).OfType<string>()
            .OrderBy(n => n == NaturalDefault ? 0 : 1).ThenBy(n => n)
            .Select(n => new Voice(NaturalPrefix + n, NaturalLabel(n), n.StartsWith('b') ? "en-GB" : "en-US")).ToList();
    }

    /// <summary>"af_heart" → "Heart"; "am_michael" → "Michael".</summary>
    public static string NaturalLabel(string n)
    {
        var s = n.Contains('_') ? n[(n.IndexOf('_') + 1)..] : n;
        return s.Length == 0 ? n : char.ToUpperInvariant(s[0]) + s[1..];
    }

    /// <summary>The sentence as a WAV file in memory (16-bit PCM). Empty id or an uninstalled voice = <see cref="DefaultName"/>.</summary>
    public static async Task<byte[]?> WavAsync(string text, string? voiceId)
    {
        try
        {
            using var synth = new SpeechSynthesizer();
            var all = SpeechSynthesizer.AllVoices;
            if (all.Count == 0) { Log.Warning("Speech: no Windows voices installed, replies stay silent"); return null; }
            // The chosen voice; else Zira; else any English voice (replies are English text); else Windows' default.
            var v = all.FirstOrDefault(x => !string.IsNullOrEmpty(voiceId) && x.Id == voiceId)
                    ?? all.FirstOrDefault(x => x.DisplayName.Contains(DefaultName, StringComparison.OrdinalIgnoreCase))
                    ?? all.FirstOrDefault(x => x.Language.StartsWith("en", StringComparison.OrdinalIgnoreCase));
            if (v is not null) synth.Voice = v;
            using var stream = await synth.SynthesizeTextToStreamAsync(text);
            using var reader = new DataReader(stream.GetInputStreamAt(0));
            uint n = await reader.LoadAsync((uint)stream.Size);
            var bytes = new byte[n];
            reader.ReadBytes(bytes);
            return bytes;
        }
        catch (Exception ex) { Log.Warning(ex, "Speech: couldn't make the reply"); return null; }
    }
}
