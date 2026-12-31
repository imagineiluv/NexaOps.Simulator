[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackageFolder,
    [ValidatePattern('^[0-9a-fA-F]{64}$')][string]$ExpectedManifestSha256,
    [switch]$RunCliSmoke
)
$ErrorActionPreference='Stop'
$folder=Get-Item -LiteralPath $PackageFolder -Force
if (!$folder.PSIsContainer) { throw 'Choose an extracted TestBench package directory.' }
for ($at=$folder; $null -ne $at; $at=$at.Parent) {
    if ($at.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Package path contains a reparse point: $($at.Name)" }
}
$root=$folder.FullName
$prefix=$root.TrimEnd('\','/')+[IO.Path]::DirectorySeparatorChar
$marker='testbench-manifest.json'
$manifest=Get-Item -LiteralPath (Join-Path $root $marker) -Force
if ($manifest.PSIsContainer -or ($manifest.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $manifest.Length -gt 1048576) { throw 'Invalid package manifest.' }
$manifestHash=(Get-FileHash -LiteralPath $manifest.FullName -Algorithm SHA256).Hash
if ($ExpectedManifestSha256 -and $manifestHash -ne $ExpectedManifestSha256) { throw 'Package manifest differs from the trusted SHA-256.' }
if ($RunCliSmoke -and !$ExpectedManifestSha256) { throw 'CLI execution requires the expected manifest SHA-256 obtained from an authorized independent channel.' }
$entries=ConvertFrom-Json -InputObject ([IO.File]::ReadAllText($manifest.FullName))
$entries=@($entries)
if ($entries.Count -eq 0 -or $entries.Count -gt 10000) { throw 'Invalid manifest entry count.' }
$expected=[Collections.Generic.Dictionary[string,object]]::new([StringComparer]::OrdinalIgnoreCase)
function Relative-Path([string]$path){
    if ([string]::IsNullOrWhiteSpace($path) -or $path.Length -gt 512 -or [IO.Path]::IsPathRooted($path) -or $path.Contains(':')) { throw 'Unsafe manifest path.' }
    $normalized=$path.Replace('\','/')
    foreach ($part in $normalized.Split('/')) {
        if (!$part -or $part -eq '.' -or $part -eq '..' -or $part.EndsWith('.') -or $part.EndsWith(' ') -or $part.IndexOfAny([IO.Path]::GetInvalidFileNameChars()) -ge 0 -or $part.Split('.')[0] -match '^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$') { throw 'Unsafe manifest path component.' }
    }
    $full=[IO.Path]::GetFullPath((Join-Path $root $normalized))
    if (!$full.StartsWith($prefix,[StringComparison]::OrdinalIgnoreCase)) { throw 'Manifest path escapes package.' }
    $normalized
}
foreach ($entry in $entries) {
    $relative=Relative-Path ([string]$entry.path)
    if ($relative -eq $marker -or $expected.ContainsKey($relative) -or [string]$entry.sha256 -notmatch '^[0-9a-fA-F]{64}$' -or ([string]$entry.bytes -notmatch '^\d+$') -or [long]$entry.bytes -lt 0) { throw 'Invalid or duplicate manifest entry.' }
    $expected.Add($relative,$entry)
}
$required=@('NexaTestBench.exe','NexaTestBench.Console.exe','NexaTestBench.Mcp.v1','README.md','profiles/client-plc-tc-demo.json','profiles/client-plc-tc-demo.map.xml','profiles/client-plc-tc-demo.smd','profiles/client-plc-tc-demo.md','profiles/client-plc-tc-extended-demo.json','profiles/client-plc-tc-extended-demo.md','OPERATIONS.md')
foreach($name in $required){if(!$expected.ContainsKey($name)){throw "Required file not inventoried: $name"}}
$seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$stack=[Collections.Generic.Stack[string]]::new()
$stack.Push($root)
$bytes=[long]0
while($stack.Count){
    foreach($item in Get-ChildItem -LiteralPath $stack.Pop() -Force){
        if($item.Attributes -band [IO.FileAttributes]::ReparsePoint){throw "Package contains a reparse point: $($item.Name)"}
        if($item.PSIsContainer){$stack.Push($item.FullName);continue}
        $relative=Relative-Path ($item.FullName.Substring($prefix.Length))
        if($relative -eq $marker){continue}
        if(!$seen.Add($relative) -or !$expected.ContainsKey($relative)){throw "Unexpected or duplicate package file: $relative"}
        $entry=$expected[$relative]
        if($item.Length -ne [long]$entry.bytes -or (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash -ne [string]$entry.sha256){throw "Package file length or SHA-256 differs: $relative"}
        $bytes+=$item.Length
    }
}
if($seen.Count -ne $expected.Count){throw "Missing package file(s): $(($expected.Keys|Where-Object{!$seen.Contains($_)})-join ', ')"}
if([IO.File]::ReadAllText((Join-Path $root 'NexaTestBench.Mcp.v1')).Trim() -ne 'NexaTestBench.Mcp.v1'){throw 'Invalid MCP compatibility marker.'}
$cliSmoke='NotRun'
if($RunCliSmoke){
    # Both list commands are read-only; no device connection.
    foreach ($fixture in @(
        @{File='profiles/client-plc-tc-demo.json'; Cases=@(1..6)},
        @{File='profiles/client-plc-tc-extended-demo.json'; Cases=@(7..15)}
    )) {
        $info=[Diagnostics.ProcessStartInfo]::new()
        $info.FileName=Join-Path $root 'NexaTestBench.Console.exe'
        $info.Arguments='"'+(Join-Path $root $fixture.File)+'" --list'
        $info.WorkingDirectory=$root
        $info.UseShellExecute=$false;$info.CreateNoWindow=$true
        $info.RedirectStandardOutput=$true;$info.RedirectStandardError=$true
        $process=[Diagnostics.Process]::Start($info)
        try {
            $stdout=$process.StandardOutput.ReadToEndAsync();$stderr=$process.StandardError.ReadToEndAsync()
            if(!$process.WaitForExit(30000)){$process.Kill();throw 'Packaged CLI smoke timed out.'}
            $text=$stdout.GetAwaiter().GetResult()
            $missing=@($fixture.Cases|Where-Object{$text -notmatch ('\bH{0:00}\b' -f $_)})
            if($process.ExitCode -ne 0 -or $missing.Count -ne 0){throw "Packaged CLI list did not verify required cases: $($fixture.File)"}
        } finally {$process.Dispose()}
    }
    $cliSmoke='Passed'
}
[pscustomobject]@{status='Verified'; manifestSha256=$manifestHash; trust=$(if($ExpectedManifestSha256){'ExpectedDigestMatched'}else{'IntegrityOnly'}); fileCount=$seen.Count; bytes=$bytes; marker='NexaTestBench.Mcp.v1'; cliSmoke=$cliSmoke; requiredRuntime='.NET Framework 4.8 (part of Windows 10 1903 and later)'; os=[Environment]::OSVersion.VersionString; processArchitecture=$env:PROCESSOR_ARCHITECTURE}
