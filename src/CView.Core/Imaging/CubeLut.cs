using System.Globalization;

namespace CVideo.Core.Imaging;

/// <summary>
/// .cube 3D LUT(纯逻辑,离线可测):解析 LUT_3D_SIZE 网格与 RGB 行,
/// 采样走三线性插值,域外值钳到 [0,1]。行序 = r 最外层、b 最内层(cube 标准)。
/// </summary>
public sealed class CubeLut
{
    private readonly float[] _data;
    private readonly int _size;

    private CubeLut(int size, float[] data)
    {
        _size = size;
        _data = data;
    }

    public int Size => _size;

    /// <summary>解析 .cube 文本;非法头部或数据不足抛 InvalidDataException。</summary>
    public static CubeLut Parse(string text)
    {
        var size = 0;
        var values = new List<float>(2048);
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            if (line.StartsWith("TITLE", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("DOMAIN_", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("LUT_1D_SIZE", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (line.StartsWith("LUT_3D_SIZE", StringComparison.OrdinalIgnoreCase))
            {
                var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2 || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
                    || parsed < 2 || parsed > 256)
                {
                    throw new InvalidDataException(".cube 的 LUT_3D_SIZE 非法(需 2..256)。");
                }

                size = parsed;
                continue;
            }

            var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length < 3)
            {
                continue;
            }

            try
            {
                values.Add(Clamp01(float.Parse(fields[0], CultureInfo.InvariantCulture)));
                values.Add(Clamp01(float.Parse(fields[1], CultureInfo.InvariantCulture)));
                values.Add(Clamp01(float.Parse(fields[2], CultureInfo.InvariantCulture)));
            }
            catch (FormatException)
            {
                throw new InvalidDataException($".cube 出现非数字行:{Truncate(line, 40)}");
            }
        }

        if (size == 0)
        {
            throw new InvalidDataException(".cube 缺 LUT_3D_SIZE 头。");
        }

        var expected = (long)size * size * size * 3;
        if (values.Count != expected)
        {
            throw new InvalidDataException($".cube 数据量不符:期望 {expected} 个分量,实际 {values.Count}。");
        }

        return new CubeLut(size, values.ToArray());
    }

    /// <summary>三线性插值采样;输入输出都是 0..1。</summary>
    public (float R, float G, float B) Sample(float r, float g, float b)
    {
        r = Clamp01(r);
        g = Clamp01(g);
        b = Clamp01(b);
        var max = _size - 1;
        var x = r * max;
        var y = g * max;
        var z = b * max;
        var x0 = (int)x;
        var y0 = (int)y;
        var z0 = (int)z;
        var x1 = Math.Min(x0 + 1, max);
        var y1 = Math.Min(y0 + 1, max);
        var z1 = Math.Min(z0 + 1, max);
        var fx = x - x0;
        var fy = y - y0;
        var fz = z - z0;

        // 8 个角的三线性混合;分量索引:((rIndex * size + gIndex) * size + bIndex) * 3。
        (float R, float G, float B) Corner(int ri, int gi, int bi)
        {
            var offset = ((ri * _size + gi) * _size + bi) * 3;
            return (_data[offset], _data[offset + 1], _data[offset + 2]);
        }

        (float R, float G, float B) Mix(
            (float R, float G, float B) a, (float R, float G, float B) b, float t) =>
            (a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t);

        var c000 = Corner(x0, y0, z0);
        var c100 = Corner(x1, y0, z0);
        var c010 = Corner(x0, y1, z0);
        var c110 = Corner(x1, y1, z0);
        var c001 = Corner(x0, y0, z1);
        var c101 = Corner(x1, y0, z1);
        var c011 = Corner(x0, y1, z1);
        var c111 = Corner(x1, y1, z1);

        var bottom = Mix(Mix(c000, c100, fx), Mix(c010, c110, fx), fy);
        var top = Mix(Mix(c001, c101, fx), Mix(c011, c111, fx), fy);
        var mixed = Mix(bottom, top, fz);
        return (Clamp01(mixed.R), Clamp01(mixed.G), Clamp01(mixed.B));
    }

    /// <summary>恒等立方体:采样应原样返回。</summary>
    public static CubeLut Identity(int size = 2)
    {
        var data = new float[size * size * size * 3];
        var offset = 0;
        for (var r = 0; r < size; r++)
        {
            for (var g = 0; g < size; g++)
            {
                for (var b = 0; b < size; b++)
                {
                    data[offset++] = (float)r / (size - 1);
                    data[offset++] = (float)g / (size - 1);
                    data[offset++] = (float)b / (size - 1);
                }
            }
        }

        return new CubeLut(size, data);
    }

    private static float Clamp01(float value) => Math.Clamp(value, 0f, 1f);

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..max] + "…";
}
