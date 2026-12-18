param(
    [Parameter(Mandatory)][string]$Source,
    [Parameter(Mandatory)][ValidatePattern('^kluchnik-restore-[a-z0-9][a-z0-9-]*$')][string]$Project
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$folder = (Resolve-Path -LiteralPath $Source).Path
$hashes = Join-Path $folder 'SHA256SUMS'
$dbNames = 'kluchnik_user','kluchnik_facility','kluchnik_chat','kluchnik_subscription'
$mongoNames = 'kluchnik_facility','kluchnik_chat'
function Read-ContentHash([string]$Name) {
    $escaped = [regex]::Escape($Name)
    $line = Get-Content -LiteralPath $hashes | Where-Object { $_ -match "^[A-Fa-f0-9]{64}  $escaped$" }
    if (@($line).Count -ne 1) { throw "Отсутствует контрольная сумма для $Name." }
    return $line.Substring(0, 64)
}
foreach ($file in @($dbNames | ForEach-Object { "$_.dump" }) + @($mongoNames | ForEach-Object { "$_.archive" })) {
    $expected = Read-ContentHash $file
    if ((Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $folder $file)).Hash -ne $expected) {
        throw "Контрольная сумма не совпадает для $file."
    }
}
function Compose {
    docker compose -p $Project @args
    if ($LASTEXITCODE -ne 0) { throw 'Команда Docker Compose завершилась ошибкой.' }
}
Push-Location $root
try {
    $existing = docker ps -aq --filter "label=com.docker.compose.project=$Project"
    if ($LASTEXITCODE -ne 0 -or $existing) { throw 'Выберите новое имя проекта восстановления.' }
    $volumes = docker volume ls -q --filter "label=com.docker.compose.project=$Project"
    if ($LASTEXITCODE -ne 0 -or $volumes) { throw 'Выберите проект без существующих томов.' }
    Compose up -d --wait postgres mongo
    foreach ($database in $dbNames) {
        $tempFile = "/tmp/$database.dump"
        Compose cp (Join-Path $folder "$database.dump") "postgres:$tempFile"
        Compose exec -T postgres pg_restore -U postgres --exit-on-error --single-transaction -d $database $tempFile
        Compose exec -T postgres rm -f $tempFile
    }
    foreach ($database in $mongoNames) {
        $tempFile = "/tmp/$database.archive"
        Compose cp (Join-Path $folder "$database.archive") "mongo:$tempFile"
        Compose exec -T mongo mongorestore --stopOnError "--archive=$tempFile" "--nsInclude=$database.*"
        Compose exec -T mongo rm -f $tempFile
    }
} finally { Pop-Location }


