$ErrorActionPreference = "Stop"

$repoRoot = $PSScriptRoot
$projectPath = Join-Path $repoRoot "src\AiManager\AiManager.csproj"
$publishDir = Join-Path $repoRoot "publish\win-x64"
$installDir = Join-Path $env:LOCALAPPDATA "ai-manager"

Get-Process -Name "ai-manager" -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 300

& dotnet publish $projectPath -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o $publishDir
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

New-Item -ItemType Directory -Force -Path $installDir | Out-Null
Get-ChildItem -Path $publishDir -File | ForEach-Object {
    Copy-Item -Path $_.FullName -Destination (Join-Path $installDir $_.Name) -Force
}

$userPath = [Environment]::GetEnvironmentVariable("Path", "User")
$entries = if ([string]::IsNullOrWhiteSpace($userPath)) { @() } else { $userPath -split ';' | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } }
$alreadyInPath = $entries | Where-Object { $_.TrimEnd('\') -ieq $installDir.TrimEnd('\') }
if (-not $alreadyInPath) {
    $newPath = ($entries + $installDir) -join ';'
    [Environment]::SetEnvironmentVariable("Path", $newPath, "User")
}

$exePath = Join-Path $installDir "ai-manager.exe"
$programsDir = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs"
if (Test-Path $programsDir) {
    $shortcutPath = Join-Path $programsDir "ai-manager.lnk"
    $wsh = New-Object -ComObject WScript.Shell
    $shortcut = $wsh.CreateShortcut($shortcutPath)
    $shortcut.TargetPath = $exePath
    $shortcut.WorkingDirectory = $env:USERPROFILE
    $shortcut.IconLocation = "$exePath,0"
    $shortcut.Save()
}

Write-Output "Installed ai-manager to $installDir"
