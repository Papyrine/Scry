# Puts everything LocalDB writes on the drive a build machine works on.
#
# A hosted Windows runner has two. LocalDB and EfLocalDb both write under the user's profile, which is
# on C:, where a small write that has to be on the disk before it returns takes four or five
# milliseconds. On the drive the work is done on, D:, it takes a fifth of one. A database's log is made
# of such writes, and with several suites each starting an instance at the same moment they queued for
# seconds: logins and statements ran out of their fifteen and thirty seconds, in a different few tests
# each time.
#
# For a build machine and nowhere else: it stops every SQL Server it finds and moves their files.
if ($env:GITHUB_ACTIONS -ne 'true') {
    throw 'This moves the files of every LocalDB instance on the machine, and is for a build machine alone.'
}

# Fails here, naming the reason, rather than sixty tests later as a connection timeout.
sqllocaldb info
if ($LASTEXITCODE -ne 0) {
    throw 'SQL Server LocalDB is not on this image, and the suites over a database need it (EfLocalDb).'
}

$root = Join-Path $env:RUNNER_TEMP 'LocalDb'
$instances = Join-Path $root 'Instances'
$data = Join-Path $root 'Data'
New-Item -ItemType Directory -Force $instances, $data | Out-Null

# The engine runs with fewer rights than the account that starts it, and has to write here.
icacls $root /grant '*S-1-1-0:(OI)(CI)F' | Out-Null
if ($LASTEXITCODE -ne 0) {
    throw "icacls failed: $LASTEXITCODE"
}

# Each instance's own databases: tempdb, and master, which every database made or attached is written
# down in. LocalDB takes their folder from the profile and cannot be told another, so that folder is
# made a junction to this one.
Get-Process sqlservr -ErrorAction SilentlyContinue | Stop-Process -Force -PassThru | Wait-Process
$profileInstances = Join-Path $env:LOCALAPPDATA 'Microsoft\Microsoft SQL Server Local DB\Instances'
if (Test-Path $profileInstances) {
    Copy-Item (Join-Path $profileInstances '*') $instances -Recurse -Force
    Remove-Item $profileInstances -Recurse -Force
}
New-Item -ItemType Directory -Force (Split-Path $profileInstances) | Out-Null
New-Item -ItemType Junction -Path $profileInstances -Target $instances | Out-Null

# The databases the tests make, which EfLocalDb puts where this says.
"LocalDBData=$data" >> $env:GITHUB_ENV
"LocalDB writes to $root"
