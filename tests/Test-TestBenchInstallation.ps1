# Synthetic files only; no real package, credentials, or hardware.
$ErrorActionPreference='Stop'
$verifier=Join-Path (Split-Path -Parent $PSScriptRoot) 'tools/Verify-TestBenchInstallation.ps1'
if (!(Test-Path -LiteralPath $verifier)) { throw 'RED: offline verifier is missing.' }
$root=Join-Path ([IO.Path]::GetTempPath()) ('nexa-install-verification-'+[Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($root)
$folder=Join-Path $root 'package'
[void][IO.Directory]::CreateDirectory((Join-Path $folder 'profiles'))
$files=@('NexaTestBench.exe','NexaTestBench.Console.exe','NexaTestBench.Mcp.v1','README.md','profiles/client-plc-tc-demo.json','profiles/client-plc-tc-demo.map.xml','profiles/client-plc-tc-demo.smd','profiles/client-plc-tc-demo.md','profiles/client-plc-tc-extended-demo.json','profiles/client-plc-tc-extended-demo.md','OPERATIONS.md')
foreach($file in $files){
    $path=Join-Path $folder $file
    [IO.File]::WriteAllText($path, $(if($file.EndsWith('.v1')){'NexaTestBench.Mcp.v1'}else{'synthetic test fixture'}))
}
$manifestPath=Join-Path $folder 'testbench-manifest.json'
function Write-Manifest($entries){
    ConvertTo-Json -InputObject @($entries) -Depth 4 | Set-Content -LiteralPath $manifestPath -Encoding UTF8
}
$inventory=@($files | ForEach-Object {
    $p=Join-Path $folder $_; [pscustomobject]@{path=$_;bytes=(Get-Item -LiteralPath $p).Length;sha256=(Get-FileHash -LiteralPath $p -Algorithm SHA256).Hash}
})
function Reject([scriptblock]$action,[string]$label) {
    try {& $action | Out-Null} catch {Write-Host "Rejected $label";return}
    throw "Expected rejection: $label"
}
try {
    Write-Manifest $inventory
    & $verifier -PackageFolder $folder -ExpectedManifestSha256 (Get-FileHash -LiteralPath $manifestPath).Hash | Out-Null
    Reject {& $verifier -PackageFolder $folder -ExpectedManifestSha256 ('0'*64)} 'wrong externally supplied manifest hash'
    $target=Join-Path $folder 'README.md'
    [IO.File]::WriteAllText($target,'tampered')
    Reject {& $verifier -PackageFolder $folder} 'file tamper'
    [IO.File]::WriteAllText($target,'synthetic test fixture')
    [IO.File]::WriteAllText((Join-Path $folder 'extra.dll'),'unexpected')
    Reject {& $verifier -PackageFolder $folder} 'unlisted artifact'
    [IO.File]::Delete((Join-Path $folder 'extra.dll'))
    Write-Manifest ($inventory+@([pscustomobject]@{path='../outside';bytes=0;sha256=('0'*64)}))
    Reject {& $verifier -PackageFolder $folder} 'path traversal'
    Write-Manifest ($inventory+@($inventory[0]))
    Reject {& $verifier -PackageFolder $folder} 'duplicate manifest path'
    $extended=Join-Path $folder 'profiles/client-plc-tc-extended-demo.md'
    [IO.File]::Delete($extended)
    Write-Manifest @($inventory | Where-Object {$_.path -ne 'profiles/client-plc-tc-extended-demo.md'})
    Reject {& $verifier -PackageFolder $folder} 'extended profile guide missing'
    [IO.File]::WriteAllText($extended,'synthetic test fixture')
    Write-Manifest $inventory
    $nativeMap=Join-Path $folder 'profiles/client-plc-tc-demo.map.xml'
    [IO.File]::Delete($nativeMap)
    Write-Manifest @($inventory | Where-Object {$_.path -ne 'profiles/client-plc-tc-demo.map.xml'})
    Reject {& $verifier -PackageFolder $folder} 'native sample MAP missing'
    [IO.File]::WriteAllText($nativeMap,'synthetic test fixture')
    Write-Manifest $inventory
    Reject {& $verifier -PackageFolder $folder -RunCliSmoke} 'untrusted execution request'
    [IO.File]::Delete((Join-Path $folder 'NexaTestBench.Mcp.v1'))
    Reject {& $verifier -PackageFolder $folder} 'missing MCP marker'
    'Offline package verifier tests passed.'
} finally {
    # This script creates the folder under a unique temp root; remove only the exact checked target.
    $item=Get-Item -LiteralPath $root -Force
    if ($item.FullName -eq $root -and $item.Parent.FullName -eq [IO.Path]::GetTempPath().TrimEnd('\') -and -not ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}
