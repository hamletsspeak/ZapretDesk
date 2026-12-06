param([string]$Output="ZapretDesk.exe")
$ErrorActionPreference="Stop"
Push-Location $PSScriptRoot
try {
    $fx="$env:windir/Microsoft.NET/Framework64/v4.0.30319"
    $icons=Get-ChildItem Icons/*.png | ForEach-Object { "/resource:"+$_.FullName+","+$_.Name }
    $refs=@("System.Xaml","System.Xml.Linq","System.Runtime.Serialization","System.ServiceProcess","System.Net.Http","System.IO.Compression","System.Windows.Forms","System.Drawing") | ForEach-Object { "/r:"+$_+".dll" }
    & "$fx/csc.exe" /nologo /optimize+ /target:winexe /codepage:65001 "/out:$Output" /win32manifest:app.manifest /win32icon:Icons/ZapretDesk.ico /resource:Icons/ZapretDesk.ico,ZapretDesk.ico /resource:ZapretPixel.ttf,ZapretPixel.ttf /resource:Dashboard.xaml,Dashboard.xaml @icons "/r:$fx/WPF/PresentationFramework.dll" "/r:$fx/WPF/PresentationCore.dll" "/r:$fx/WPF/WindowsBase.dll" @refs *.cs
    if($LASTEXITCODE){throw "Build failed ($LASTEXITCODE)"}
} finally {Pop-Location}

