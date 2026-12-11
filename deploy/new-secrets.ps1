# Cree les secrets du lab, ou du reel avec -Real (deploy/real/secrets), s'ils n'existent pas : aleatoires (32 octets),
# certificats du connecteur, listes vides. Ils restent hors du depot (.gitignore). Compatible Windows PowerShell 5.1 et
# PowerShell 7.
param([switch]$Real)
$dir = if ($Real) { Join-Path $PSScriptRoot 'real\secrets' } else { Join-Path $PSScriptRoot 'secrets' }
# Reel : une cle privee de sauvegarde sur l'hote trahit des secrets d'essai (deploy/real-check.sh), a ne jamais reprendre.
if ($Real -and (Test-Path (Join-Path $dir 'backup_identity'))) {
    throw "cle privee de sauvegarde presente : secrets d'essai dans $dir, a supprimer (en reel, seule la cle publique vient ici)"
}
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

# Cle des sauvegardes (ed25519, lue par age) : la publique chiffre, la privee dechiffre. Lab : generee ici, sans phrase de
# passe. Reel : generee hors de l'hote, protegee par une phrase de passe, seule la publique copiee ici (guide, §9).
$identity = Join-Path $dir 'backup_identity'
if ($Real) {
    if (-not (Test-Path "$identity.pub" -PathType Leaf)) { "a fournir : backup_identity.pub, cle publique generee hors de l'hote (guide, 9)" }
    if (-not (Test-Path (Join-Path $dir 'ts_authkey') -PathType Leaf)) { "a fournir : ts_authkey, cle Tailscale du noeud homeops (guide, 9)" }
} elseif (-not (Test-Path $identity -PathType Leaf)) {
    $keygen = Start-Process ssh-keygen -ArgumentList "-q -t ed25519 -N `"`" -C homeops-backup -f `"$identity`"" -NoNewWindow -Wait -PassThru
    if ($keygen.ExitCode -ne 0) { throw "ssh-keygen a echoue (code $($keygen.ExitCode))" }
    "cle generee : backup_identity (+ .pub)"
}

# Certificats mTLS du connecteur Docker (spec 4.2) : autosignes, chacun epingle par l'autre partie. OpenSSL est celui
# du systeme ou, sous Windows, celui de Git. Cles lisibles par l'utilisateur des conteneurs : sous Linux, par tout compte
# de l'hote (a resserrer pour un reel sous Linux, avec la propriete de ts_authkey : ARB-R52).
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

# Liste des conteneurs pilotables par le connecteur : vide ; lab-check.sh y inscrit la cible sacrificielle, l'exploitant
# du reel les conteneurs qu'il confie a HomeOps (guide, 9). Reel : mot de passe du relais SMTP, vide tant qu'aucun relais
# n'est configure. Adresse de l'observateur exterieur du heartbeat : vide, aucun envoi (guide, 10).
$empty = @{ connector_allowlist = "# identifiants complets des conteneurs autorises, un par ligne`n"; heartbeat_url = '' }
if ($Real) { $empty.smtp_password = '' }
foreach ($name in $empty.Keys) {
    $path = Join-Path $dir $name
    if (-not (Test-Path $path -PathType Leaf)) {
        [IO.File]::WriteAllText($path, $empty[$name])
        "fichier genere : $name"
    }
}
