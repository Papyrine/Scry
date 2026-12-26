# What a browser downloads the first time it opens the staff app, and a limit on it.
#
# Publishes the gateway as a deployment does (Release, trimmed, every file compressed by the build)
# and adds up what a first visit is sent: each file in its Brotli form, which is the one a browser is
# given. Not a timing, so it is the same on every machine: a change that makes the app heavier shows
# here as a number that moved, and past the limit as a failure.
#
#   pwsh showcase/download-size.ps1
#   pwsh showcase/download-size.ps1 -Top 25
param(
    # The most a first visit may come to, in KiB of Brotli. Raise it on purpose, in the commit that
    # needs it, and say there what the bytes bought.
    [int] $LimitKiB = 3900,

    # How many of the largest files to list.
    [int] $Top = 12
)

$ErrorActionPreference = 'Stop'
$showcase = $PSScriptRoot
$output = Join-Path $showcase 'artifacts/gateway'

if (Test-Path $output) {
    Remove-Item $output -Recurse -Force
}

dotnet publish (Join-Path $showcase 'Brindle.Gateway') -c Release -p:GeneratePackageOnBuild=false -o $output --nologo -v quiet
if ($LASTEXITCODE -ne 0) {
    throw 'The gateway did not publish.'
}

$root = Join-Path $output 'wwwroot'
$files = Get-ChildItem $root -Recurse -File |
    Where-Object { $_.Extension -notin '.br', '.gz' } |

    # Of the three sets of language data, a browser is sent one, by the language it is set to. This
    # counts the one a browser set to English, French, Italian, German or Spanish is sent; the set
    # for Chinese, Japanese and Korean is about a hundred KiB more.
    Where-Object { $_.Name -notmatch '^icudt_(CJK|no_CJK)\.' } |
    ForEach-Object {
        $compressed = "$($_.FullName).br"
        [pscustomobject]@{
            File = [IO.Path]::GetRelativePath($root, $_.FullName).Replace('\', '/')
            Whole = $_.Length
            Sent = if (Test-Path $compressed) { (Get-Item $compressed).Length } else { $_.Length }
        }
    }

# A file with a hash in its name and the same file without one are one download: the page asks for
# the first. The build keeps both so that either address answers.
$hashed = '\.[a-z0-9]{10}(?=\.[a-z]+$)'
$sent = $files |
    Group-Object { $_.File -replace $hashed, '' } |
    ForEach-Object { $_.Group | Sort-Object Sent | Select-Object -First 1 }

$total = ($sent | Measure-Object Sent -Sum).Sum
$whole = ($sent | Measure-Object Whole -Sum).Sum

$sent |
    Sort-Object Sent -Descending |
    Select-Object -First $Top File, @{ n = 'KiB sent'; e = { [math]::Round($_.Sent / 1KB, 1) } }, @{ n = 'KiB whole'; e = { [math]::Round($_.Whole / 1KB, 1) } } |
    Format-Table -AutoSize

'{0} files, {1:n0} KiB sent of {2:n0} KiB whole. The limit is {3:n0} KiB.' -f $sent.Count, ($total / 1KB), ($whole / 1KB), $LimitKiB

if ($total / 1KB -gt $LimitKiB) {
    throw "The staff app's first visit is over its limit."
}
