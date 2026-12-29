param(
    [Parameter(Mandatory = $true)]
    [string]$Version,
    [string]$Notes = "",
    [string]$Repo = "bscongluanbui/HisHotkey"
)

$ErrorActionPreference = "Stop"

$clean = $Version.TrimStart('v', 'V').Trim()
if ($clean -notmatch '^\d+\.\d+\.\d+$') {
    throw "Version phai co dang X.Y.Z (vi du: 1.0.1)."
}
$tag = "v$clean"
$root = Split-Path -Parent $PSScriptRoot
$asmPath = Join-Path $root "src\Properties\AssemblyInfo.cs"
$csproj = Join-Path $root "HisHotkey.csproj"
$exePath = Join-Path $root "HisHotkey.exe"
$updatesDir = Join-Path $root "updates"
$manifestPath = Join-Path $updatesDir "version.json"

if ([string]::IsNullOrWhiteSpace($Notes)) {
    $Notes = "Ban phat hanh HisHotkey $tag"
}

Write-Host "1. Cap nhat version trong AssemblyInfo.cs -> $clean.0"
$asmText = Get-Content -Path $asmPath -Raw -Encoding UTF8
$asmText = $asmText -replace 'AssemblyVersion\("[^"]+"\)', "AssemblyVersion(`"$clean.0`")"
$asmText = $asmText -replace 'AssemblyFileVersion\("[^"]+"\)', "AssemblyFileVersion(`"$clean.0`")"
Set-Content -Path $asmPath -Value $asmText -Encoding UTF8 -NoNewline

Write-Host "2. Dung tien trinh cu & bien dich Release..."
Stop-Process -Name "HisHotkey", "HisQuickHistory" -Force -ErrorAction SilentlyContinue
$msbuild = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe"
if (-not (Test-Path $msbuild)) {
    $msbuild = "C:\Windows\Microsoft.NET\Framework\v4.0.30319\MSBuild.exe"
}
& $msbuild $csproj /p:Configuration=Release /t:Rebuild /v:minimal
if ($LASTEXITCODE -ne 0) { throw "MSBuild that bai ($LASTEXITCODE)." }

Write-Host "3. Chay --self-test..."
$p = Start-Process -FilePath $exePath -ArgumentList "--self-test" -Wait -PassThru -NoNewWindow
if ($p.ExitCode -ne 0) { throw "Self-test that bai ($($p.ExitCode)). Huy phat hanh!" }

Write-Host "4. Tinh SHA-256 & tao version.json..."
if (-not (Test-Path $updatesDir)) { New-Item -ItemType Directory -Path $updatesDir | Out-Null }
$sha = (Get-FileHash -Path $exePath -Algorithm SHA256).Hash.ToLowerInvariant()
$manifest = [ordered]@{
    version = $clean
    downloadUrl = "https://github.com/$Repo/releases/download/$tag/HisHotkey.exe"
    sha256 = $sha
    releaseNotes = $Notes
    publishedAt = (Get-Date).ToUniversalTime().ToString("o")
}
$manifest | ConvertTo-Json -Depth 4 | Set-Content -Path $manifestPath -Encoding UTF8

Write-Host "5. Xuat ban GitHub Release $tag..."
$gh = "gh"
$pluginGh = Join-Path $env:USERPROFILE ".gemini\config\plugins\github\skills\github\scripts\gh.cmd"
if (Test-Path $pluginGh) { $gh = $pluginGh }
& $gh release create $tag $exePath $manifestPath -R $Repo --title "HisHotkey $tag" --notes $Notes
if ($LASTEXITCODE -ne 0) { throw "Tao GitHub Release that bai ($LASTEXITCODE)." }

Write-Host "HOAN TAT! Endpoint: https://github.com/$Repo/releases/latest/download/version.json"
