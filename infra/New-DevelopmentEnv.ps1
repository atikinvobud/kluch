$ErrorActionPreference = 'Stop'
$path = Join-Path (Split-Path $PSScriptRoot) '.env'
if (Test-Path -LiteralPath $path) { throw 'Файл .env уже существует.' }
function New-Secret {
    [Convert]::ToHexString([System.Security.Cryptography.RandomNumberGenerator]::GetBytes(32)).ToLowerInvariant()
}
$rsa = [System.Security.Cryptography.RSA]::Create(3072)
try {
    $values = @(
        ('POSTGRES_PASSWORD=' + (New-Secret))
        ('USER_DB_PASSWORD=' + (New-Secret))
        ('FACILITY_DB_PASSWORD=' + (New-Secret))
        ('CHAT_DB_PASSWORD=' + (New-Secret))
        ('SUBSCRIPTION_DB_PASSWORD=' + (New-Secret))
        ('RABBIT_PASSWORD=' + (New-Secret))
        ('INTERNAL_KEY=' + (New-Secret))
        ('RECOVERY_KEY=' + (New-Secret))
        ('JWT_PUBLIC_KEY=' + [Convert]::ToBase64String($rsa.ExportSubjectPublicKeyInfo()))
        ('JWT_PRIVATE_KEY=' + [Convert]::ToBase64String($rsa.ExportPkcs8PrivateKey()))
        'APP_ORIGIN=http://localhost:8080'
    )
    $stream = [IO.File]::Open($path, [IO.FileMode]::CreateNew)
    try {
        $writer = [IO.StreamWriter]::new($stream)
        try { $writer.WriteLine(($values -join [Environment]::NewLine)) } finally { $writer.Dispose() }
    } finally { $stream.Dispose() }
} finally { $rsa.Dispose() }
