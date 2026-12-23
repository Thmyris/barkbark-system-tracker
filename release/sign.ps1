# Detached signatures authenticate downloads to the tracker. Authenticode identifies
# the publisher to Windows and is independent of the tracker's own key.
function Write-UpdateSignature([string]$Path, [string]$Tag) {
    Add-Type -AssemblyName System.Security
    $key = Join-Path $env:LOCALAPPDATA 'BarkBarkSigning\BBSystemTracker.dpapi'
    $public = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'update-public.xml'))
    $rsa = [Security.Cryptography.RSACryptoServiceProvider]::new()
    $rsa.PersistKeyInCsp = $false
    try {
        $rsa.ImportCspBlob([Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($key), $null, 'CurrentUser'))
        if ($rsa.ToXmlString($false) -cne $public) { throw 'Release key does not match the embedded public key.' }
        $name = Split-Path $Path -Leaf
        $hash = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
        $message = [Text.Encoding]::UTF8.GetBytes("$Tag`n$name`n$hash")
        $signature = $rsa.SignData($message, 'SHA256')
        if (!$rsa.VerifyData($message, 'SHA256', $signature)) { throw 'Update signing failed.' }
        [IO.File]::WriteAllBytes("$Path.sig", $signature)
    } finally { $rsa.Dispose() }
}

function Set-PublisherSignature([string]$Path) {
    $id = $env:BARKBARK_SIGN_THUMBPRINT
    if (!$id) { Write-Warning "No Authenticode certificate configured for $(Split-Path $Path -Leaf)"; return }
    if ($id -notmatch '^[0-9a-f]{40}$') { throw 'Invalid certificate thumbprint.' }
    $tool = (Get-Command signtool.exe -CommandType Application -ErrorAction Stop).Source
    & $tool sign /sha1 $id /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 $Path
    if ($LASTEXITCODE -ne 0) { throw "Signing or timestamping failed for $Path" }
    $check = Get-AuthenticodeSignature -LiteralPath $Path
    if ($check.Status -ne 'Valid' -or $check.SignerCertificate.Thumbprint -ne $id -or !$check.TimeStamperCertificate) {
        throw "Publisher or timestamp verification failed for $Path"
    }
}
