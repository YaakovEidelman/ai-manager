$ErrorActionPreference = "Stop"

$repoRoot = $PSScriptRoot
$projectPath = Join-Path $repoRoot "src\AiManager\AiManager.csproj"
$hostProjectPath = Join-Path $repoRoot "src\AiManager.Host\AiManager.Host.csproj"
$publishDir = Join-Path $repoRoot "publish\win-x64"
$hostPublishDir = Join-Path $repoRoot "publish\win-x64-host"
$installDir = Join-Path $env:LOCALAPPDATA "ai-manager"

Get-Process -Name "ai-manager" -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 300

& dotnet publish $projectPath -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o $publishDir
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

& dotnet publish $hostProjectPath -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o $hostPublishDir
if ($LASTEXITCODE -ne 0) {
    exit $LASTEXITCODE
}

New-Item -ItemType Directory -Force -Path $installDir | Out-Null
Get-ChildItem -Path $publishDir -File | Where-Object { $_.Extension -ne ".pdb" } | ForEach-Object {
    Copy-Item -Path $_.FullName -Destination (Join-Path $installDir $_.Name) -Force
}

Get-ChildItem -Path $installDir -Filter "*.pdb" -File -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -notlike "ai-manager-host*" } |
    ForEach-Object {
        Remove-Item -Path $_.FullName -Force -ErrorAction SilentlyContinue
    }

$hostExe = Join-Path $installDir "ai-manager-host.exe"
$oldHostExe = "$hostExe.old"
Remove-Item -Path $oldHostExe -Force -ErrorAction SilentlyContinue
if ((Test-Path $hostExe) -and -not (Test-Path $oldHostExe)) {
    Move-Item -Path $hostExe -Destination $oldHostExe
}
Copy-Item -Path (Join-Path $hostPublishDir "ai-manager-host.exe") -Destination $hostExe -Force
Remove-Item -Path $oldHostExe -Force -ErrorAction SilentlyContinue
if (Get-Process -Name "ai-manager-host" -ErrorAction SilentlyContinue) {
    Write-Output "The running ai-manager-host was left alone so live chats stay open. The new version is used the next time the host starts."
}

$runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
Set-ItemProperty -Path $runKey -Name "ai-manager-host" -Value "conhost.exe --headless `"$hostExe`""

$userPath = [Environment]::GetEnvironmentVariable("Path", "User")
$entries = if ([string]::IsNullOrWhiteSpace($userPath)) { @() } else { $userPath -split ';' | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } }
$alreadyInPath = $entries | Where-Object { $_.TrimEnd('\') -ieq $installDir.TrimEnd('\') }
if (-not $alreadyInPath) {
    $newPath = ($entries + $installDir) -join ';'
    [Environment]::SetEnvironmentVariable("Path", $newPath, "User")
}

$exePath = Join-Path $installDir "ai-manager.exe"
$wsh = New-Object -ComObject WScript.Shell
$programsDir = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs"
if (Test-Path $programsDir) {
    $shortcutPath = Join-Path $programsDir "ai-manager.lnk"
    $shortcut = $wsh.CreateShortcut($shortcutPath)
    $shortcut.TargetPath = $exePath
    $shortcut.WorkingDirectory = $env:USERPROFILE
    $shortcut.IconLocation = "$exePath,0"
    $shortcut.Save()
}

$taskbarDir = Join-Path $env:APPDATA "Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar"
if (Test-Path $taskbarDir) {
    Get-ChildItem -Path $taskbarDir -Filter "*.lnk" -File | ForEach-Object {
        $shortcut = $wsh.CreateShortcut($_.FullName)
        if ($shortcut.TargetPath -and
            $shortcut.TargetPath.EndsWith("\ai-manager.exe", [StringComparison]::OrdinalIgnoreCase) -and
            -not $shortcut.TargetPath.Equals($exePath, [StringComparison]::OrdinalIgnoreCase)) {
            $shortcut.TargetPath = $exePath
            $shortcut.WorkingDirectory = $env:USERPROFILE
            $shortcut.IconLocation = "$exePath,0"
            $shortcut.Save()
        }
    }
}

Write-Output "Installed ai-manager to $installDir"
