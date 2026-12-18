$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = "kluchnik-it-$([guid]::NewGuid().ToString('N').Substring(0, 10))"
$compose = @('compose', '-p', $project, '-f', 'compose.yaml', '-f', 'tests/compose.integration.yaml')
Push-Location -LiteralPath $root
try {
    dotnet build tests/Kluchnik.IntegrationTests -c Release -p:RunIntegrationTests=true
    if ($LASTEXITCODE -ne 0) { throw 'Integration test build failed.' }

    docker @compose up -d --wait --wait-timeout 180 gateway mongo rabbitmq
    if ($LASTEXITCODE -ne 0) { throw 'Isolated Compose startup failed.' }

    docker @compose run --rm --no-deps integration
    if ($LASTEXITCODE -ne 0) { throw 'Integration tests failed.' }
}
finally {
    try {
        docker @compose down --volumes --remove-orphans --rmi local
        if ($LASTEXITCODE -ne 0) { throw "Cleanup failed for Compose project $project." }
    }
    finally { Pop-Location }
}

