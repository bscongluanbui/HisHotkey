param(
    [Parameter(Mandatory = $true)]
    [string]$Version,
    [string]$Notes = "",
    [string]$NotesFile = "",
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

if (-not [string]::IsNullOrWhiteSpace($NotesFile) -and (Test-Path -LiteralPath $NotesFile)) {
    $Notes = [System.IO.File]::ReadAllText($NotesFile, [System.Text.Encoding]::UTF8)
}
if ([string]::IsNullOrWhiteSpace($Notes)) {
    $Notes = "Ban phat hanh HisHotkey $tag"
}

Write-Host "1. Cap nhat version trong AssemblyInfo.cs -> $clean.0"
$asmText = Get-Content -Path $asmPath -Raw -Encoding UTF8
$asmText = $asmText -replace 'AssemblyVersion\("[^"]+"\)', "AssemblyVersion(`"$clean.0`")"
$asmText = $asmText -replace 'AssemblyFileVersion\("[^"]+"\)', "AssemblyFileVersion(`"$clean.0`")"
Set-Content -Path $asmPath -Value $asmText -Encoding UTF8 -NoNewline

Write-Host "2. Dung tien trinh cu & bien dich Release..."
Stop-Process -Name "HisHotkey", "HisQuickHistory", "HisStats" -Force -ErrorAction SilentlyContinue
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
$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
$sha = (Get-FileHash -Path $exePath -Algorithm SHA256).Hash.ToLowerInvariant()
$manifest = [ordered]@{
    version = $clean
    downloadUrl = "https://github.com/$Repo/releases/download/$tag/HisHotkey.exe"
    sha256 = $sha
    releaseNotes = $Notes
    publishedAt = (Get-Date).ToUniversalTime().ToString("o")
}
$manifestJson = $manifest | ConvertTo-Json -Depth 4
[System.IO.File]::WriteAllText($manifestPath, $manifestJson, $utf8NoBom)

Write-Host "5. Xuat ban GitHub Release $tag..."
$gh = "gh"
$pluginGh = Join-Path $env:USERPROFILE ".gemini\config\plugins\github\skills\github\scripts\gh.cmd"
if (Test-Path $pluginGh) { $gh = $pluginGh }
$notesPath = Join-Path $env:TEMP ("hishotkey_notes_" + [Guid]::NewGuid().ToString("N") + ".md")
try {
    [System.IO.File]::WriteAllText($notesPath, $Notes, $utf8NoBom)
    & $gh release create $tag $exePath $manifestPath -R $Repo --target main --title "HisHotkey $tag" --notes-file $notesPath
    if ($LASTEXITCODE -ne 0) { throw "Tao GitHub Release that bai ($LASTEXITCODE)." }
}
finally {
    if (Test-Path $notesPath) { Remove-Item -Path $notesPath -Force -ErrorAction SilentlyContinue }
}

Write-Host "HOAN TAT! Endpoint: https://github.com/$Repo/releases/latest/download/version.json"
