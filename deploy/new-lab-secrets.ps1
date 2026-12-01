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
