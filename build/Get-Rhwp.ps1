param([Parameter(Mandatory)][string]$Destination)

$ErrorActionPreference = 'Stop'
$expected = '2214C5B07408F18417E450E6E8F44A9F0A4CD917B09839F3EC3577BA19945C9C'
$url = 'https://github.com/edwardkim/rhwp/releases/download/v0.9.1/rhwp-v0.9.1-windows-x86_64.zip'
function Get-Sha256([string]$Path) {
    $stream = [System.IO.File]::OpenRead($Path)
    $sha256 = [System.Security.Cryptography.SHA256]::Create()
    try {
        [System.BitConverter]::ToString($sha256.ComputeHash($stream)).Replace('-', '')
    } finally {
        $sha256.Dispose()
        $stream.Dispose()
    }
}
$folder = [System.IO.Path]::GetDirectoryName($Destination)
[System.IO.Directory]::CreateDirectory($folder) | Out-Null
$temporary = $Destination + '.' + [Guid]::NewGuid().ToString('N') + '.partial'
try {
    & curl.exe --fail --location --silent --show-error --retry 3 --max-time 120 --output $temporary $url
    if ($LASTEXITCODE -ne 0) { throw 'Could not download the pinned rhwp release.' }
    if ((Get-Sha256 $temporary) -ne $expected) {
        throw 'The rhwp archive did not match the published SHA-256.'
    }
    try {
        [System.IO.File]::Move($temporary, $Destination)
    } catch [System.IO.IOException] {
        if (!(Test-Path -LiteralPath $Destination) -or (Get-Sha256 $Destination) -ne $expected) {
            throw
        }
    }
} finally {
    if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary -Force }
}
