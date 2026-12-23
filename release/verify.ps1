param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$Tag)
$ErrorActionPreference = 'Stop'
$file = Get-Item -LiteralPath $Path
$hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
$message = [Text.Encoding]::UTF8.GetBytes("$Tag`n$($file.Name)`n$hash")
$signature = [IO.File]::ReadAllBytes($file.FullName + '.sig')
$rsa = [Security.Cryptography.RSACryptoServiceProvider]::new()
$rsa.PersistKeyInCsp = $false
try {
    $rsa.FromXmlString([IO.File]::ReadAllText((Join-Path $PSScriptRoot 'update-public.xml')))
    if (!$rsa.VerifyData($message, 'SHA256', $signature)) { throw 'Invalid release signature.' }
    "Verified $Tag $($file.Name) SHA256 $hash"
} finally { $rsa.Dispose() }
