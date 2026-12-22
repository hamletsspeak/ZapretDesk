param([string]$Output="..\release\ZapretDesk-2.1.1.exe", [switch]$Verify)
$ErrorActionPreference="Stop"
Push-Location $PSScriptRoot
try {
    $fx="$env:windir/Microsoft.NET/Framework64/v4.0.30319"
    $icons=Get-ChildItem Icons/*.png | ForEach-Object { "/resource:"+$_.FullName+","+$_.Name }
    $refs=@("System.Xaml","System.Xml.Linq","System.Runtime.Serialization","System.ServiceProcess","System.Net.Http","System.IO.Compression","System.Windows.Forms","System.Drawing") | ForEach-Object { "/r:"+$_+".dll" }
    $common=@("/nologo","/optimize+","/codepage:65001","/win32manifest:app.manifest","/win32icon:Icons/ZapretDesk.ico",
        "/resource:Icons/ZapretDesk.ico,ZapretDesk.ico","/resource:ZapretPixel.ttf,ZapretPixel.ttf","/resource:Dashboard.xaml,Dashboard.xaml",
        "/r:$fx/WPF/PresentationFramework.dll","/r:$fx/WPF/PresentationCore.dll","/r:$fx/WPF/WindowsBase.dll")
    $buildDir=New-Item -ItemType Directory -Path (Join-Path ([System.IO.Path]::GetTempPath()) ("ZapretDeskBuild-" + [guid]::NewGuid()))
    $candidate=Join-Path $buildDir.FullName "ZapretDesk.exe"
    & "$fx/csc.exe" @common /target:winexe "/out:$candidate" @icons @refs *.cs
    if($LASTEXITCODE){throw "Build failed ($LASTEXITCODE)"}
    if($Verify) {
        $testExe=Join-Path $buildDir.FullName "DeskTests.exe"
        & "$fx/csc.exe" @common /target:exe /main:DeskTests "/out:$testExe" @icons @refs *.cs ..\tests\*.cs
        if($LASTEXITCODE){throw "Test build failed ($LASTEXITCODE)"}
        & $testExe
        if($LASTEXITCODE){throw "Tests failed ($LASTEXITCODE)"}
        New-Item -ItemType Directory -Force -Path bin\preview | Out-Null
        Copy-Item -Path (Join-Path $buildDir.FullName "preview\*.png") -Destination bin\preview -Force
    }
    $outputPath=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $outputPath) | Out-Null
    Copy-Item -LiteralPath $candidate -Destination $outputPath -Force
    Write-Output $outputPath
} finally {
    if($buildDir) {
        Get-ChildItem -LiteralPath $buildDir.FullName -File | Remove-Item
        $preview=Join-Path $buildDir.FullName "preview"
        if(Test-Path -LiteralPath $preview) {
            Get-ChildItem -LiteralPath $preview -File | Remove-Item
            Remove-Item -LiteralPath $preview
        }
        Remove-Item -LiteralPath $buildDir.FullName
    }
    Pop-Location
}

