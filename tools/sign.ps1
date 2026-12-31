# PowerShell 7. Private signing material is never part of a source distribution.
param([Parameter(Mandatory)][string]$Manifest,[Parameter(Mandatory)][string]$Signature)
$ErrorActionPreference='Stop'
$key=[Security.Cryptography.ECDsa]::Create()
try {
    $blob=[IO.File]::ReadAllBytes($env:SMQ_SIGNING_FILE)
    $raw=[Security.Cryptography.ProtectedData]::Unprotect($blob,$null,[Security.Cryptography.DataProtectionScope]::CurrentUser)
    $used=0
    $key.ImportPkcs8PrivateKey($raw,[ref]$used)
    $data=[IO.File]::ReadAllBytes($Manifest)
    $sig=$key.SignData($data,[Security.Cryptography.HashAlgorithmName]::SHA256)
    [IO.File]::WriteAllBytes($Signature,$sig)
} finally {
    if($raw){[array]::Clear($raw,0,$raw.Length)}
    $key.Dispose()
}
