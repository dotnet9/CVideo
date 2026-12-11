using System.Buffers.Binary;

namespace CVideo.Core.Media;

/// <summary>
/// EXIF 摘要:拍摄时间 + 相机/镜头/曝光三要素 + GPS 坐标(信息面板展示用)。
/// 相机是 Make+Model 合并显示名(模型已含品牌时不重复);数值解不出给 null,ISO 0 = 未知;
/// 坐标十进制度,南纬/西经为负。
/// </summary>
public sealed record ExifSummary(
    DateTimeOffset? CapturedAt,
    string? Camera,
    string? Lens,
    double? Aperture,
    double? ExposureSeconds,
    int Iso,
    double? FocalLengthMm,
    double? GeoLat = null,
    double? GeoLon = null);

/// <summary>
/// JPEG EXIF 读取:手解 APP1 段的 TIFF 结构(IFD0 取机身,Exif SubIFD 取时间/镜头/曝光),
/// 不引第三方元数据库。时间优先级:拍摄时间 &gt; 文件时间(扫描器兜底);
/// 非 JPEG / 无 EXIF / 解析失败一律返回 null。
/// </summary>
public static class ExifReader
{
    /// <summary>EXIF 元数据都在文件头部,读前 128KB 足够,大图不整读。</summary>
    private const int ProbeBytes = 128 * 1024;

    /// <summary>读 JPEG 的拍摄时间;带时区偏移用偏移,否则按本地时区解释。</summary>
    public static DateTimeOffset? ReadCaptureTime(string filePath)
    {
        try
        {
            return ReadCaptureTime(HeadOf(filePath, ProbeBytes));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>读 JPEG 的拍摄时间;带时区偏移用偏移,否则按本地时区解释。</summary>
    public static DateTimeOffset? ReadCaptureTime(ReadOnlySpan<byte> jpeg)
    {
        // TIFF 在 APP1 段内的绝对偏移 + SubIFD 在 TIFF 内的偏移;未找到 tiffStart = -1。
        var (tiffStart, exifIfd) = LocateExifIfd(jpeg);
        if (tiffStart < 0)
        {
            return null;
        }

        var tiff = jpeg[tiffStart..];
        var date = ReadAscii(tiff, exifIfd, TagDateTimeOriginal);
        if (date is null)
        {
            return null;
        }

        if (!TryParseDateTime(date, out var local))
        {
            return null;
        }

        var offsetText = ReadAscii(tiff, exifIfd, TagOffsetTimeOriginal);
        var offsetMinutes = offsetText is null ? 0 : ParseOffsetMinutes(offsetText);
        return new DateTimeOffset(local, TimeSpan.FromMinutes(offsetMinutes));
    }

    private const ushort TagExifIfdPointer = 0x8769;
    private const ushort TagGpsInfoPointer = 0x8825;
    private const ushort TagDateTimeOriginal = 0x9003;
    private const ushort TagOffsetTimeOriginal = 0x9011;
    private const ushort TagMake = 0x010F;
    private const ushort TagModel = 0x0110;
    private const ushort TagLensModel = 0xA434;
    private const ushort TagFNumber = 0x829D;
    private const ushort TagExposureTime = 0x829A;
    private const ushort TagIsoSpeed = 0x8827;
    private const ushort TagFocalLength = 0x920A;

    // GPS IFD(由 IFD0 的 0x8825 指针指向)。
    private const ushort GpsLatitudeRef = 0x0001;
    private const ushort GpsLatitude = 0x0002;
    private const ushort GpsLongitudeRef = 0x0003;
    private const ushort GpsLongitude = 0x0004;

    /// <summary>IFD0 在 TIFF 头之后的固定偏移。</summary>
    private const int Ifd0Offset = 8;

    /// <summary>读 JPEG 的 EXIF 摘要(拍摄时间/相机/镜头/光圈/快门/ISO/焦距)。</summary>
    public static ExifSummary? ReadSummary(string filePath)
    {
        try
        {
            return ReadSummary(HeadOf(filePath, ProbeBytes));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>读 JPEG 字节的 EXIF 摘要;全空字段返回 null(视为无 EXIF)。</summary>
    public static ExifSummary? ReadSummary(ReadOnlySpan<byte> jpeg)
    {
        var (tiffStart, exifIfd) = LocateExifIfd(jpeg);
        if (tiffStart < 0)
        {
            return null;
        }

        var tiff = jpeg[tiffStart..];
        var make = ReadAscii(tiff, Ifd0Offset, TagMake);
        var model = ReadAscii(tiff, Ifd0Offset, TagModel);
        var lens = ReadAscii(tiff, exifIfd, TagLensModel);
        var aperture = ReadRational(tiff, exifIfd, TagFNumber);
        var exposure = ReadRational(tiff, exifIfd, TagExposureTime);
        var iso = ReadShort(tiff, exifIfd, TagIsoSpeed);
        var focal = ReadRational(tiff, exifIfd, TagFocalLength);

        // GPS IFD:经 IFD0 的指针定位(LONG);南纬/西经记负。
        double? geoLat = null, geoLon = null;
        var gpsPointer = ReadLong(tiff, Ifd0Offset, TagGpsInfoPointer);
        if (gpsPointer > 0)
        {
            var lat = ReadDms(tiff, gpsPointer, GpsLatitude, GpsLatitudeRef);
            var lon = ReadDms(tiff, gpsPointer, GpsLongitude, GpsLongitudeRef);
            if (lat is not null && lon is not null)
            {
                geoLat = lat;
                geoLon = lon;
            }
        }

        DateTimeOffset? captured = null;
        var date = ReadAscii(tiff, exifIfd, TagDateTimeOriginal);
        if (date is not null && TryParseDateTime(date, out var local))
        {
            var offsetText = ReadAscii(tiff, exifIfd, TagOffsetTimeOriginal);
            var offsetMinutes = offsetText is null ? 0 : ParseOffsetMinutes(offsetText);
            captured = new DateTimeOffset(local, TimeSpan.FromMinutes(offsetMinutes));
        }

        var camera = MergeCamera(make, model);
        if (camera is null && lens is null && aperture is null && exposure is null && iso == 0 && focal is null
            && captured is null && geoLat is null)
        {
            return null;
        }

        return new ExifSummary(captured, camera, lens, aperture, exposure, iso, focal, geoLat, geoLon);
    }

    /// <summary>读 GPS 度分秒(RATIONAL×3)+ 半球引用 → 十进制度;结构不全给 null。</summary>
    private static double? ReadDms(ReadOnlySpan<byte> tiff, int ifdOffset, ushort valueTag, ushort refTag)
    {
        var parts = ReadRationals(tiff, ifdOffset, valueTag);
        if (parts.Length < 3)
        {
            return null;
        }

        var reference = ReadAscii(tiff, ifdOffset, refTag);
        if (reference is not ("N" or "S" or "E" or "W"))
        {
            return null;
        }

        var degrees = parts[0] + parts[1] / 60 + parts[2] / 3600;
        return reference is "S" or "W" ? -degrees : degrees;
    }

    /// <summary>读 IFD 里的 RATIONAL 数组(全部值);结构坏返回空数组。</summary>
    private static double[] ReadRationals(ReadOnlySpan<byte> tiff, int ifdOffset, ushort tag)
    {
        if (ifdOffset < 0)
        {
            return [];
        }

        var entry = FindEntry(tiff, ifdOffset, tag);
        if (entry.IsEmpty)
        {
            return [];
        }

        var littleEndian = tiff[0] == 0x49 && tiff[1] == 0x49;
        var count = littleEndian
            ? BinaryPrimitives.ReadUInt32LittleEndian(entry[4..])
            : BinaryPrimitives.ReadUInt32BigEndian(entry[4..]);
        if (count == 0)
        {
            return [];
        }

        var offset = littleEndian
            ? BinaryPrimitives.ReadUInt32LittleEndian(entry[8..])
            : BinaryPrimitives.ReadUInt32BigEndian(entry[8..]);
        var bytes = ReadAt(tiff, offset, count * 8);
        var values = new double[count];
        for (var i = 0; i < count; i++)
        {
            var slice = bytes.Slice(i * 8, 8);
            var numerator = littleEndian
                ? BinaryPrimitives.ReadUInt32LittleEndian(slice)
                : BinaryPrimitives.ReadUInt32BigEndian(slice);
            var denominator = littleEndian
                ? BinaryPrimitives.ReadUInt32LittleEndian(slice[4..])
                : BinaryPrimitives.ReadUInt32BigEndian(slice[4..]);
            values[i] = denominator == 0 ? 0 : (double)numerator / denominator;
        }

        return values;
    }

    /// <summary>Make+Model 合并显示名:Model 已带品牌前缀则不重复(Canon + Canon EOS R6 → Canon EOS R6)。</summary>
    private static string? MergeCamera(string? make, string? model)
    {
        if (string.IsNullOrWhiteSpace(make))
        {
            return NullIfBlank(model);
        }

        if (string.IsNullOrWhiteSpace(model))
        {
            return NullIfBlank(make);
        }

        return model.StartsWith(make, StringComparison.OrdinalIgnoreCase) ? model : $"{make} {model}";
    }

    private static string? NullIfBlank(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>读 IFD 里的 RATIONAL 标签第一个值(num/denom);分母 0 或结构坏给 null。</summary>
    private static double? ReadRational(ReadOnlySpan<byte> tiff, int ifdOffset, ushort tag)
    {
        if (ifdOffset < 0)
        {
            return null;
        }

        var entry = FindEntry(tiff, ifdOffset, tag);
        if (entry.IsEmpty)
        {
            return null;
        }

        var littleEndian = tiff[0] == 0x49 && tiff[1] == 0x49;
        var count = littleEndian
            ? BinaryPrimitives.ReadUInt32LittleEndian(entry[4..])
            : BinaryPrimitives.ReadUInt32BigEndian(entry[4..]);
        if (count < 1)
        {
            return null;
        }

        var offset = littleEndian
            ? BinaryPrimitives.ReadUInt32LittleEndian(entry[8..])
            : BinaryPrimitives.ReadUInt32BigEndian(entry[8..]);
        var bytes = ReadAt(tiff, offset, count * 8);
        if (bytes.Length < 8)
        {
            return null;
        }

        var numerator = littleEndian
            ? BinaryPrimitives.ReadUInt32LittleEndian(bytes)
            : BinaryPrimitives.ReadUInt32BigEndian(bytes);
        var denominator = littleEndian
            ? BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..])
            : BinaryPrimitives.ReadUInt32BigEndian(bytes[4..]);
        return denominator == 0 ? null : (double)numerator / denominator;
    }

    /// <summary>读 IFD 里的 SHORT 标签第一个值;值 ≤4 字节内联在 entry[8..],结构坏给 0。</summary>
    private static int ReadShort(ReadOnlySpan<byte> tiff, int ifdOffset, ushort tag)
    {
        if (ifdOffset < 0)
        {
            return 0;
        }

        var entry = FindEntry(tiff, ifdOffset, tag);
        if (entry.IsEmpty)
        {
            return 0;
        }

        var littleEndian = tiff[0] == 0x49 && tiff[1] == 0x49;
        return littleEndian
            ? BinaryPrimitives.ReadUInt16LittleEndian(entry[8..])
            : BinaryPrimitives.ReadUInt16BigEndian(entry[8..]);
    }

    /// <summary>读 IFD 里的 LONG 标签第一个值(内联 4 字节;结构坏给 0)。</summary>
    private static int ReadLong(ReadOnlySpan<byte> tiff, int ifdOffset, ushort tag)
    {
        if (ifdOffset < 0)
        {
            return 0;
        }

        var entry = FindEntry(tiff, ifdOffset, tag);
        if (entry.IsEmpty)
        {
            return 0;
        }

        var littleEndian = tiff[0] == 0x49 && tiff[1] == 0x49;
        return (int)(littleEndian
            ? BinaryPrimitives.ReadUInt32LittleEndian(entry[8..])
            : BinaryPrimitives.ReadUInt32BigEndian(entry[8..]));
    }

    /// <summary>在 IFD 里按标签定位 12 字节 entry;越界/找不到给 default。</summary>
    private static ReadOnlySpan<byte> FindEntry(ReadOnlySpan<byte> tiff, int ifdOffset, ushort tag)
    {
        if (ifdOffset < 0 || tiff.Length < 2 || ifdOffset + 2 > tiff.Length)
        {
            return default;
        }

        var cursor = ifdOffset;
        var entryCount = ReadU16(tiff, ref cursor, tiff[0] == 0x49 && tiff[1] == 0x49);
        if (cursor + entryCount * 12 > tiff.Length)
        {
            return default;
        }

        for (var i = 0; i < entryCount; i++)
        {
            var entry = tiff.Slice(cursor + i * 12, 12);
            var entryTag = tiff[0] == 0x49 && tiff[1] == 0x49
                ? BinaryPrimitives.ReadUInt16LittleEndian(entry)
                : BinaryPrimitives.ReadUInt16BigEndian(entry);
            if (entryTag == tag)
            {
                return entry;
            }
        }

        return default;
    }

    /// <summary>定位 Exif SubIFD;返回 TIFF 在 jpeg 内的绝对偏移与 SubIFD 在 TIFF 内的偏移。</summary>
    private static (int TiffStart, int ExifIfdOffset) LocateExifIfd(ReadOnlySpan<byte> jpeg)
    {
        // SOI(FF D8)后逐段走:FF marker + 2 字节大端段长。
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8)
        {
            return (-1, 0);
        }

        var position = 2;
        while (position + 4 <= jpeg.Length)
        {
            if (jpeg[position] != 0xFF)
            {
                return (-1, 0); // 段结构坏了,不再猜。
            }

            var marker = jpeg[position + 1];
            if (marker == 0xD8 || (marker >= 0xD0 && marker <= 0xD7) || marker == 0x01)
            {
                position += 2; // 无长度段。
                continue;
            }

            if (marker == 0xD9 || marker == 0xDA)
            {
                return (-1, 0); // EOI / SOS:头部已走完。
            }

            var length = BinaryPrimitives.ReadUInt16BigEndian(jpeg[(position + 2)..]);
            if (length < 2 || position + 2 + length > jpeg.Length)
            {
                return (-1, 0);
            }

            if (marker == 0xE1 && length >= 10 && HasExifHeader(jpeg.Slice(position + 4, 6)))
            {
                // TIFF 起点 = marker(2) + 段长(2) + 「Exif\0\0」(6) = position+10;
                // 段总占用 = 2 + length,余下 TIFF 大小 = length - 10。
                var tiffStart = position + 10;
                var exifIfd = FindExifIfdOffset(jpeg[tiffStart..]);
                // exifIfd 可为 -1(GPS-only 库没有 ExifIFD),各读取函数对负偏移自行守卫。
                return (tiffStart, exifIfd);
            }

            position += 2 + length;
        }

        return (-1, 0);
    }

    private static bool HasExifHeader(ReadOnlySpan<byte> payload) =>
        payload.SequenceEqual("Exif\0\0"u8);

    /// <summary>TIFF 头 → IFD0 → ExifIFD 指针;返回 SubIFD 偏移,找不到 -1。</summary>
    private static int FindExifIfdOffset(ReadOnlySpan<byte> tiff)
    {
        if (tiff.Length < 8)
        {
            return -1;
        }

        var littleEndian = tiff[0] == 0x49 && tiff[1] == 0x49;
        var bigEndian = tiff[0] == 0x4D && tiff[1] == 0x4D;
        if (!littleEndian && !bigEndian)
        {
            return -1;
        }

        var magic = littleEndian
            ? BinaryPrimitives.ReadUInt16LittleEndian(tiff[2..])
            : BinaryPrimitives.ReadUInt16BigEndian(tiff[2..]);
        if (magic != 42)
        {
            return -1;
        }

        var ifd0 = littleEndian
            ? BinaryPrimitives.ReadUInt32LittleEndian(tiff[4..])
            : BinaryPrimitives.ReadUInt32BigEndian(tiff[4..]);
        if (ifd0 + 2 > (uint)tiff.Length)
        {
            return -1;
        }

        var cursor = (int)ifd0;
        var entryCount = ReadU16(tiff, ref cursor, littleEndian);
        if (cursor + entryCount * 12 > tiff.Length)
        {
            return -1;
        }

        for (var i = 0; i < entryCount; i++)
        {
            var entry = tiff.Slice(cursor + i * 12, 12);
            var tag = littleEndian
                ? BinaryPrimitives.ReadUInt16LittleEndian(entry)
                : BinaryPrimitives.ReadUInt16BigEndian(entry);
            if (tag == TagExifIfdPointer)
            {
                var value = littleEndian
                    ? BinaryPrimitives.ReadUInt32LittleEndian(entry[8..])
                    : BinaryPrimitives.ReadUInt32BigEndian(entry[8..]);
                return value + 2 <= (uint)tiff.Length ? (int)value : -1;
            }
        }

        return -1;
    }

    /// <summary>在 IFD 里找 ASCII 标签,去掉结尾 \0;端序取自 TIFF 头(SubIFD 不带自己的标记)。</summary>
    private static string? ReadAscii(ReadOnlySpan<byte> tiff, int ifdOffset, ushort tag)
    {
        if (ifdOffset < 0 || tiff.Length < 2 || ifdOffset + 2 > tiff.Length)
        {
            return null;
        }

        var littleEndian = tiff[0] == 0x49 && tiff[1] == 0x49;
        var bigEndian = tiff[0] == 0x4D && tiff[1] == 0x4D;
        if (!littleEndian && !bigEndian)
        {
            return null;
        }

        var cursor = ifdOffset;
        var entryCount = ReadU16(tiff, ref cursor, littleEndian);
        if (cursor + entryCount * 12 > tiff.Length)
        {
            return null;
        }

        for (var i = 0; i < entryCount; i++)
        {
            var entry = tiff.Slice(cursor + i * 12, 12);
            var entryTag = littleEndian
                ? BinaryPrimitives.ReadUInt16LittleEndian(entry)
                : BinaryPrimitives.ReadUInt16BigEndian(entry);
            if (entryTag != tag)
            {
                continue;
            }

            var count = littleEndian
                ? BinaryPrimitives.ReadUInt32LittleEndian(entry[4..])
                : BinaryPrimitives.ReadUInt32BigEndian(entry[4..]);
            ReadOnlySpan<byte> value = count <= 4
                ? entry.Slice(8, (int)count)
                : ReadAt(tiff, littleEndian ? BinaryPrimitives.ReadUInt32LittleEndian(entry[8..])
                    : BinaryPrimitives.ReadUInt32BigEndian(entry[8..]), count);
            if (value.Length == 0)
            {
                return null;
            }

            var text = System.Text.Encoding.ASCII.GetString(value.TrimEnd((byte)0));
            return text.Length == 0 ? null : text;
        }

        return null;
    }

    private static ReadOnlySpan<byte> ReadAt(ReadOnlySpan<byte> tiff, uint offset, uint count)
    {
        if (offset + count > (uint)tiff.Length)
        {
            return default;
        }

        return tiff.Slice((int)offset, (int)count);
    }

    private static ushort ReadU16(ReadOnlySpan<byte> data, ref int cursor, bool littleEndian)
    {
        var value = littleEndian
            ? BinaryPrimitives.ReadUInt16LittleEndian(data[cursor..])
            : BinaryPrimitives.ReadUInt16BigEndian(data[cursor..]);
        cursor += 2;
        return value;
    }

    /// <summary>EXIF 时间格式「yyyy:MM:dd HH:mm:ss」。</summary>
    private static bool TryParseDateTime(string text, out DateTime value) =>
        DateTime.TryParseExact(
            text,
            "yyyy:MM:dd HH:mm:ss",
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None,
            out value);

    /// <summary>「+08:00」→ 分钟;解析不动按 0(本地时区)处理。</summary>
    private static int ParseOffsetMinutes(string text)
    {
        var sign = text.Length > 0 && text[0] == '-' ? -1 : 1;
        var body = text.TrimStart('+', '-');
        var parts = body.Split(':');
        if (parts.Length == 2 &&
            int.TryParse(parts[0], out var hours) &&
            int.TryParse(parts[1], out var minutes))
        {
            return sign * (hours * 60 + minutes);
        }

        return 0;
    }

    private static byte[] HeadOf(string filePath, int count)
    {
        using var stream = File.OpenRead(filePath);
        var buffer = new byte[Math.Min(count, stream.Length)];
        stream.ReadExactly(buffer);
        return buffer;
    }
}
