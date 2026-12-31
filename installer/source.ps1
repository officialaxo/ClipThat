# Packs the source into dist\release\ClipThat-source-<version>.zip. Only what is listed here goes in, so private notes never can.
param([string]$Output = "$PSScriptRoot\..\dist\release")
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath("$PSScriptRoot\..")
$version = ([xml](Get-Content "$root\Directory.Build.props")).Project.PropertyGroup[0].Version
$listed = 'src', 'tests', 'assets', 'lib', 'docs', 'installer', 'build.ps1', 'Directory.Build.props', 'README.md', 'CHANGELOG.md', 'LICENSE', '.gitignore', '.gitattributes'
$null = New-Item -ItemType Directory -Force $Output
$zip = "$([IO.Path]::GetFullPath($Output))\ClipThat-source-$version.zip"
if (Test-Path $zip) { Remove-Item $zip }
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::Open($zip, 'Create')
try {
    foreach ($file in $listed | ForEach-Object { Get-ChildItem "$root\$_" -Recurse -File -Force }) {
        $name = $file.FullName.Substring($root.Length).TrimStart('\').Replace('\', '/')
        if ($name -match '(^|/)(bin|obj)/|\.user$') { continue }
        $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, "ClipThat/$name", 'Optimal')
    }
}
finally { $archive.Dispose() }
"$([IO.Path]::GetFileName($zip))  $([math]::Round((Get-Item $zip).Length / 1MB, 1)) MB"
