# Builds ClipThat into the dist folder, or another folder when one is given. Quit ClipThat from the tray first.
param([string]$Output = "$PSScriptRoot\dist")
$ErrorActionPreference = 'Stop'
$folder = [IO.Path]::GetFullPath($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Output)).TrimEnd('\') + '\'
if (Get-Process ClipThat, ClipThat.Engine -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($folder, 'OrdinalIgnoreCase') }) { throw 'ClipThat is open. Right-click it in the tray and choose Quit, then run this again.' }
foreach ($project in 'ClipThat.Engine', 'ClipThat.App') {
    dotnet publish "$PSScriptRoot\src\$project\$project.csproj" -c Release -o $Output --nologo -v q -p:DebugType=none
    if ($LASTEXITCODE -ne 0) { throw "$project did not build." }
}
