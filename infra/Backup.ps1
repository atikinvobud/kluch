param([Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$folder = [IO.Path]::GetFullPath($Destination)
New-Item -ItemType Directory -Force -Path $folder | Out-Null
if (Get-ChildItem -LiteralPath $folder -Force) { throw 'Укажите пустой каталог резервной копии.' }
$stamp = [Guid]::NewGuid().ToString('N')
function Compose {
    docker compose @args
    if ($LASTEXITCODE -ne 0) { throw 'Команда Docker Compose завершилась ошибкой.' }
}
Push-Location $root
try {
    foreach ($domain in 'user','facility','chat','subscription') {
        $database = "kluchnik_$domain"
        $tempFile = "/tmp/$stamp-$database.dump"
        Compose exec -T postgres pg_dump -U postgres -Fc -f $tempFile $database
        Compose cp "postgres:$tempFile" (Join-Path $folder "$database.dump")
        Compose exec -T postgres rm -f $tempFile
    }
    foreach ($domain in 'facility','chat') {
        $database = "kluchnik_$domain"
        $tempFile = "/tmp/$stamp-$database.archive"
        Compose exec -T mongo mongodump --db $database "--archive=$tempFile"
        Compose cp "mongo:$tempFile" (Join-Path $folder "$database.archive")
        Compose exec -T mongo rm -f $tempFile
    }
    Get-ChildItem -LiteralPath $folder -File | Get-FileHash -Algorithm SHA256 |
        ForEach-Object { "$($_.Hash)  $([IO.Path]::GetFileName($_.Path))" } |
        Set-Content -LiteralPath (Join-Path $folder 'SHA256SUMS') -Encoding utf8
} finally { Pop-Location }
