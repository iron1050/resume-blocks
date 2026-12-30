# Builds dist\ResumeBlocks.msix, signed with this PC's own "Resume Blocks Dev" certificate (made on first run).
# The package carries .NET, so it needs nothing else installed. Each build gets a newer version, so it installs as an update.
# Run it with PowerShell 7 (pwsh).
$ErrorActionPreference = 'Stop'; $PSNativeCommandUseErrorActionPreference = $true
$root = Split-Path $PSScriptRoot; $dist = "$root\dist"; $layout = "$dist\layout"; $subject = 'CN=Resume Blocks Dev'
if (Test-Path $layout) { Remove-Item $layout -Recurse -Force }

dotnet publish "$root\ResumeBlocks" -c Release -r win-x64 --self-contained -p:DebugType=none -p:Msix=true -o $layout -v q -nologo
$packages = (dotnet nuget locals global-packages --list) -replace '^.*?: ', ''
$tools = (Get-ChildItem "$packages\microsoft.windows.sdk.buildtools\10.0.28000.2705\bin\*\x64\makeappx.exe" | Select-Object -Last 1).DirectoryName

# Icons, drawn at every size Windows asks for so none is a blurry resize.
Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory "$layout\Assets" | Out-Null
function Save-Icon($name, [int]$size, [double]$fill = 1) {
    $bitmap = [Drawing.Bitmap]::new($size, $size); $g = [Drawing.Graphics]::FromImage($bitmap); $g.SmoothingMode = 'AntiAlias'
    $k = $size * $fill / 208; $g.TranslateTransform($size / 2, $size / 2); $g.ScaleTransform($k, $k); $g.TranslateTransform(-128.5, -128.5)
    foreach ($bar in @(25, 25, 207, '#1E4F8B'), @(57, 98.5, 175, '#4A8BDA'), @(25, 172, 207, '#1E4F8B')) {
        $x, $y, $w, $color = $bar; $r = 28; $h = 60; $path = [Drawing.Drawing2D.GraphicsPath]::new()
        $path.AddArc($x, $y, $r, $r, 180, 90); $path.AddArc($x + $w - $r, $y, $r, $r, 270, 90)
        $path.AddArc($x + $w - $r, $y + $h - $r, $r, $r, 0, 90); $path.AddArc($x, $y + $h - $r, $r, $r, 90, 90); $path.CloseFigure()
        $g.FillPath([Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml($color)), $path)
    }
    $g.Dispose(); $bitmap.Save("$layout\Assets\$name.png"); $bitmap.Dispose()
}
foreach ($scale in 100, 125, 150, 200, 400) {
    Save-Icon "StoreLogo.scale-$scale" (50 * $scale / 100) .8
    Save-Icon "Square150x150Logo.scale-$scale" (150 * $scale / 100) .42
    Save-Icon "Square44x44Logo.scale-$scale" (44 * $scale / 100) .8
}
foreach ($size in 16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 256) {
    foreach ($form in '', '_altform-unplated', '_altform-lightunplated') { Save-Icon "Square44x44Logo.targetsize-$size$form" $size .94 }
}

$now = Get-Date; $version = "$($now.Year).$($now.Month).$($now.Day).$($now.Hour * 60 + $now.Minute)"
$manifest = [IO.File]::ReadAllText("$PSScriptRoot\AppxManifest.xml").Replace('Version="0.0.0.0"', "Version=`"$version`"")
[IO.File]::WriteAllText("$layout\AppxManifest.xml", $manifest)
& "$tools\makepri.exe" createconfig /cf "$dist\priconfig.xml" /dq en-us /pv 10.0.0 /o | Out-Null
& "$tools\makepri.exe" new /pr $layout /cf "$dist\priconfig.xml" /mn "$layout\AppxManifest.xml" /of "$layout\resources.pri" /o | Out-Null
Remove-Item "$dist\priconfig.xml"
& "$tools\makeappx.exe" pack /d $layout /p "$dist\ResumeBlocks.msix" /o | Out-Null

$certificate = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert |
    Where-Object { $_.Subject -eq $subject -and $_.HasPrivateKey -and $_.NotAfter -gt $now } | Select-Object -First 1
if (!$certificate) {
    $certificate = New-SelfSignedCertificate -Type Custom -Subject $subject -FriendlyName 'Resume Blocks package signing' -KeyUsage DigitalSignature `
        -KeyExportPolicy NonExportable -CertStoreLocation Cert:\CurrentUser\My -NotAfter $now.AddYears(5) `
        -TextExtension '2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}'
}
& "$tools\signtool.exe" sign /q /fd SHA256 /sha1 $certificate.Thumbprint "$dist\ResumeBlocks.msix"
Export-Certificate -Cert $certificate -FilePath "$dist\ResumeBlocks.cer" | Out-Null
"Built $dist\ResumeBlocks.msix, version $version"
