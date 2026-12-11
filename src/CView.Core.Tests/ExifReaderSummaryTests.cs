using System.Buffers.Binary;
using CVideo.Core.Media;

using Xunit;

namespace CVideo.Core.Tests;

/// <summary>
/// EXIF 摘要解析:合成 JPEG(SOI+APP1「Exif\0\0」+TIFF)驱动,含 GPS IFD(度分秒+半球引用)。
/// ASCII 必须 NUL 结尾——缺 NUL 的 4 字节串会落 entry 内联路径,把偏移当内容(回归陷阱)。
/// </summary>
public sealed class ExifReaderSummaryTests
{
    [Fact]
    public void LittleEndianTiff_ParsesAllFields()
    {
        var jpeg = BuildExifJpeg(littleEndian: true, make: "Canon", model: "Canon EOS R6");
        var summary = ExifReader.ReadSummary(jpeg);

        Assert.NotNull(summary);
        Assert.Equal("Canon EOS R6", summary!.Camera); // Model 已含品牌 → 不重复拼接
        Assert.Equal("RF 35mm", summary.Lens);
        Assert.Equal(2.8, summary.Aperture!.Value, precision: 3);
        Assert.Equal(0.004, summary.ExposureSeconds!.Value, precision: 6);
        Assert.Equal(200, summary.Iso);
        Assert.Equal(35.0, summary.FocalLengthMm!.Value, precision: 3);
        var captured = Assert.NotNull(summary.CapturedAt);
        Assert.Equal(new DateTimeOffset(2024, 5, 18, 14, 20, 0, TimeSpan.FromHours(8)), captured);
    }

    [Fact]
    public void GpsCoordinates_ParseWithHemisphere()
    {
        // 23°45'25"N, 111°15'12"E → 23.756944, 111.253333;南纬/西经记负。
        var north = ExifReader.ReadSummary(BuildExifJpeg(true, "Canon", "Canon EOS R6"));
        Assert.NotNull(north);
        Assert.Equal(23.756944, north!.GeoLat!.Value, precision: 4);
        Assert.Equal(111.253333, north.GeoLon!.Value, precision: 4);

        var south = ExifReader.ReadSummary(BuildExifJpeg(true, "Canon", "Canon EOS R6",
            latRef: "S", lonRef: "W"));
        Assert.Equal(-23.756944, south!.GeoLat!.Value, precision: 4);
        Assert.Equal(-111.253333, south.GeoLon!.Value, precision: 4);
    }

    [Fact]
    public void WithoutGpsIfd_GeoFieldsNull()
    {
        var summary = ExifReader.ReadSummary(BuildExifJpeg(true, "Canon", "Canon EOS R6", includeGps: false));
        Assert.NotNull(summary);
        Assert.Null(summary!.GeoLat);
        Assert.Null(summary.GeoLon);
    }

    [Fact]
    public void BigEndianTiff_ParsesSameValues()
    {
        var summary = ExifReader.ReadSummary(BuildExifJpeg(littleEndian: false, make: "Sony", model: "ILCE-7M4"));

        Assert.NotNull(summary);
        Assert.Equal("Sony ILCE-7M4", summary!.Camera);
        Assert.Equal(200, summary.Iso);
        Assert.Equal(2.8, summary.Aperture!.Value, precision: 3);
    }

    [Fact]
    public void MakeWithoutModelPrefix_GetsJoined()
    {
        var summary = ExifReader.ReadSummary(BuildExifJpeg(littleEndian: true, make: "Sony", model: "Alpha 7 IV"));
        Assert.Equal("Sony Alpha 7 IV", summary!.Camera);
    }

    [Fact]
    public void JpegWithoutExif_ReturnsNull()
    {
        Assert.Null(ExifReader.ReadSummary([0xFF, 0xD8, 0xFF, 0xD9]));
    }

    [Fact]
    public void GpsOnlyTiff_ParsesCoordinates_WithoutExifIfd()
    {
        // GPS-only 库(IFD0 只有 GPS 指针,无 ExifIFD):坐标照常解析,其余字段为空——
        // 回归锁:LocateExifIfd 曾因缺 ExifIFD 把整个 TIFF 丢弃。
        var jpeg = BuildGpsOnlyJpeg();
        var summary = ExifReader.ReadSummary(jpeg);

        Assert.NotNull(summary);
        Assert.Equal(23.756944, summary!.GeoLat!.Value, precision: 4);
        Assert.Equal(111.253333, summary.GeoLon!.Value, precision: 4);
        Assert.Null(summary.Camera);
        Assert.Null(summary.CapturedAt);
    }

    /// <summary>最小 GPS-only TIFF:IFD0 单 entry(GPS 指针)→ GPS IFD(半球+度分秒)。</summary>
    private static byte[] BuildGpsOnlyJpeg()
    {
        var tiff = new List<byte>();
        tiff.AddRange([0x49, 0x49]);
        U16(tiff, true, 42);
        U32(tiff, true, 8);
        U16(tiff, true, 1);
        U16(tiff, true, 0x8825);
        U16(tiff, true, 4);
        U32(tiff, true, 1);
        U32(tiff, true, 26); // GPS IFD 偏移(IFD0 = 8 + 2 + 12 + 4 = 26)
        U32(tiff, true, 0);

        var latOffset = 26 + 2 + 4 * 12 + 4;
        var lonOffset = latOffset + 24;
        U16(tiff, true, 4);
        U16(tiff, true, 0x0001); U16(tiff, true, 2); U32(tiff, true, 2); tiff.AddRange("N\0"u8); tiff.AddRange([0, 0]);
        U16(tiff, true, 0x0002); U16(tiff, true, 5); U32(tiff, true, 3); U32(tiff, true, (uint)latOffset);
        U16(tiff, true, 0x0003); U16(tiff, true, 2); U32(tiff, true, 2); tiff.AddRange("E\0"u8); tiff.AddRange([0, 0]);
        U16(tiff, true, 0x0004); U16(tiff, true, 5); U32(tiff, true, 3); U32(tiff, true, (uint)lonOffset);
        U32(tiff, true, 0);
        U32(tiff, true, 23); U32(tiff, true, 1); U32(tiff, true, 45); U32(tiff, true, 1); U32(tiff, true, 2500); U32(tiff, true, 100);
        U32(tiff, true, 111); U32(tiff, true, 1); U32(tiff, true, 15); U32(tiff, true, 1); U32(tiff, true, 1200); U32(tiff, true, 100);

        var jpeg = new List<byte> { 0xFF, 0xD8, 0xFF, 0xE1 };
        var segmentLength = 2 + 6 + tiff.Count;
        jpeg.Add((byte)(segmentLength >> 8));
        jpeg.Add((byte)(segmentLength & 0xFF));
        jpeg.AddRange(Ascii("Exif\0\0"));
        jpeg.AddRange(tiff);
        jpeg.AddRange([0xFF, 0xD9]);
        return jpeg.ToArray();
    }

    [Fact]
    public void ReadCaptureTime_StillWorksOnSameFixture()
    {
        var time = ExifReader.ReadCaptureTime(BuildExifJpeg(littleEndian: true, make: "Canon", model: "Canon EOS R6"));
        Assert.NotNull(time);
        Assert.Equal(TimeSpan.FromHours(8), time!.Value.Offset);
    }

    // —— 合成器:最小 JPEG(SOI + APP1「Exif\0\0」+TIFF:IFD0(Make/Model/ExifIFD/GPS 指针)+ExifIFD+GPS IFD) ——

    private static byte[] BuildExifJpeg(bool littleEndian, string make, string model,
        string latRef = "N", string lonRef = "E", bool includeGps = true)
    {
        // ASCII 全带 NUL 结尾,确保走 offset 路径而非 4 字节内联。
        var makeBytes = Ascii(make + "\0");
        var modelBytes = Ascii(model + "\0");
        var lensBytes = Ascii("RF 35mm\0");

        var ifd0Entries = includeGps ? 4 : 3;
        var ifd0Offset = 8;
        var makeOffset = ifd0Offset + 2 + ifd0Entries * 12 + 4;
        var modelOffset = makeOffset + makeBytes.Length;
        var exifIfdOffset = modelOffset + modelBytes.Length;
        var valueBase = exifIfdOffset + 2 + 7 * 12 + 4;

        var tiff = new List<byte>();
        tiff.AddRange(littleEndian ? [0x49, 0x49] : [0x4D, 0x4D]);
        U16(tiff, littleEndian, 42);
        U32(tiff, littleEndian, (uint)ifd0Offset);

        U16(tiff, littleEndian, (ushort)ifd0Entries);
        Entry(tiff, littleEndian, 0x010F, 2, (uint)makeBytes.Length, (uint)makeOffset);
        Entry(tiff, littleEndian, 0x0110, 2, (uint)modelBytes.Length, (uint)modelOffset);
        Entry(tiff, littleEndian, 0x8769, 4, 1, (uint)exifIfdOffset);
        if (includeGps)
        {
            var gpsIfdOffset = valueBase + 59;
            Entry(tiff, littleEndian, 0x8825, 4, 1, (uint)gpsIfdOffset);
        }

        U32(tiff, littleEndian, 0);

        tiff.AddRange(makeBytes);
        tiff.AddRange(modelBytes);

        var exposureOffset = valueBase;
        var fnumberOffset = valueBase + 8;
        var focalOffset = valueBase + 16;
        var dateOffset = valueBase + 24;
        var offsetOffset = valueBase + 44;
        var lensOffset = valueBase + 51;

        U16(tiff, littleEndian, 7);
        Entry(tiff, littleEndian, 0x829A, 5, 1, (uint)exposureOffset);   // 1/250 s
        Entry(tiff, littleEndian, 0x829D, 5, 1, (uint)fnumberOffset);    // f/2.8
        Entry(tiff, littleEndian, 0x8827, 3, 1, 200);                    // ISO SHORT 内联
        Entry(tiff, littleEndian, 0x9003, 2, 20, (uint)dateOffset);      // DateTimeOriginal
        Entry(tiff, littleEndian, 0x9011, 2, 7, (uint)offsetOffset);     // +08:00
        Entry(tiff, littleEndian, 0x920A, 5, 1, (uint)focalOffset);      // 35 mm
        Entry(tiff, littleEndian, 0xA434, 2, (uint)lensBytes.Length, (uint)lensOffset);
        U32(tiff, littleEndian, 0);

        U32(tiff, littleEndian, 1); U32(tiff, littleEndian, 250);
        U32(tiff, littleEndian, 28); U32(tiff, littleEndian, 10);
        U32(tiff, littleEndian, 350); U32(tiff, littleEndian, 10);
        tiff.AddRange(Ascii("2024:05:18 14:20:00\0"));
        tiff.AddRange(Ascii("+08:00\0"));
        tiff.AddRange(lensBytes);

        if (includeGps)
        {
            // GPS IFD @ valueBase+59:LatRef/Lat(3 RATIONAL)/LonRef/Lon(3 RATIONAL)。
            var gpsIfdOffset = valueBase + 59;
            var gpsValueBase = gpsIfdOffset + 2 + 4 * 12 + 4;
            var latOffset = gpsValueBase;
            var lonOffset = gpsValueBase + 24;

            U16(tiff, littleEndian, 4);
            EntryAscii(tiff, littleEndian, 0x0001, Ascii(latRef));         // LatitudeRef 内联
            Entry(tiff, littleEndian, 0x0002, 5, 3, (uint)latOffset);      // Latitude 度分秒
            EntryAscii(tiff, littleEndian, 0x0003, Ascii(lonRef));         // LongitudeRef 内联
            Entry(tiff, littleEndian, 0x0004, 5, 3, (uint)lonOffset);      // Longitude 度分秒
            U32(tiff, littleEndian, 0);

            // 度/分/秒各占一个 RATIONAL(分子,分母):23/1, 45/1, 2500/100 → 23°45'25";111°15'12" → 111.253333。
            U32(tiff, littleEndian, 23); U32(tiff, littleEndian, 1); U32(tiff, littleEndian, 45); U32(tiff, littleEndian, 1); U32(tiff, littleEndian, 2500); U32(tiff, littleEndian, 100);
            U32(tiff, littleEndian, 111); U32(tiff, littleEndian, 1); U32(tiff, littleEndian, 15); U32(tiff, littleEndian, 1); U32(tiff, littleEndian, 1200); U32(tiff, littleEndian, 100);
        }

        // JPEG:SOI + APP1(marker/len +「Exif\0\0」+ TIFF)。
        var jpeg = new List<byte> { 0xFF, 0xD8, 0xFF, 0xE1 };
        var segmentLength = 2 + 6 + tiff.Count;
        jpeg.Add((byte)(segmentLength >> 8));
        jpeg.Add((byte)(segmentLength & 0xFF));
        jpeg.AddRange(Ascii("Exif\0\0"));
        jpeg.AddRange(tiff);
        jpeg.AddRange([0xFF, 0xD9]);
        return jpeg.ToArray();
    }

    private static byte[] Ascii(string text) => System.Text.Encoding.ASCII.GetBytes(text);

    private static void U16(List<byte> into, bool littleEndian, ushort value)
    {
        if (littleEndian)
        {
            into.AddRange([(byte)value, (byte)(value >> 8)]);
        }
        else
        {
            into.AddRange([(byte)(value >> 8), (byte)value]);
        }
    }

    private static void U32(List<byte> into, bool littleEndian, uint value)
    {
        if (littleEndian)
        {
            into.AddRange([(byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24)]);
        }
        else
        {
            into.AddRange([(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value]);
        }
    }

    private static void Entry(List<byte> into, bool littleEndian, ushort tag, ushort type, uint count, uint value)
    {
        U16(into, littleEndian, tag);
        U16(into, littleEndian, type);
        U32(into, littleEndian, count);
        if (type == 3)
        {
            // SHORT 内联:值落 entry[8..] 前 2 字节,端序跟 TIFF 头。
            U16(into, littleEndian, (ushort)value);
            U16(into, littleEndian, 0);
        }
        else
        {
            U32(into, littleEndian, value);
        }
    }

    /// <summary>短 ASCII(≤4 字节)内联:8 字节头 + 值字节原样落 entry[8..],补 0 到 12 字节整(端序无关)。</summary>
    private static void EntryAscii(List<byte> into, bool littleEndian, ushort tag, byte[] text)
    {
        var before = into.Count;
        U16(into, littleEndian, tag);
        U16(into, littleEndian, 2);
        U32(into, littleEndian, (uint)text.Length);
        into.AddRange(text);
        while (into.Count - before < 12)
        {
            into.Add(0);
        }
    }
}
