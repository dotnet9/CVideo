# 生成各工程的 Localization 强类型键(Language.tt → Language.g.cs)。
# 用法:pwsh tools/generate-localization-keys.ps1 [-Check]
# 逐工程调用 TextTransform(T4);需要 VS 或 dotnet-t4(win: dotnet tool install -g dotnet-t4)。
param([switch]$Check)

$ErrorActionPreference = "Stop"

$projects = @(
    "src/CVideo.Shell/Localization/Language.tt",
    "src/CVideo.Modules.Video/Localization/Language.tt"
)

# 找 T4 转换器:优先 dotnet-t4(全局工具),其次 VS TextTransform.exe
$t4 = $null
if (Get-Command t4 -ErrorAction SilentlyContinue) { $t4 = "t4" }
else {
    $vsRoot = ${env:ProgramFiles(x86)}
    if (-not $vsRoot) { $vsRoot = $env:ProgramFiles }
    $candidate = Get-ChildItem "$vsRoot\Microsoft Visual Studio" -Recurse -Filter "TextTransform.exe" -ErrorAction SilentlyContinue |
        Select-Object -First 1 -ExpandProperty FullName
    if ($candidate) { $t4 = $candidate }
}

if (-not $t4) {
    Write-Host "未找到 T4 转换器(dotnet-t4 或 VS TextTransform.exe)。"
    Write-Host "安装:dotnet tool install -g dotnet-t4"
    exit 1
}

foreach ($tt in $projects) {
    if (-not (Test-Path $tt)) {
        Write-Host "跳过(不存在):$tt"
        continue
    }

    $outFile = $tt -replace '\.tt$', '.g.cs'
    $before = if (Test-Path $outFile) { Get-FileHash $outFile } else { $null }

    if ($t4 -eq "t4") { t4 $tt -o $outFile }
    else { & $t4 $tt -out $outFile }

    $after = if (Test-Path $outFile) { Get-FileHash $outFile } else { $null }

    $changed = ($before -ne $after)
    if ($Check -and $changed) {
        Write-Host "✗ $outFile 与 en-US.json 不同步(先运行不带 -Check 的本脚本重新生成)。"
        exit 1
    }
    Write-Host ($(if ($changed) { "✓ 生成" } else { "= 未变" }) + ": $outFile")
}

Write-Host "本地化键生成完成。"
