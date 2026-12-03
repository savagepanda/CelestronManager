using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;

namespace OpenGoTo.Core.DarkSky;

/// <summary>
/// How much artificial light brightens the night sky overhead, anywhere from 85°N to 60°S: the World Atlas
/// of Artificial Night Sky Brightness (Falchi et al. 2016, CC BY-NC 4.0), in Data/skyglow.bin, made by
/// tools/build_skyglow.py. The map is 2-arcminute cells everywhere, plus the atlas's own 30-arcsecond cells
/// in and around towns and cities, where the sky changes too fast for the coarse cells. The rows are
/// compressed in bands; a lookup inflates only the bands it needs, so the whole map never sits in memory.
/// </summary>
public sealed class SkyglowAtlas
{
    private const int CachedBands = 4;

    private static readonly Lazy<SkyglowAtlas?> Embedded = new(LoadEmbedded);

    private readonly byte[] _file;
    private readonly int _width, _height, _bandRows, _bands, _factor, _bitmapRowBytes;
    private readonly double _westLon, _northLat, _cellDeg, _floor, _stepsPerDecade;
    private readonly long[] _offsets;
    private readonly object _gate = new();
    private readonly Dictionary<int, byte[]> _coarse = new();
    private readonly Dictionary<int, Detail> _detail = new();

    /// <summary>One band's 30" cells: which blocks have them, where each block's are, and the cells.</summary>
    private sealed record Detail(byte[] Bitmap, int[] RankBefore, byte[] Cells);

    private SkyglowAtlas(byte[] file)
    {
        _file = file;
        var s = file.AsSpan();
        if (!s[..8].SequenceEqual("OGSKYGLW"u8) || BinaryPrimitives.ReadInt32LittleEndian(s[8..]) != 2)
            throw new InvalidDataException("Not a skyglow map, or one from an older build.");
        _width = BinaryPrimitives.ReadInt32LittleEndian(s[12..]);
        _height = BinaryPrimitives.ReadInt32LittleEndian(s[16..]);
        _bandRows = BinaryPrimitives.ReadInt32LittleEndian(s[20..]);
        _westLon = BinaryPrimitives.ReadDoubleLittleEndian(s[24..]);
        _northLat = BinaryPrimitives.ReadDoubleLittleEndian(s[32..]);
        _cellDeg = BinaryPrimitives.ReadDoubleLittleEndian(s[40..]);
        _floor = BinaryPrimitives.ReadDoubleLittleEndian(s[48..]);
        _stepsPerDecade = BinaryPrimitives.ReadDoubleLittleEndian(s[56..]);
        _bands = BinaryPrimitives.ReadInt32LittleEndian(s[64..]);
        _factor = BinaryPrimitives.ReadInt32LittleEndian(s[68..]);
        _bitmapRowBytes = (_width + 7) / 8;
        _offsets = new long[2 * _bands + 1];
        for (int i = 0; i < _offsets.Length; i++)
            _offsets[i] = BinaryPrimitives.ReadInt64LittleEndian(s[(72 + 8 * i)..]);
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
    /// The artificial brightness of the sky overhead (mcd/m²), blended between the four nearest cells (the
    /// 30" cells where the map has them); null outside the map (south of 60°S or north of 85°N).
    /// </summary>
    public double? ArtificialMcd(double latDeg, double lonDeg)
    {
        double down = (_northLat - latDeg) / _cellDeg;        // in coarse cells from the north edge
        double across = (WrapLongitude(lonDeg) - _westLon) / _cellDeg;
        if (down < 0 || down > _height) return null;
        lock (_gate)
        {
            int row = Math.Min((int)down, _height - 1), col = Wrap((int)Math.Floor(across));
            if (DetailByte(row, col) is null) return CoarseBlend(down - 0.5, across - 0.5);
            // In a block with 30" cells: blend the four nearest of those (a neighbour without them gets
            // what the coarse cells give at its centre, so the two levels meet without a step).
            double y = down * _factor - 0.5, x = across * _factor - 0.5;
            int y0 = (int)Math.Floor(y), x0 = (int)Math.Floor(x);
            double fy = y - y0, fx = x - x0;
            return (Fine(y0, x0) * (1 - fx) + Fine(y0, x0 + 1) * fx) * (1 - fy)
                   + (Fine(y0 + 1, x0) * (1 - fx) + Fine(y0 + 1, x0 + 1) * fx) * fy;
        }
    }

    private static double WrapLongitude(double lon) => ((lon + 180) % 360 + 360) % 360 - 180;

    private int Wrap(int col) => ((col % _width) + _width) % _width; // around at the date line

    private double Mcd(byte q) => q == 0 ? 0 : _floor * Math.Pow(10, (q - 1) / _stepsPerDecade);

    /// <summary>The coarse cells blended at (y, x), in coarse cells from the centre of the top-left one.</summary>
    private double CoarseBlend(double y, double x)
    {
        int y0 = (int)Math.Floor(y), x0 = (int)Math.Floor(x);
        double fy = y - y0, fx = x - x0;
        return (Coarse(y0, x0) * (1 - fx) + Coarse(y0, x0 + 1) * fx) * (1 - fy)
               + (Coarse(y0 + 1, x0) * (1 - fx) + Coarse(y0 + 1, x0 + 1) * fx) * fy;
    }

    private double Coarse(int row, int col) => Mcd(CoarseByte(Math.Clamp(row, 0, _height - 1), Wrap(col)));

    /// <summary>A 30" cell: its own value where the map has detail there, else the coarse cells blended at its centre.</summary>
    private double Fine(int fineRow, int fineCol)
    {
        fineRow = Math.Clamp(fineRow, 0, _height * _factor - 1);
        fineCol = ((fineCol % (_width * _factor)) + _width * _factor) % (_width * _factor);
        int row = fineRow / _factor, col = fineCol / _factor;
        if (DetailByte(row, col, (fineRow % _factor) * _factor + fineCol % _factor) is { } q) return Mcd(q);
        return CoarseBlend((fineRow + 0.5) / _factor - 0.5, (fineCol + 0.5) / _factor - 0.5);
    }

    private byte CoarseByte(int row, int col)
    {
        int band = row / _bandRows;
        if (!_coarse.TryGetValue(band, out var rows))
        {
            if (_coarse.Count >= CachedBands) _coarse.Clear();
            _coarse[band] = rows = InflateCoarse(band);
        }
        return rows[(row - band * _bandRows) * _width + col];
    }

    /// <summary>
    /// Cell <paramref name="cell"/> (row by row) of block (row, col)'s 30" cells, or null if the map has no
    /// detail there. With no cell given, says only whether it has: non-null if it does.
    /// </summary>
    private byte? DetailByte(int row, int col, int cell = 0)
    {
        int band = row / _bandRows;
        if (!_detail.TryGetValue(band, out var d))
        {
            if (_detail.Count >= CachedBands) _detail.Clear();
            _detail[band] = d = InflateDetail(band);
        }
        int r = row - band * _bandRows;
        int bit = r * _bitmapRowBytes * 8 + col;
        if ((d.Bitmap[bit >> 3] & (1 << (bit & 7))) == 0) return null;
        int index = d.RankBefore[bit >> 3] + BitOperations.PopCount((uint)(d.Bitmap[bit >> 3] & ((1 << (bit & 7)) - 1)));
        return (byte)(CoarseByte(row, col) + d.Cells[index * _factor * _factor + cell]);
    }

    private int RowsIn(int band) => Math.Min(_bandRows, _height - band * _bandRows);

    private ZLibStream Open(int section) =>
        new(new MemoryStream(_file, (int)_offsets[section], (int)(_offsets[section + 1] - _offsets[section])), CompressionMode.Decompress);

    private byte[] InflateCoarse(int band)
    {
        int rows = RowsIn(band);
        var buffer = new byte[rows * _width];
        using (var z = Open(band))
            z.ReadExactly(buffer);
        // Undo the build's filter: each cell was stored as the difference from the one to its left.
        for (int r = 0; r < rows; r++)
        {
            int start = r * _width;
            for (int c = 1; c < _width; c++)
                buffer[start + c] = (byte)(buffer[start + c] + buffer[start + c - 1]);
        }
        return buffer;
    }

    private Detail InflateDetail(int band)
    {
        using var z = Open(_bands + band);
        var bitmap = new byte[RowsIn(band) * _bitmapRowBytes];
        z.ReadExactly(bitmap);
        var rankBefore = new int[bitmap.Length];
        int blocks = 0;
        for (int i = 0; i < bitmap.Length; i++)
        {
            rankBefore[i] = blocks;
            blocks += BitOperations.PopCount(bitmap[i]);
        }
        var cells = new byte[blocks * _factor * _factor];
        z.ReadExactly(cells);
        return new Detail(bitmap, rankBefore, cells);
    }
}
