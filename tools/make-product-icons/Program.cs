using SkiaSharp;

// 三产品图标生成:按 brand/*/logo.svg 同几何语言,Skia 直绘 PNG 全尺寸 + 手工 ICO 容器。
// 用法:dotnet run --project tools/make-product-icons   (仓库根运行)

var products = new Dictionary<string, (string[] Gradient, string Glyph)>
{
    ["cvideo"] = (["#6A48E8", "#A88CFF"], "play"),
};

var sizes = new[] { 1024, 512, 256, 128, 64, 48, 32, 16 };

foreach (var (id, (gradient, glyph)) in products)
{
    var dir = Path.Combine("brand", id);
    Directory.CreateDirectory(dir);

    foreach (var size in sizes)
    {
        using var surface = SKSurface.Create(new SKImageInfo(size, size));
        Draw(surface.Canvas, size, gradient, glyph);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var fs = File.OpenWrite(Path.Combine(dir, $"logo-{size}.png"));
        data.SaveTo(fs);
    }

    // ico:PNG 直嵌容器(Vista+ 支持),16/32/48/64/128/256 六档
    WriteIco(Path.Combine(dir, "logo.ico"),
        sizes.Where(s => s <= 256).Reverse().ToArray(),
        id, glyph, gradient);
    Console.WriteLine($"{id}: {sizes.Length} png + ico done");
}

static void Draw(SKCanvas canvas, int size, string[] gradient, string glyph)
{
    var scale = size / 256f;
    canvas.Scale(scale);

    using var bg = new SKPaint
    {
        Shader = SKShader.CreateLinearGradient(
            new SKPoint(0, 0), new SKPoint(256, 256),
            [SKColor.Parse(gradient[0]), SKColor.Parse(gradient[1])],
            [0f, 1f], SKShaderTileMode.Clamp),
    };
    canvas.DrawRoundRect(0, 0, 256, 256, 56, 56, bg);

    using var white = new SKPaint { Color = SKColors.White, IsAntialias = true };
    // C 弧:圆心(128,128) r56,开口朝右(±55° 各留 110° 缺口),SVG A56 large-arc 的等价绘制
    using var arc = new SKPath();
    arc.AddArc(new SKRect(72, 72, 184, 184), -55f, -250f);
    white.StrokeWidth = 46;
    white.StrokeCap = SKStrokeCap.Round;
    white.Style = SKPaintStyle.Stroke;
    canvas.DrawPath(arc, white);
    white.Style = SKPaintStyle.Fill;
    white.StrokeWidth = 0;

    switch (glyph)
    {
        case "frame":
        {
            using var frame = new SKPaint
            {
                Color = SKColors.White, IsAntialias = true,
                Style = SKPaintStyle.Stroke, StrokeWidth = 9,
            };
            canvas.DrawRoundRect(113, 113, 30, 30, 8, 8, frame);
            canvas.DrawCircle(128, 128, 6.5f, white);
            break;
        }
        case "play":
        {
            using var tri = new SKPath();
            tri.MoveTo(117, 106);
            tri.LineTo(150, 128);
            tri.LineTo(117, 150);
            tri.Close();
            white.StrokeWidth = 10;
            white.StrokeJoin = SKStrokeJoin.Round;
            canvas.DrawPath(tri, white); // fill + round stroke 一次成型
            break;
        }
        case "bars":
        {
            canvas.DrawRoundRect(104, 116, 13, 24, 6.5f, 6.5f, white);
            canvas.DrawRoundRect(121.5f, 104, 13, 48, 6.5f, 6.5f, white);
            canvas.DrawRoundRect(139, 112, 13, 32, 6.5f, 6.5f, white);
            break;
        }
    }
}

static void WriteIco(string path, int[] sizes, string id, string glyph, string[] gradient)
{
    using var fs = File.Create(path);
    using var writer = new BinaryWriter(fs);
    // 头:reserved(2) type=1 icon(2) count(2)
    writer.Write((short)0);
    writer.Write((short)1);
    writer.Write((short)sizes.Length);

    var pngs = new List<byte[]>();
    foreach (var size in sizes)
    {
        using var surface = SKSurface.Create(new SKImageInfo(size, size));
        Draw(surface.Canvas, size, gradient, glyph);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var ms = new MemoryStream();
        data.SaveTo(ms);
        pngs.Add(ms.ToArray());
    }

    // 目录项:16 字节 × n(width,height 0=256,colors 0,reserved 0,planes 1,bpp 32,len,offset)
    var offset = 6 + 16 * sizes.Length;
    foreach (var (size, png) in sizes.Zip(pngs))
    {
        var dim = size >= 256 ? (byte)0 : (byte)size;
        writer.Write(dim);                    // width
        writer.Write(dim);                    // height
        writer.Write((byte)0);                // palette
        writer.Write((byte)0);                // reserved
        writer.Write((short)1);               // planes
        writer.Write((short)32);              // bpp
        writer.Write(png.Length);
        writer.Write(offset);
        offset += png.Length;
    }

    foreach (var png in pngs)
    {
        writer.Write(png);
    }
}
