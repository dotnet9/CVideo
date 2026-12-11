namespace CVideo.Infrastructure.Intelligence;

/// <summary>
/// 本地模型仓库:SigLIP2 ONNX 放用户目录 ~/.cvideo/models/siglip2,不随图库迁移;
/// 从本地目录离线导入(网络下载由用户自备),原子替换,失败不动旧模型。
/// </summary>
public sealed class ModelStore
{
    private readonly string _modelDir;

    public ModelStore(string? modelDir = null)
    {
        _modelDir = modelDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".cvideo", "models", "siglip2");
    }

    /// <summary>ONNX 模型落位路径;未安装时文件不存在。</summary>
    public string ModelPath => Path.Combine(_modelDir, "model.onnx");

    /// <summary>模型已安装即可用;标签库与分词器随应用包。</summary>
    public bool IsInstalled => File.Exists(ModelPath);

    /// <summary>从目录导入第一个 .onnx(名字不限);成功返回路径,失败返回 null。</summary>
    public string? ImportFromDirectory(string sourceDir)
    {
        if (!Directory.Exists(sourceDir))
        {
            return null;
        }

        var source = Directory.EnumerateFiles(sourceDir, "*.onnx", SearchOption.TopDirectoryOnly)
            .OrderByDescending(f => new FileInfo(f).Length)
            .FirstOrDefault();
        if (source is null)
        {
            return null;
        }

        Directory.CreateDirectory(_modelDir);
        var staging = ModelPath + ".downloading";
        File.Copy(source, staging, overwrite: true);
        try
        {
            // 原子替换:改名瞬间生效,中途失败旧模型仍在。
            File.Move(staging, ModelPath, overwrite: true);
            return ModelPath;
        }
        catch (IOException)
        {
            try
            {
                File.Delete(staging);
            }
            catch (IOException)
            {
                // 清理失败不掩盖导入结果。
            }

            return null;
        }
    }

    /// <summary>卸载:只删模型文件,标签库/分词器随包不受影响。</summary>
    public void Uninstall()
    {
        if (File.Exists(ModelPath))
        {
            File.Delete(ModelPath);
        }
    }
}
