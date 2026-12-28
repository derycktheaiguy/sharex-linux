// ShareX Linux: PipeWire device lists in place of the Windows MMDevice API. GPL-3.0-or-later.
using System.Text.Json;

namespace ShareX.ScreenRecordingLib;

/// <summary>An audio device. Id is its PipeWire node name and can be passed to RecordingOptions.MicrophoneDeviceId or SystemAudioDeviceId.</summary>
public sealed record AudioCaptureDevice(string Id, string Name);

/// <summary>Reads the PipeWire object list. No stream is opened, so no microphone is activated.</summary>
public static class AudioCaptureDevices
{
    /// <summary>Lists microphones and other audio inputs.</summary>
    public static IReadOnlyList<AudioCaptureDevice> GetMicrophones() => Parse(Dump(), "Audio/Source");

    /// <summary>Lists audio outputs whose monitor can be recorded.</summary>
    public static IReadOnlyList<AudioCaptureDevice> GetSystemAudioDevices() => Parse(Dump(), "Audio/Sink");

    public static AudioCaptureDevice? GetDefaultSystemAudioDevice() => ParseDefault(Dump(), "Audio/Sink", "default.audio.sink");

    public static AudioCaptureDevice? GetDefaultMicrophone() => ParseDefault(Dump(), "Audio/Source", "default.audio.source");

    private static string Dump() => ToolProcess.Capture("pw-dump", ["--no-colors"], TimeSpan.FromSeconds(3)) ?? "";

    internal static IReadOnlyList<AudioCaptureDevice> Parse(string json, string mediaClass)
    {
        List<AudioCaptureDevice> devices = [];
        foreach (JsonElement item in Objects(json))
        {
            if (!TryGet(item, out JsonElement props, "info", "props") || Text(props, "media.class") is not string type) continue;
            // Audio/Source/Virtual covers noise suppression filters. Audio/Duplex devices can play and record.
            if (type != mediaClass && type != mediaClass + "/Virtual" && type != "Audio/Duplex") continue;
            if (Text(props, "node.name") is not string id || id.Length == 0) continue;
            string name = Text(props, "node.description") ?? Text(props, "node.nick") ?? id;
            if (devices.All(device => device.Id != id)) devices.Add(new(id, name));
        }
        return devices;
    }

    internal static AudioCaptureDevice? ParseDefault(string json, string mediaClass, string key)
    {
        foreach (JsonElement item in Objects(json))
        {
            if (!item.TryGetProperty("metadata", out JsonElement metadata) || metadata.ValueKind != JsonValueKind.Array) continue;
            foreach (JsonElement entry in metadata.EnumerateArray())
            {
                if (Text(entry, "key") == key && TryGet(entry, out JsonElement value, "value") && Text(value, "name") is string id)
                    return Parse(json, mediaClass).FirstOrDefault(device => device.Id == id);
            }
        }
        return null;
    }

    private static List<JsonElement> Objects(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Array
                ? document.RootElement.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object).Select(item => item.Clone()).ToList() : [];
        }
        catch (JsonException) { return []; }
    }

    private static bool TryGet(JsonElement element, out JsonElement value, params string[] path)
    {
        value = element;
        foreach (string name in path)
            if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(name, out value)) return false;
        return value.ValueKind == JsonValueKind.Object;
    }

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
