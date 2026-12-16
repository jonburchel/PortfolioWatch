## Wait for any current process to flush + close gracefully (settings.json saves on every state change,
## but CloseMainWindow gives WPF a moment to finish any in-flight save before the bits get replaced).
$proc = Get-Process -Name "PortfolioWatch" -ErrorAction SilentlyContinue
if ($proc) {
    Write-Host "Asking running PortfolioWatch to close gracefully..."
    foreach ($p in $proc) {
        try { $p.CloseMainWindow() | Out-Null } catch {}
    }
    Start-Sleep -Seconds 2
    $proc = Get-Process -Name "PortfolioWatch" -ErrorAction SilentlyContinue
    if ($proc) {
        Write-Host "Forcing close..."
        foreach ($p in $proc) {
            try { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue } catch {}
        }
        Start-Sleep -Seconds 1
    }
}

# publish.ps1
clear
$project = "PortfolioWatch"
$releaseDir = "Releases"

# Clean previous builds
Write-Host "Cleaning project..."
dotnet clean
if (Test-Path $releaseDir) {
    Remove-Item -Path $releaseDir -Recurse -Force
}

# Framework-Dependent (Requires .NET 9)
# This version is smaller but requires the user to have .NET 9 runtime installed.
Write-Host "Publishing Framework-Dependent version..."
dotnet publish "PortfolioWatch/PortfolioWatch.csproj" -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o "$releaseDir/FrameworkDependent"

Write-Host "Publish complete. Builds are available in the '$releaseDir' folder."

# Deploy to auto-start location if it exists
$autoStartExe = "F:\jburchel\PortfolioWatch.exe"
if (Test-Path (Split-Path $autoStartExe)) {
    Copy-Item "$releaseDir\FrameworkDependent\PortfolioWatch.exe" $autoStartExe -Force
    Write-Host "Deployed to auto-start location: $autoStartExe"
}

.\Releases\FrameworkDependent\PortfolioWatch.exe