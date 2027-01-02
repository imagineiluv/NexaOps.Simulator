param([string]$Root = (Split-Path -Parent $PSScriptRoot), [string]$NexaSplashDirectory = '')
$ErrorActionPreference='Stop'
$products = @(
    @{ Project='NexaEmulator.Desktop'; Image='NexaEmulator.jpg'; Sha='E2ED4E5CB8907D4E361D2EFE24FCFE80193983E0A2DF3DBF06629FF8AD317131' },
    @{ Project='NexaSimulator.Desktop'; Image='NexaOps.Simulator.jpg'; Sha='B4A42B1F6AC1CFF9CADF03E2F3CEA88067B5DD03C9D991663951AC0734D61028' }
)
foreach($p in $products){
    $proj = Join-Path $Root ("src/{0}/{0}.csproj" -f $p.Project)
    $json = & dotnet msbuild $proj -nologo -getItem:EmbeddedResource "-p:NexaSplashDirectory=$NexaSplashDirectory"
    if($LASTEXITCODE -ne 0){throw "MSBuild evaluation failed: $($p.Project)"}
    $items = @((ConvertFrom-Json ($json -join "`n")).Items.EmbeddedResource | Where-Object LogicalName -eq 'Nexa.Startup.jpg')
    if($items.Count -ne 1){throw "$($p.Project): expected one embedded product image, found $($items.Count)"}
    if(-not (Test-Path -LiteralPath $items[0].FullPath -PathType Leaf)){throw "$($p.Project): image file absent"}
    if((Get-FileHash -LiteralPath $items[0].FullPath).Hash -ne $p.Sha) {throw "$($p.Project): unexpected image bytes"}
    Write-Output "PASS $($p.Project) embedded resource $($p.Image)"
}
