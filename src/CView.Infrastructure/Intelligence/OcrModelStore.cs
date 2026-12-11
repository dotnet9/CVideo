namespace CVideo.Infrastructure.Intelligence;

/// <summary>
/// OCR 模型仓库:PP-OCR 三件套(det.onnx + rec.onnx + dict.txt)放 ~/.cvideo/models/ocr;
/// 从本地目录离线导入,按体积区分检测/识别模型(识别更大)。
/// </summary>
public sealed class OcrModelStore
{
    private readonly string _modelDir;

    public OcrModelStore(string? modelDir = null)
    {
        _modelDir = modelDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".cvideo", "models", "ocr");
    }

    public string DetModelPath => Path.Combine(_modelDir, "det.onnx");

    public string RecModelPath => Path.Combine(_modelDir, "rec.onnx");

    public string DictPath => Path.Combine(_modelDir, "dict.txt");

    /// <summary>三件套齐了才可用。</summary>
    public bool IsInstalled => File.Exists(DetModelPath) && File.Exists(RecModelPath) && File.Exists(DictPath);

    /// <summary>
    /// 从目录导入:两个 .onnx(大者为识别、小者为检测)+ 一个字典文本。
    /// 不齐时返回失败原因;成功返回 null(与 ModelStore 的路径返回不同,三件套无单一结果路径)。
    /// </summary>
    public string? ImportFromDirectory(string sourceDir)
    {
        if (!Directory.Exists(sourceDir))
        {
            return "目录不存在。";
        }

        var onnxFiles = Directory.EnumerateFiles(sourceDir, "*.onnx", SearchOption.TopDirectoryOnly)
            .OrderByDescending(f => new FileInfo(f).Length)
            .ToList();
        if (onnxFiles.Count < 2)
        {
            return "目录里要有两个 ONNX(检测 + 识别);RapidOCR/PP-OCR 发布包里找。";
        }

        var dict = Directory.EnumerateFiles(sourceDir, "*.txt", SearchOption.TopDirectoryOnly)
            .OrderByDescending(f => new FileInfo(f).Length)
            .FirstOrDefault();
        if (dict is null)
        {
            return "目录里要有字典文本(ppocr_keys_v1.txt)。";
        }

        try
        {
            Directory.CreateDirectory(_modelDir);
            File.Copy(onnxFiles[0], RecModelPath, overwrite: true);   // 最大的是识别模型。
            File.Copy(onnxFiles[1], DetModelPath, overwrite: true);
            File.Copy(dict, DictPath, overwrite: true);
            return null;
        }
        catch (IOException ex)
        {
            return $"导入失败:{ex.Message}";
        }
    }

    public void Uninstall()
    {
        foreach (var file in new[] { DetModelPath, RecModelPath, DictPath })
        {
            if (File.Exists(file))
            {
                File.Delete(file);
            }
        }
    }
}
