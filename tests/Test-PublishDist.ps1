# 실제 패키징 함수를 작은 가짜 빌드 출력 두 벌로 돌려 교체와 실패 시 보존을 확인한다.
$ErrorActionPreference = 'Stop'
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$fixture = Join-Path $tempRoot ('NexaOps-publish-test-' + [guid]::NewGuid().ToString('N'))
$publisher = Join-Path $fixture 'tools\Publish-Dist.ps1'
$outputPath = Join-Path $fixture 'dist [test]'

function Assert-Rejected([string]$Path) {
    try { & $publisher -Configuration Release -Output $Path }
    catch { return }
    throw "기존 출력이 보호되지 않았다: $Path"
}

[void](New-Item -ItemType Directory -Path $fixture)
try {
    [void][IO.Directory]::CreateDirectory((Split-Path $publisher -Parent))
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '..\tools\Publish-Dist.ps1') -Destination $publisher
    foreach ($name in 'NexaEmulator', 'NexaSimulator') {
        $desktop = Join-Path $fixture "src\$name.Desktop\bin\Release"
        $console = Join-Path $fixture "src\$name.Console\bin\Release"
        [void][IO.Directory]::CreateDirectory((Join-Path $desktop 'samples'))
        [void][IO.Directory]::CreateDirectory($console)
        [IO.File]::WriteAllText((Join-Path $desktop "$name.exe"), 'first')
        [IO.File]::WriteAllText((Join-Path $console "$name.Console.exe"), 'console')
        [IO.File]::WriteAllText((Join-Path $desktop 'shared.dll'), 'shared')
    }

    [void][IO.Directory]::CreateDirectory($outputPath)
    & $publisher -Configuration Release -Output $outputPath
    $app = Join-Path $outputPath 'NexaSimulator.exe'
    [IO.File]::WriteAllText((Join-Path $desktop 'NexaSimulator.exe'), 'second')
    & $publisher -Configuration Release -Output $outputPath
    if ([IO.File]::ReadAllText($app) -ne 'second') { throw '새 배포물이 적용되지 않았다.' }

    $shared = Join-Path $desktop 'shared.dll'
    [IO.File]::WriteAllText($shared, 'conflict')
    Assert-Rejected $outputPath
    if ([IO.File]::ReadAllText((Join-Path $outputPath 'shared.dll')) -ne 'shared') { throw '패키징 실패로 기존 출력이 바뀌었다.' }
    [IO.File]::WriteAllText($shared, 'shared')

    [IO.File]::WriteAllText($app, 'custom')
    Assert-Rejected $outputPath
    if ([IO.File]::ReadAllText($app) -ne 'custom') { throw '수정 파일을 잃었다.' }
    [IO.File]::WriteAllText($app, 'second')
    $extra = Join-Path $outputPath 'samples\local.yaml'
    [IO.File]::WriteAllText($extra, 'custom')
    Assert-Rejected $outputPath
    if ([IO.File]::ReadAllText($extra) -ne 'custom') { throw '추가한 파일을 잃었다.' }

    $legacy = [IO.Directory]::CreateDirectory((Join-Path $fixture 'legacy')).FullName
    $legacyFile = Join-Path $legacy 'local.yaml'
    [IO.File]::WriteAllText($legacyFile, 'original')
    Assert-Rejected $legacy
    if ([IO.File]::ReadAllText($legacyFile) -ne 'original') { throw '기존 배포 폴더의 파일을 잃었다.' }
    if (Get-ChildItem -LiteralPath $fixture -Force | Where-Object Name -like '*.nexaops.lock') { throw '배포 잠금이 남았다.' }
    if (Get-ChildItem -LiteralPath $fixture -Force -Filter '.nexaops-*') { throw '교체용 임시 폴더가 남았다.' }
    Write-Host '배포 폴더 교체와 파일 보존 시험 통과.'
} finally {
    $created = Get-Item -LiteralPath $fixture
    if ($created.FullName -eq $fixture -and $created.Parent.FullName -eq $tempRoot.TrimEnd('\') -and
        !($created.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $created.FullName -Recurse -Force
    }
}
