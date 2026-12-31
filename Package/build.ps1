# Builds the downloads in dist\, each for x64 and arm64. They carry .NET, so they need nothing else installed.
#   setup  ResumeBlocks-Setup-<arch>.exe      installer; needs Inno Setup 6: winget install JRSoftware.InnoSetup
#   zip    ResumeBlocks-Portable-<arch>.zip   unzip and run
#   msix   ResumeBlocks-<arch>.msix           signed with this PC's own "Resume Blocks Dev" certificate (made on first run)
# Run it with PowerShell 7. With no options it asks what to build:  pwsh Package\build.ps1
# With any option it does not ask, and builds all of whatever is left out:  pwsh Package\build.ps1 -Arch arm64 -Format zip
# The version comes from ResumeBlocks.csproj unless -Version is given.
param(
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version = ([xml](Get-Content "$PSScriptRoot\..\ResumeBlocks\ResumeBlocks.csproj")).SelectSingleNode('//Version').InnerText,
    [ValidateSet('x64', 'arm64')][string[]]$Arch = @('x64', 'arm64'),
    [ValidateSet('setup', 'zip', 'msix')][string[]]$Format = @('setup', 'zip', 'msix')
)
$ErrorActionPreference = 'Stop'; $PSNativeCommandUseErrorActionPreference = $true

if (!$PSBoundParameters.Count) {
    $choice = $Host.UI.PromptForChoice("Resume Blocks $Version", 'Which PCs is it for?', @(
        [Management.Automation.Host.ChoiceDescription]::new('&x64', 'Intel and AMD PCs, which is most of them')
        [Management.Automation.Host.ChoiceDescription]::new('&arm64', 'Snapdragon and other ARM PCs')
        [Management.Automation.Host.ChoiceDescription]::new('&Both')), 0)
    $Arch = @(@('x64'), @('arm64'), $Arch)[$choice]
    $choice = $Host.UI.PromptForChoice('', 'What should it make?', @(
        [Management.Automation.Host.ChoiceDescription]::new('&Setup.exe', 'Installer. Best for sharing')
        [Management.Automation.Host.ChoiceDescription]::new('&Zip', 'Portable: unzip and run')
        [Management.Automation.Host.ChoiceDescription]::new('&MSIX', 'Windows package. Each PC has to trust the certificate first')
        [Management.Automation.Host.ChoiceDescription]::new('&All')), 0)
    $Format = @(@('setup'), @('zip'), @('msix'), $Format)[$choice]
}

$root = Split-Path $PSScriptRoot; $dist = "$root\dist"; $subject = 'CN=Resume Blocks Dev'; $now = Get-Date
$msix = $Format -contains 'msix'; $built = @()

if ($Format -contains 'setup') {
    $iscc = "$env:LOCALAPPDATA\Programs", ${env:ProgramFiles(x86)}, $env:ProgramFiles |
        ForEach-Object { "$_\Inno Setup 6\ISCC.exe" } | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (!$iscc) { throw 'Inno Setup 6 is missing. Install it with: winget install JRSoftware.InnoSetup' }
}

# Icons for the MSIX, drawn at every size Windows asks for so none is a blurry resize.
Add-Type -AssemblyName System.Drawing
function Save-Icon($name, [int]$size, [double]$fill = 1) {
    $bitmap = [Drawing.Bitmap]::new($size, $size); $g = [Drawing.Graphics]::FromImage($bitmap); $g.SmoothingMode = 'AntiAlias'
    $k = $size * $fill / 208; $g.TranslateTransform($size / 2, $size / 2); $g.ScaleTransform($k, $k); $g.TranslateTransform(-128.5, -128.5)
    foreach ($bar in @(25, 25, 207, '#1E4F8B'), @(57, 98.5, 175, '#4A8BDA'), @(25, 172, 207, '#1E4F8B')) {
        $x, $y, $w, $color = $bar; $r = 28; $h = 60; $path = [Drawing.Drawing2D.GraphicsPath]::new()
        $path.AddArc($x, $y, $r, $r, 180, 90); $path.AddArc($x + $w - $r, $y, $r, $r, 270, 90)
        $path.AddArc($x + $w - $r, $y + $h - $r, $r, $r, 0, 90); $path.AddArc($x, $y + $h - $r, $r, $r, 90, 90); $path.CloseFigure()
        $g.FillPath([Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml($color)), $path)
    }
    $g.Dispose(); $bitmap.Save("$app\Assets\$name.png"); $bitmap.Dispose()
}

foreach ($a in $Arch) {
    $app = "$dist\$a\Resume Blocks"
    if (Test-Path "$dist\$a") { Remove-Item "$dist\$a" -Recurse -Force }
    dotnet publish "$root\ResumeBlocks" -c Release -r "win-$a" --self-contained -p:DebugType=none "-p:Version=$Version" "-p:Msix=$msix" -o $app -v q -nologo

    # Everything that ships has to carry its license. The fonts' own are already in Fonts\.
    $dotnet = Split-Path (Get-Command dotnet).Source
    Copy-Item "$PSScriptRoot\licenses" "$app\Licenses" -Recurse
    Copy-Item "$root\LICENSE" "$app\Licenses\Resume Blocks.txt"
    Copy-Item "$dotnet\LICENSE.txt" "$app\Licenses\dotnet.txt"
    Copy-Item "$dotnet\ThirdPartyNotices.txt" "$app\Licenses\dotnet notices.txt"

    if ($Format -contains 'zip') {
        Compress-Archive $app "$dist\ResumeBlocks-Portable-$a.zip" -Force
        $built += "ResumeBlocks-Portable-$a.zip"
    }
    if ($Format -contains 'setup') {
        & $iscc /Qp "/DVersion=$Version" "/DArch=$a" "/DSource=$app" "$PSScriptRoot\setup.iss"
        $built += "ResumeBlocks-Setup-$a.exe"
    }
    if ($msix) { # last, because it adds files to the app folder
        $packages = (dotnet nuget locals global-packages --list) -replace '^.*?: ', ''
        $tools = (Get-ChildItem "$packages\microsoft.windows.sdk.buildtools\10.0.28000.2705\bin\*\x64\makeappx.exe" | Select-Object -Last 1).DirectoryName
        if (Test-Path "$dist\layout") { Remove-Item "$dist\layout" -Recurse -Force }
        Move-Item $app "$dist\layout"; $app = "$dist\layout" # a shorter path: the icon names run into the 260-character limit
        New-Item -ItemType Directory "$app\Assets" | Out-Null
        foreach ($scale in 100, 125, 150, 200, 400) {
            Save-Icon "StoreLogo.scale-$scale" (50 * $scale / 100) .8
            Save-Icon "Square150x150Logo.scale-$scale" (150 * $scale / 100) .42
            Save-Icon "Square44x44Logo.scale-$scale" (44 * $scale / 100) .8
        }
        foreach ($size in 16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 256) {
            foreach ($form in '', '_altform-unplated', '_altform-lightunplated') { Save-Icon "Square44x44Logo.targetsize-$size$form" $size .94 }
        }

        # Dated, so every build installs as an update over the one before.
        $stamp = "$($now.Year).$($now.Month).$($now.Day).$($now.Hour * 60 + $now.Minute)"
        $manifest = [IO.File]::ReadAllText("$PSScriptRoot\AppxManifest.xml").Replace('Version="0.0.0.0"', "Version=`"$stamp`"").Replace('"neutral"', "`"$a`"")
        [IO.File]::WriteAllText("$app\AppxManifest.xml", $manifest)
        & "$tools\makepri.exe" createconfig /cf "$dist\priconfig.xml" /dq en-us /pv 10.0.0 /o | Out-Null
        & "$tools\makepri.exe" new /pr $app /cf "$dist\priconfig.xml" /mn "$app\AppxManifest.xml" /of "$app\resources.pri" /o | Out-Null
        Remove-Item "$dist\priconfig.xml"
        & "$tools\makeappx.exe" pack /d $app /p "$dist\ResumeBlocks-$a.msix" /o | Out-Null

        $certificate = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert |
            Where-Object { $_.Subject -eq $subject -and $_.HasPrivateKey -and $_.NotAfter -gt $now } | Select-Object -First 1
        if (!$certificate) {
            $certificate = New-SelfSignedCertificate -Type Custom -Subject $subject -FriendlyName 'Resume Blocks package signing' -KeyUsage DigitalSignature `
                -KeyExportPolicy NonExportable -CertStoreLocation Cert:\CurrentUser\My -NotAfter $now.AddYears(5) `
                -TextExtension '2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}'
        }
        & "$tools\signtool.exe" sign /q /fd SHA256 /sha1 $certificate.Thumbprint "$dist\ResumeBlocks-$a.msix"
        Export-Certificate -Cert $certificate -FilePath "$dist\ResumeBlocks.cer" | Out-Null
        $built += "ResumeBlocks-$a.msix"
    }
}
$built | ForEach-Object { Get-Item "$dist\$_" } | Select-Object Name, @{ n = 'MB'; e = { [Math]::Round($_.Length / 1MB) } }
