namespace CVideo.Infrastructure.Intelligence;

/// <summary>
/// 人脸模型仓库:YuNet(检测)+ SFace(识别嵌入)两个 ONNX 放 ~/.cvideo/models/face;
/// 从本地目录离线导入,按体积区分(检测模型小、识别模型大,体量差一个数量级以上)。
/// </summary>
public sealed class FaceModelStore
{
    private readonly string _modelDir;

    public FaceModelStore(string? modelDir = null)
    {
        _modelDir = modelDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".cvideo", "models", "face");
    }

    public string DetModelPath => Path.Combine(_modelDir, "det.onnx");

    public string RecModelPath => Path.Combine(_modelDir, "rec.onnx");

    /// <summary>两个模型齐了才可用。</summary>
    public bool IsInstalled => File.Exists(DetModelPath) && File.Exists(RecModelPath);

    /// <summary>从目录导入:两个 .onnx,小者为检测、大者为识别;不齐时返回失败原因。</summary>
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
            return "目录里要有两个 ONNX(检测 + 识别);OpenCV Zoo 的 face_detection_yunet 与 face_recognition_sface 发布包里找。";
        }

        try
        {
            Directory.CreateDirectory(_modelDir);
            File.Copy(onnxFiles[0], RecModelPath, overwrite: true);  // 最大的是识别(SFace 约 37MB)。
            File.Copy(onnxFiles[^1], DetModelPath, overwrite: true); // 最小的是检测(YuNet 约 0.3MB)。
            return null;
        }
        catch (IOException ex)
        {
            return $"导入失败:{ex.Message}";
        }
    }

    public void Uninstall()
    {
        foreach (var file in new[] { DetModelPath, RecModelPath })
        {
            if (File.Exists(file))
            {
                File.Delete(file);
            }
        }
    }
}
