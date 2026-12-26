# build.ps1에서 빌드와 시험 뒤에 부른다. 상대 출력 경로는 솔루션 폴더 기준이다.
param(
    [Parameter(Mandatory)][string]$Configuration,
    [Parameter(Mandatory)][string]$Output
)

$ErrorActionPreference = 'Stop'
$solution = Split-Path $PSScriptRoot -Parent
$destination = [IO.Path]::GetFullPath([IO.Path]::Combine($solution, $Output))
$root = [IO.Path]::GetPathRoot($destination)
if ($destination.TrimEnd('\') -eq $root.TrimEnd('\')) { throw "드라이브 최상위에는 배포할 수 없다: $destination" }
$destination = $destination.TrimEnd('\')
foreach ($product in 'NexaEmulator', 'NexaSimulator') {
    $source = [IO.Path]::GetFullPath((Join-Path $solution "src\$product.Desktop\bin\$Configuration\samples"))
    if ($destination -eq $source -or $destination.StartsWith($source + '\', [StringComparison]::OrdinalIgnoreCase)) {
        throw "복사할 예제 폴더 바깥을 출력 경로로 지정한다: $destination"
    }
}
$parent = [IO.Path]::GetDirectoryName($destination)
$marker = '.nexaops-package'
$transaction = '.nexaops-' + [guid]::NewGuid().ToString('N')
$staging = Join-Path $parent "$transaction.new"
$previous = Join-Path $parent "$transaction.old"

function Remove-TransactionFolder([string]$Folder) {
    $item = Get-Item -LiteralPath $Folder -Force
    if ($item.FullName -notin @($staging, $previous) -or $item.Parent.FullName -ne $parent -or
        ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "임시 출력 경로를 확인할 수 없다: $Folder" }
    Remove-Item -LiteralPath $item.FullName -Recurse -Force
}

function Get-Inventory([string]$Folder) {
    $entries = [Collections.Generic.List[string]]::new()
    $folders = [Collections.Generic.Stack[string]]::new()
    $folders.Push($Folder)
    while ($folders.Count) {
        foreach ($item in Get-ChildItem -LiteralPath $folders.Pop() -Force) {
            $relative = $item.FullName.Substring($Folder.Length + 1)
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "출력 폴더에 링크가 있다: $($item.FullName)" }
            if ($item.PSIsContainer) {
                $entries.Add("D $relative")
                $folders.Push($item.FullName)
            } elseif ($relative -ne $marker) {
                $hash = (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash
                $entries.Add("F $hash $relative")
            }
        }
    }
    $entries.Sort([StringComparer]::Ordinal)
    return "NexaOps.Simulator package v1`n" + ($entries -join "`n")
}

function Confirm-Output([string]$Folder) {
    $item = Get-Item -LiteralPath $Folder -Force
    if (!$item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "일반 출력 폴더를 지정한다: $Folder"
    }
    if (!(Get-ChildItem -LiteralPath $Folder -Force | Select-Object -First 1)) { return }
    $manifest = Join-Path $Folder $marker
    if (![IO.File]::Exists($manifest) -or (Get-Inventory $Folder) -cne [IO.File]::ReadAllText($manifest)) {
        throw "기존 파일을 보존했다: $Folder. 기존 폴더를 보관하고 새 경로를 -Output으로 지정한다."
    }
}

[void][IO.Directory]::CreateDirectory($parent)
$lockPath = Join-Path $parent ('.' + [IO.Path]::GetFileName($destination) + '.nexaops.lock')
$lock = [IO.FileStream]::new($lockPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None, 1, [IO.FileOptions]::DeleteOnClose)
$createdStaging = $false
try {
    if (Test-Path -LiteralPath $destination) { Confirm-Output $destination }
    [void](New-Item -ItemType Directory -Path $staging)
    $createdStaging = $true
    foreach ($product in @('NexaEmulator', 'NexaSimulator')) {
        $desktop = Join-Path $solution "src\$product.Desktop\bin\$Configuration"
        $console = Join-Path $solution "src\$product.Console\bin\$Configuration"
        $files = @(Get-ChildItem -LiteralPath $desktop -File | Where-Object {
            $_.Extension -in @('.exe', '.dll', '.config') -or ($_.Extension -eq '.pdb' -and $_.BaseName -match '^NexaLogic\.')
        })
        # 콘솔 모드는 같은 DLL을 쓰므로 실행 파일과 그 설정 파일(바인딩 리디렉션)만 더한다.
        $files += @(Get-ChildItem -LiteralPath $console -File -Filter "$product.Console.exe*")
        if (!$files.Where({ $_.Name -eq "$product.exe" }) -or !$files.Where({ $_.Name -eq "$product.Console.exe" })) {
            throw "$product 실행 파일이 없어 배포할 수 없다."
        }
        foreach ($file in $files) {
            $target = Join-Path $staging $file.Name
            # 두 제품이 같은 이름의 DLL을 다른 내용으로 쓰면 한 폴더에 둘 수 없다(한쪽의 바인딩 리디렉션이 틀어진다).
            if ((Test-Path -LiteralPath $target) -and (Get-FileHash -LiteralPath $target).Hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash) {
                throw "$($file.Name)이 NexaEmulator와 $product에서 서로 다르다. 두 제품의 패키지 버전을 맞춘다."
            }
            Copy-Item -LiteralPath $file.FullName -Destination $target -Force
        }
        Copy-Item -LiteralPath (Join-Path $desktop 'samples') -Destination $staging -Recurse -Force
    }

    [IO.File]::WriteAllText((Join-Path $staging $marker), (Get-Inventory $staging))
    if (Test-Path -LiteralPath $destination) {
        Confirm-Output $destination
        [IO.Directory]::Move($destination, $previous)
    }
    try {
        [IO.Directory]::Move($staging, $destination)
        $createdStaging = $false
    } catch {
        if ([IO.Directory]::Exists($previous)) {
            if (Test-Path -LiteralPath $destination) { throw "이전 출력은 $previous 에 보관했다. $($_.Exception.Message)" }
            [IO.Directory]::Move($previous, $destination)
        }
        throw
    }
    if ([IO.Directory]::Exists($previous)) {
        Confirm-Output $previous
        Remove-TransactionFolder $previous
    }
} finally {
    try {
        if ($createdStaging) { Remove-TransactionFolder $staging }
    } finally {
        $lock.Dispose()
    }
}
