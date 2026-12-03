using System.Buffers.Binary;
using System.IO.Compression;

namespace OpenGoTo.Core.DarkSky;

/// <summary>
/// How much artificial light brightens the night sky overhead, anywhere from 85°N to 60°S: the World Atlas
/// of Artificial Night Sky Brightness (Falchi et al. 2016, CC BY-NC 4.0), averaged to 2-arcminute cells
/// (Data/skyglow.bin, made by tools/build_skyglow.py). The rows are compressed in bands; a lookup inflates
/// only the band it needs, so the whole map never sits in memory.
/// </summary>
public sealed class SkyglowAtlas
{
    private static readonly Lazy<SkyglowAtlas?> Embedded = new(LoadEmbedded);

    private readonly byte[] _file;
    private readonly int _width, _height, _bandRows;
    private readonly double _westLon, _northLat, _cellDeg, _floor, _stepsPerDecade;
    private readonly long[] _offsets;
    private readonly object _gate = new();
    private int _cachedBand = -1;
    private byte[]? _cachedRows;

    private SkyglowAtlas(byte[] file)
    {
        _file = file;
        var s = file.AsSpan();
        if (!s[..8].SequenceEqual("OGSKYGLW"u8) || BinaryPrimitives.ReadInt32LittleEndian(s[8..]) != 1)
            throw new InvalidDataException("Not a skyglow map.");
        _width = BinaryPrimitives.ReadInt32LittleEndian(s[12..]);
        _height = BinaryPrimitives.ReadInt32LittleEndian(s[16..]);
        _bandRows = BinaryPrimitives.ReadInt32LittleEndian(s[20..]);
        _westLon = BinaryPrimitives.ReadDoubleLittleEndian(s[24..]);
        _northLat = BinaryPrimitives.ReadDoubleLittleEndian(s[32..]);
        _cellDeg = BinaryPrimitives.ReadDoubleLittleEndian(s[40..]);
        _floor = BinaryPrimitives.ReadDoubleLittleEndian(s[48..]);
        _stepsPerDecade = BinaryPrimitives.ReadDoubleLittleEndian(s[56..]);
        int bands = BinaryPrimitives.ReadInt32LittleEndian(s[64..]);
        _offsets = new long[bands + 1];
        for (int i = 0; i <= bands; i++)
            _offsets[i] = BinaryPrimitives.ReadInt64LittleEndian(s[(68 + 8 * i)..]);
    }

    /// <summary>The map built into the app; null if it is missing.</summary>
    public static SkyglowAtlas? Default => Embedded.Value;

    /// <summary>The map's southern edge: there is no data further south.</summary>
    public double SouthLat => _northLat - _height * _cellDeg;

    public static SkyglowAtlas Load(Stream stream)
    {
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return new SkyglowAtlas(ms.ToArray());
    }

    private static SkyglowAtlas? LoadEmbedded()
    {
        var asm = typeof(SkyglowAtlas).Assembly;
        string? name = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("skyglow.bin", StringComparison.Ordinal));
        if (name is null) return null;
        using var stream = asm.GetManifestResourceStream(name)!;
        return Load(stream);
    }

    /// <summary>
    /// The artificial brightness of the sky overhead (mcd/m²), blended between the four nearest cells;
    /// null outside the map (south of 60°S or north of 85°N).
    /// </summary>
    public double? ArtificialMcd(double latDeg, double lonDeg)
    {
        double y = (_northLat - latDeg) / _cellDeg - 0.5;
        double x = (WrapLongitude(lonDeg) - _westLon) / _cellDeg - 0.5;
        if (y < -0.5 || y > _height - 0.5) return null;
        int y0 = (int)Math.Floor(y), x0 = (int)Math.Floor(x);
        double fy = y - y0, fx = x - x0;
        double v00 = Cell(y0, x0), v01 = Cell(y0, x0 + 1), v10 = Cell(y0 + 1, x0), v11 = Cell(y0 + 1, x0 + 1);
        return (v00 * (1 - fx) + v01 * fx) * (1 - fy) + (v10 * (1 - fx) + v11 * fx) * fy;
    }

    private static double WrapLongitude(double lon) => ((lon + 180) % 360 + 360) % 360 - 180;

    private double Cell(int row, int col)
    {
        row = Math.Clamp(row, 0, _height - 1);
        col = ((col % _width) + _width) % _width; // wraps around at the date line
        byte q;
        lock (_gate)
        {
            int band = row / _bandRows;
            if (band != _cachedBand) Inflate(band);
            q = _cachedRows![(row - band * _bandRows) * _width + col];
        }
        return q == 0 ? 0 : _floor * Math.Pow(10, (q - 1) / _stepsPerDecade);
    }

    private void Inflate(int band)
    {
        int rows = Math.Min(_bandRows, _height - band * _bandRows);
        var buffer = new byte[rows * _width];
        using (var z = new ZLibStream(new MemoryStream(_file, (int)_offsets[band], (int)(_offsets[band + 1] - _offsets[band])), CompressionMode.Decompress))
            z.ReadExactly(buffer);
        // Undo the build's filter: each cell was stored as the difference from the one to its left.
        for (int r = 0; r < rows; r++)
        {
            int start = r * _width;
            for (int c = 1; c < _width; c++)
                buffer[start + c] = (byte)(buffer[start + c] + buffer[start + c - 1]);
        }
        _cachedRows = buffer;
        _cachedBand = band;
    }
}
