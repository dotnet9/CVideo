namespace CVideo.Infrastructure.Intelligence;

/// <summary>
/// YOLO 模型仓库:单个检测 ONNX 放 ~/.cvideo/models/yolo/model.onnx,
/// 从本地目录离线导入(取最大的 .onnx;v8n/v11n 约 6MB)。
/// </summary>
public sealed class YoloModelStore
{
    private readonly string _modelDir;

    public YoloModelStore(string? modelDir = null)
    {
        _modelDir = modelDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".cvideo", "models", "yolo");
    }

    public string ModelPath => Path.Combine(_modelDir, "model.onnx");

    public bool IsInstalled => File.Exists(ModelPath);

    /// <summary>从目录导入:取最大的一个 .onnx;目录里没有给失败原因。</summary>
    public string? ImportFromDirectory(string sourceDir)
    {
        if (!Directory.Exists(sourceDir))
        {
            return "目录不存在。";
        }

        var onnx = Directory.EnumerateFiles(sourceDir, "*.onnx", SearchOption.TopDirectoryOnly)
            .OrderByDescending(f => new FileInfo(f).Length)
            .FirstOrDefault();
        if (onnx is null)
        {
            return "目录里要有检测模型 ONNX(yolov8n / yolo11n 导出,约 6MB)。";
        }

        try
        {
            Directory.CreateDirectory(_modelDir);
            File.Copy(onnx, ModelPath, overwrite: true);
            return null;
        }
        catch (IOException ex)
        {
            return $"导入失败:{ex.Message}";
        }
    }

    public void Uninstall()
    {
        if (File.Exists(ModelPath))
        {
            File.Delete(ModelPath);
        }
    }
}
