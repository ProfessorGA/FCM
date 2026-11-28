[CmdletBinding(DefaultParameterSetName = 'Setup')]
param(
    [Parameter(Mandatory, ParameterSetName = 'Start')][switch]$StartDatabase,
    [Parameter(Mandatory, ParameterSetName = 'Stop')][switch]$StopDatabase
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$repo = Split-Path -Parent $PSScriptRoot
$local = Join-Path $repo '.local'
$tools = Join-Path $local 'tools'
$nodeHome = Join-Path $tools 'node'
$postgresHome = Join-Path $tools 'postgres'
$pgBin = Join-Path $postgresHome 'bin'
$pgData = Join-Path $local 'dev-postgres'
$pgLog = Join-Path $local 'dev-postgres.log'
$secretDir = Join-Path $local 'dev-secrets'
$mail = Join-Path $local 'dev-mail'
$port = 55433
$apiProject = Join-Path $repo 'backend/FriendsPlatform.Api/FriendsPlatform.Api.csproj'

function Install-DevArchive {
    param([string]$Url, [string]$Name, [string]$Hash, [string]$Target, [string[]]$Entries)
    if ($Hash -notmatch '^[0-9a-fA-F]{64}$') { throw "Publisher checksum missing for $Name." }
    $downloadDir = Join-Path $tools 'downloads'
    New-Item -ItemType Directory -Force -Path $downloadDir, $Target | Out-Null
    $archive = Join-Path $downloadDir $Name
    if (!(Test-Path -LiteralPath $archive) -or (Get-FileHash -LiteralPath $archive).Hash -ne $Hash) {
        & curl.exe --fail --silent --show-error --location --retry 2 $Url -o $archive
        if ($LASTEXITCODE -ne 0) { throw "Failed to download $Name." }
    }
    if ((Get-FileHash -LiteralPath $archive).Hash -ne $Hash) { throw "Checksum mismatch for $Name." }
    & tar.exe -xf $archive -C $Target --strip-components=1 @Entries
    if ($LASTEXITCODE -ne 0) { throw "Failed to extract $Name." }
}

function Get-DevSecret {
    param([string]$Name, [switch]$Hex)
    $path = Join-Path $secretDir $Name
    if (Test-Path -LiteralPath $path) {
        $secret = Get-Content -LiteralPath $path -Raw | ConvertTo-SecureString
        return [Net.NetworkCredential]::new('', $secret).Password
    }
    $random = [Security.Cryptography.RandomNumberGenerator]::Create()
    try {
        $bytes = New-Object byte[] 32
        $random.GetBytes($bytes)
        $value = if ($Hex) { [BitConverter]::ToString($bytes).Replace('-', '').ToLowerInvariant() } else { [Convert]::ToBase64String($bytes) }
        $protected = ConvertTo-SecureString $value -AsPlainText -Force | ConvertFrom-SecureString
        [IO.File]::WriteAllText($path, $protected)
        return $value
    }
    finally { $random.Dispose() }
}

function Start-FcmPostgres {
    if (!(Test-Path -LiteralPath (Join-Path $pgData 'PG_VERSION'))) {
        throw 'Run deployment/windows-dev.ps1 once to set up the local database.'
    }
    & (Join-Path $pgBin 'pg_ctl.exe') -D $pgData status *> $null
    if ($LASTEXITCODE -ne 0) {
        & (Join-Path $pgBin 'pg_ctl.exe') -D $pgData -l $pgLog -o "-h 127.0.0.1 -p $port" -w start
        if ($LASTEXITCODE -ne 0) { throw "PostgreSQL did not start. Check $pgLog." }
    }
}

if ($StartDatabase) {
    Start-FcmPostgres
    Write-Output "FCM PostgreSQL is available at 127.0.0.1:$port."
    return
}
if ($StopDatabase) {
    if (Test-Path -LiteralPath (Join-Path $pgData 'postmaster.pid')) {
        & (Join-Path $pgBin 'pg_ctl.exe') -D $pgData -m fast -w stop
        if ($LASTEXITCODE -ne 0) { throw 'Unable to stop the FCM PostgreSQL instance.' }
    }
    return
}

if ($env:PROCESSOR_ARCHITECTURE -ne 'AMD64') {
    throw 'This script installs Windows x64 tools. On other architectures, use the native setup guide.'
}
if (!(Get-Command dotnet -ErrorAction SilentlyContinue) -or !((& dotnet --list-sdks) -match '^10\.')) {
    throw '.NET 10 SDK is required.'
}

if (!(Test-Path -LiteralPath (Join-Path $nodeHome 'node.exe')) -or
    !(Test-Path -LiteralPath (Join-Path $nodeHome 'node_modules/npm/bin/npm-cli.js'))) {
    $nodeName = 'node-v22.23.5-win-x64.zip'
    $nodeBase = 'https://nodejs.org/dist/v22.23.5'
    $line = (Invoke-RestMethod "$nodeBase/SHASUMS256.txt") -split '\r?\n' |
        Where-Object { $_ -match ('\s+' + [regex]::Escape($nodeName) + '$') } | Select-Object -First 1
    $nodeHash = ([regex]::Match([string]$line, '^[A-Fa-f0-9]{64}')).Value
    Install-DevArchive -Url "$nodeBase/$nodeName" -Name $nodeName -Hash $nodeHash -Target $nodeHome
}
if (!(Test-Path -LiteralPath (Join-Path $pgBin 'initdb.exe')) -or
    !(Test-Path -LiteralPath (Join-Path $postgresHome 'share/timezonesets/Default'))) {
    $pgName = 'postgresql-17.12-2-windows-x64-binaries.zip'
    $pgUrl = "https://get.enterprisedb.com/postgresql/$pgName"
    $pgHash = ([regex]::Match([string](Invoke-RestMethod "$pgUrl.sha256"), '[A-Fa-f0-9]{64}')).Value
    Install-DevArchive -Url $pgUrl -Name $pgName -Hash $pgHash -Target $postgresHome -Entries @('pgsql/bin', 'pgsql/lib', 'pgsql/share')
}

New-Item -ItemType Directory -Force -Path $secretDir, $mail | Out-Null
$databaseAdmin = Get-DevSecret 'postgres-admin.dpapi' -Hex
$databaseUser = Get-DevSecret 'postgres-app.dpapi' -Hex
if (!(Test-Path -LiteralPath (Join-Path $pgData 'PG_VERSION'))) {
    $pwfile = Join-Path $secretDir ('pg-init-' + [Guid]::NewGuid().ToString('N') + '.key')
    try {
        [IO.File]::WriteAllText($pwfile, $databaseAdmin + [Environment]::NewLine)
        & (Join-Path $pgBin 'initdb.exe') -D $pgData -U fcm_local_admin -A scram-sha-256 --encoding=UTF8 --no-locale "--pwfile=$pwfile"
        if ($LASTEXITCODE -ne 0) { throw 'Unable to initialize the FCM database.' }
    }
    finally { if (Test-Path -LiteralPath $pwfile) { Remove-Item -LiteralPath $pwfile } }
}

Start-FcmPostgres
$oldPgPassword = [Environment]::GetEnvironmentVariable('PGPASSWORD')
$oldSetupPassword = [Environment]::GetEnvironmentVariable('FCM_SETUP_DB_PASSWORD')
try {
    $env:PGPASSWORD = $databaseAdmin
    $env:FCM_SETUP_DB_PASSWORD = $databaseUser
    $sql = @'
\getenv fcm_password FCM_SETUP_DB_PASSWORD
SELECT format('CREATE ROLE fcm_dev LOGIN PASSWORD %L', :'fcm_password')
WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'fcm_dev')
\gexec
SELECT 'CREATE DATABASE fcm_dev OWNER fcm_dev'
WHERE NOT EXISTS (SELECT 1 FROM pg_database WHERE datname = 'fcm_dev')
\gexec
'@
    $null = $sql | & (Join-Path $pgBin 'psql.exe') -h 127.0.0.1 -p $port -U fcm_local_admin -d postgres -X -w -v ON_ERROR_STOP=1 2>&1
    if ($LASTEXITCODE -ne 0) { throw 'Unable to provision the FCM application database.' }
}
finally {
    [Environment]::SetEnvironmentVariable('PGPASSWORD', $oldPgPassword)
    [Environment]::SetEnvironmentVariable('FCM_SETUP_DB_PASSWORD', $oldSetupPassword)
}

$settings = @{
    'ConnectionStrings:Platform' = "Host=127.0.0.1;Port=$port;Database=fcm_dev;Username=fcm_dev;Password=$databaseUser;SSL Mode=Disable"
    'Database:Migrate' = 'true'
    'Identity:PublicUrl' = 'http://localhost:4200'
    'Identity:Email:Mode' = 'Pickup'
    'Identity:Email:PickupPath' = $mail
    'Identity:DataKey' = (Get-DevSecret 'identity.dpapi')
    'Social:DataKey' = (Get-DevSecret 'social.dpapi')
}
$settings | ConvertTo-Json -Compress | & dotnet user-secrets set --project $apiProject
if ($LASTEXITCODE -ne 0) { throw 'Unable to write the API development User Secrets.' }

Write-Output 'FCM Windows setup is ready. Start the API in Visual Studio and the frontend in VS Code.'
