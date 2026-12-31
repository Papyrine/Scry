# Writes what Brindle.AppHost describes for Azure as Bicep, into deploy/bicep, and signs in to
# nothing: no subscription is asked for and nothing is created.
#
# The folder is committed. It is what a deployment would make, in a form that can be read, so a
# change to the deployment is a difference in a pull request. CI runs this and fails where the
# folder then differs from what was committed.
#
#   ./showcase/deploy/publish.ps1
[CmdletBinding()]
param()

$ErrorActionPreference = 'Stop'
$showcase = Split-Path $PSScriptRoot -Parent
$output = Join-Path $PSScriptRoot 'bicep'

Push-Location $showcase
try {
    dotnet tool restore
    if ($LASTEXITCODE -ne 0) {
        throw 'dotnet tool restore failed'
    }

    # Emptied first, so that a module the description no longer has does not stay behind.
    if (Test-Path $output) {
        Remove-Item $output -Recurse -Force
    }

    dotnet aspire publish `
        --apphost Brindle.AppHost/Brindle.AppHost.csproj `
        --output-path $output `
        --non-interactive `
        --nologo
    if ($LASTEXITCODE -ne 0) {
        throw 'aspire publish failed'
    }
}
finally {
    Pop-Location
}

$modules = Get-ChildItem $output -Recurse -Filter *.bicep
"Wrote $($modules.Count) Bicep files to $output"
