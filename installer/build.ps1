# Builds dist\release\ClipThat-Setup-<version>.exe. Needs the .NET 10 SDK and Inno Setup 7 (https://jrsoftware.org/isinfo.php).
param([string]$InnoSetup, [string]$Version, [string]$Output = "$PSScriptRoot\..\dist\release")
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath("$PSScriptRoot\..")
if (-not $Version) { $Version = ([xml](Get-Content "$root\Directory.Build.props")).Project.PropertyGroup[0].Version }
if (-not $InnoSetup) {
    $InnoSetup = "$env:LOCALAPPDATA\Programs\Inno Setup 7", "$env:ProgramFiles\Inno Setup 7", "${env:ProgramFiles(x86)}\Inno Setup 7" |
        ForEach-Object { "$_\ISCC.exe" } | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $InnoSetup -or -not (Test-Path $InnoSetup)) { throw 'Inno Setup 7 was not found. Install it, or pass the path of ISCC.exe with -InnoSetup.' }

$files = "$root\installer\obj\files"
if (Test-Path $files) { Remove-Item $files -Recurse -Force }
# .NET is included, so people don't have to install it.
dotnet publish "$root\src\ClipThat.App\ClipThat.App.csproj" -c Release -r win-x64 --self-contained true -o $files --nologo -v q -p:DebugType=none "-p:Version=$Version"
if ($LASTEXITCODE -ne 0) { throw 'ClipThat did not build.' }

# The licenses of everything inside.
Copy-Item "$root\LICENSE" "$files\LICENSE.txt"
$runtime = (Get-Content "$files\ClipThat.runtimeconfig.json" -Raw | ConvertFrom-Json).runtimeOptions.includedFrameworks
$packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { "$env:USERPROFILE\.nuget\packages" }
foreach ($part in $runtime) {
    $pack = "$packages\$($part.name.ToLower()).runtime.win-x64\$($part.version)"
    foreach ($text in 'LICENSE.TXT', 'LICENSE', 'THIRD-PARTY-NOTICES.TXT') {
        if (Test-Path "$pack\$text") { Copy-Item "$pack\$text" "$files\$($part.name) $([IO.Path]::GetFileNameWithoutExtension($text)).txt" }
    }
}

$null = New-Item -ItemType Directory -Force $Output
& $InnoSetup /Q "/DVersion=$Version" "/DRoot=$root" "/DFiles=$files" "/DOutput=$([IO.Path]::GetFullPath($Output))" "$PSScriptRoot\ClipThat.iss"
if ($LASTEXITCODE -ne 0) { throw 'The installer did not build.' }
$setup = Get-Item "$Output\ClipThat-Setup-$Version.exe"
"$($setup.Name)  $([math]::Round($setup.Length / 1MB, 1)) MB  SHA-256 $((Get-FileHash $setup).Hash.ToLower())"
