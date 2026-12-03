using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenGoTo.Core.DarkSky;

/// <summary>What the phone recorded with a picture of the sky.</summary>
public sealed record SkyCaptureInfo
{
    public int Width { get; init; }
    public int Height { get; init; }

    /// <summary>How many video frames were averaged.</summary>
    public int Frames { get; init; }

    /// <summary>Where the camera pointed, by the phone's motion sensors (true azimuth); null if unknown.</summary>
    public double? LookAltDeg { get; init; }
    public double? LookAzDeg { get; init; }

    /// <summary>How far the picture's up is turned from the way up the sky (clockwise, degrees), by the sensors.</summary>
    public double? RollDeg { get; init; }

    /// <summary>The picture's long side in degrees, as set for the camera overlay (a guess the analysis checks).</summary>
    public double FovDeg { get; init; } = 64;

    /// <summary>How far the camera moved while the frames were taken (degrees), if the sensors could tell.</summary>
    public double? MotionDeg { get; init; }

    /// <summary>The exposure of each frame, when the browser lets the page set it.</summary>
    public double? ExposureMs { get; init; }

    /// <summary>When it was taken (the server's clock, set on arrival).</summary>
    public DateTime Utc { get; init; }

    /// <summary>The camera's settings and abilities as the browser reported them, kept for tuning.</summary>
    public JsonElement? Camera { get; init; }

    public string? Browser { get; init; }
}

/// <summary>
/// A picture of the sky from the phone: the average of a few seconds of video frames, as linear light (the
/// green channel, the closest to the eye's and a star catalogue's V band, with the video's sRGB encoding
/// undone), and for each pixel how many frames it was saturated in.
/// <para>
/// The phone sends it as: an int32 (little-endian) byte length of the JSON <see cref="SkyCaptureInfo"/>, that
/// JSON, then Width × Height float32 (little-endian, row by row from the top left), then Width × Height bytes
/// of saturated-frame counts.
/// </para>
/// </summary>
public sealed class SkyCapture
{
    public const int MaxPixels = 4096 * 3072;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public SkyCapture(SkyCaptureInfo info, float[] mean, byte[] saturated)
    {
        long pixels = (long)info.Width * info.Height;
        if (info.Width < 64 || info.Height < 64 || pixels > MaxPixels)
            throw new InvalidDataException("The picture's size is out of range.");
        if (info.Frames is < 1 or > 255) throw new InvalidDataException("The frame count is out of range.");
        if (mean.Length != pixels || saturated.Length != pixels) throw new InvalidDataException("The picture's data doesn't match its size.");
        Info = info;
        Mean = mean;
        Saturated = saturated;
    }

    public SkyCaptureInfo Info { get; }
    public float[] Mean { get; }
    public byte[] Saturated { get; }

    public SkyCapture With(SkyCaptureInfo info) => new(info, Mean, Saturated);

    public static SkyCapture Parse(ReadOnlySpan<byte> data)
    {
        if (data.Length < 4) throw new InvalidDataException("No picture.");
        int jsonLength = BinaryPrimitives.ReadInt32LittleEndian(data);
        if (jsonLength is <= 0 or > 1 << 20 || data.Length < 4 + jsonLength) throw new InvalidDataException("A broken picture header.");
        SkyCaptureInfo info;
        try { info = JsonSerializer.Deserialize<SkyCaptureInfo>(data.Slice(4, jsonLength), Json) ?? throw new InvalidDataException("No picture header."); }
        catch (JsonException e) { throw new InvalidDataException("A broken picture header.", e); }
        long pixels = (long)info.Width * info.Height;
        if (info.Width <= 0 || info.Height <= 0 || pixels > MaxPixels || data.Length != 4 + jsonLength + pixels * 5)
            throw new InvalidDataException("The picture's data doesn't match its size.");
        var body = data[(4 + jsonLength)..];
        var mean = new float[pixels];
        for (int i = 0; i < mean.Length; i++)
        {
            float v = BinaryPrimitives.ReadSingleLittleEndian(body[(4 * i)..]);
            mean[i] = float.IsFinite(v) && v > 0 ? Math.Min(v, 1) : 0;
        }
        return new SkyCapture(info, mean, body[(int)(pixels * 4)..].ToArray());
    }

    public byte[] ToBytes()
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(Info, Json);
        var bytes = new byte[4 + json.Length + Mean.Length * 5];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, json.Length);
        json.CopyTo(bytes, 4);
        var body = bytes.AsSpan(4 + json.Length);
        for (int i = 0; i < Mean.Length; i++) BinaryPrimitives.WriteSingleLittleEndian(body[(4 * i)..], Mean[i]);
        Saturated.CopyTo(body[(Mean.Length * 4)..]);
        return bytes;
    }
}

/// <summary>The sRGB transfer curve that phone video is encoded with.</summary>
public static class Srgb
{
    /// <summary>Encoded value (0-1) to linear light (0-1).</summary>
    public static double Decode(double c) => c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);

    /// <summary>Linear light (0-1) to the encoded value (0-1).</summary>
    public static double Encode(double l) => l <= 0.0031308 ? l * 12.92 : 1.055 * Math.Pow(l, 1 / 2.4) - 0.055;
}

/// <summary>
/// Keeps the last few pictures of the sky and what was measured from them (in a sky-captures folder next to
/// the telescope's settings), so the analysis can be checked and tuned against real skies later.
/// </summary>
public static class SkyCaptureStore
{
    public const int Keep = 30;

    /// <summary>Saves the picture (.bin, as the phone sent it) and the reading (.json) in <paramref name="folder"/>; returns the base name.</summary>
    public static string Save(SkyCapture capture, CameraSkyReading reading, string folder)
    {
        Directory.CreateDirectory(folder);
        string name = $"sky-{capture.Info.Utc:yyyyMMdd-HHmmss}";
        File.WriteAllBytes(Path.Combine(folder, name + ".bin"), capture.ToBytes());
        File.WriteAllText(Path.Combine(folder, name + ".json"), JsonSerializer.Serialize(new { capture.Info, reading }, new JsonSerializerOptions(SkyCapture.Json) { WriteIndented = true }));
        foreach (var old in Directory.GetFiles(folder, "sky-*.bin").OrderByDescending(f => f, StringComparer.Ordinal).Skip(Keep))
        {
            File.Delete(old);
            File.Delete(Path.ChangeExtension(old, ".json"));
        }
        return name;
    }
}
