# Puts LocalDB, and everything it writes, on the drive a build machine works on.
#
# A hosted Windows runner has two. LocalDB and EfLocalDb both write under the user's profile, which is
# on C:, where a small write that has to be on the disk before it returns takes four or five
# milliseconds. On the drive the work is done on, D:, it takes a fifth of one. A database's log is made
# of such writes, and with several suites each starting an instance at the same moment they queued for
# seconds: logins and statements ran out of their fifteen and thirty seconds, in a different few tests
# each time.
#
# Some runners' C: also has 8 KB physical sectors, and no version of SQL Server supports more than 4 KB.
# A file it opens there fails with error 5178 or 5179, and its own resource database, which is beside the
# program, with error 945. Their D: has had 4 KB ones. So the program goes there too, and the temp folder,
# for any database a test puts in it. Both drives' sizes are printed, to read a failure by.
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

fsutil fsinfo sectorinfo C:
fsutil fsinfo sectorinfo (Split-Path -Qualifier $env:RUNNER_TEMP)

$root = Join-Path $env:RUNNER_TEMP 'LocalDb'
$program = Join-Path $root 'Program'
$instances = Join-Path $root 'Instances'
$data = Join-Path $root 'Data'
$temp = Join-Path $root 'Temp'
New-Item -ItemType Directory -Force $program, $instances, $data, $temp | Out-Null

# The engine runs with fewer rights than the account that starts it, and has to write here.
icacls $root /grant '*S-1-1-0:(OI)(CI)F' | Out-Null
if ($LASTEXITCODE -ne 0) {
    throw "icacls failed: $LASTEXITCODE"
}

Get-Process sqlservr -ErrorAction SilentlyContinue | Stop-Process -Force -PassThru | Wait-Process

# The program, and the resource database beside it. Its folder is in the registry and in no setting, so
# that folder is made a junction to this one. Of several versions installed the newest is the one used.
$versions = 'HKLM:\SOFTWARE\Microsoft\Microsoft SQL Server Local DB\Installed Versions'
$latest = Get-ChildItem $versions | Sort-Object { [version] $_.PSChildName } | Select-Object -Last 1
$install = Split-Path (Split-Path $latest.GetValue('InstanceAPIPath'))
Copy-Item (Join-Path $install '*') $program -Recurse
Move-Item $install "$install.original"
New-Item -ItemType Junction -Path $install -Target $program | Out-Null
if (-not (Test-Path (Join-Path $install 'Binn\sqlservr.exe'))) {
    throw "LocalDB $($latest.PSChildName) was not found in $install after it was moved."
}

# Each instance's own databases: tempdb, and master, which every database made or attached is written
# down in. LocalDB takes their folder from the profile and cannot be told another, so that folder is
# made a junction as well.
$profileInstances = Join-Path $env:LOCALAPPDATA 'Microsoft\Microsoft SQL Server Local DB\Instances'
if (Test-Path $profileInstances) {
    Copy-Item (Join-Path $profileInstances '*') $instances -Recurse -Force
    Remove-Item $profileInstances -Recurse -Force
}
New-Item -ItemType Directory -Force (Split-Path $profileInstances) | Out-Null
New-Item -ItemType Junction -Path $profileInstances -Target $instances | Out-Null

# The databases the tests make, which EfLocalDb puts where this says.
"LocalDBData=$data" >> $env:GITHUB_ENV

# .NET reads TMP before TEMP.
"TEMP=$temp", "TMP=$temp" >> $env:GITHUB_ENV
"LocalDB $($latest.PSChildName) runs from $root, and writes there"
