# Cree les secrets du lab (aleatoires, 32 octets) s'ils n'existent pas. Ils restent hors du depot (.gitignore).
# Compatible Windows PowerShell 5.1 et PowerShell 7.
$dir = Join-Path $PSScriptRoot 'secrets'
New-Item -ItemType Directory -Force $dir | Out-Null
$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
foreach ($name in 'db_admin_password', 'db_migrator_password', 'db_app_password', 'bootstrap_secret', 'kiosk_secret') {
    $path = Join-Path $dir $name
    if (-not (Test-Path $path -PathType Leaf)) {
        $bytes = New-Object byte[] 32
        $rng.GetBytes($bytes)
        [IO.File]::WriteAllText($path, (($bytes | ForEach-Object { $_.ToString('x2') }) -join ''))
        "secret genere : $name"
    }
}
$rng.Dispose()

# Cle des sauvegardes (ed25519, lue par age) : la publique chiffre, la privee dechiffre. En reel, la privee reste hors de l'hote.
$identity = Join-Path $dir 'backup_identity'
if (-not (Test-Path $identity -PathType Leaf)) {
    $keygen = Start-Process ssh-keygen -ArgumentList "-q -t ed25519 -N `"`" -C homeops-backup -f `"$identity`"" -NoNewWindow -Wait -PassThru
    if ($keygen.ExitCode -ne 0) { throw "ssh-keygen a echoue (code $($keygen.ExitCode))" }
    "cle generee : backup_identity (+ .pub)"
}

# Certificats mTLS du connecteur Docker (spec 4.2) : autosignes, chacun epingle par l'autre partie. OpenSSL est celui
# du systeme ou, sous Windows, celui de Git. Cles lisibles par l'utilisateur des conteneurs (lab seulement).
$openssl = (Get-Command openssl -ErrorAction SilentlyContinue).Source
if (-not $openssl) { $openssl = Join-Path (Split-Path (Split-Path (Get-Command git -ErrorAction Stop).Source)) 'mingw64\bin\openssl.exe' }
foreach ($cert in @(
        @{ Name = 'connector'; Subject = 'connector'; Usage = 'serverAuth'; San = 'DNS:connector,DNS:localhost' },
        @{ Name = 'worker'; Subject = 'homeops-worker'; Usage = 'clientAuth'; San = 'DNS:homeops-worker' })) {
    $crt = Join-Path $dir "$($cert.Name)_cert"
    $key = Join-Path $dir "$($cert.Name)_key"
    if (-not (Test-Path $crt -PathType Leaf)) {
        & $openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -days 825 -subj "/CN=$($cert.Subject)" `
            -addext 'basicConstraints=critical,CA:FALSE' -addext "extendedKeyUsage=$($cert.Usage)" `
            -addext "subjectAltName=$($cert.San)" -keyout $key -out $crt 2>$null
        if ($LASTEXITCODE -ne 0) { throw "openssl a echoue ($($cert.Name))" }
        if ($IsLinux) { chmod 644 $key }
        "certificat genere : $($cert.Name)"
    }
}

# Liste des conteneurs pilotables par le connecteur : vide ; lab-check.sh y inscrit la cible sacrificielle.
$allowlist = Join-Path $dir 'connector_allowlist'
if (-not (Test-Path $allowlist -PathType Leaf)) {
    [IO.File]::WriteAllText($allowlist, "# identifiants complets des conteneurs autorises, un par ligne`n")
    "liste generee : connector_allowlist"
}
