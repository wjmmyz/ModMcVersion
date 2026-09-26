# Dumps the mod id / name / contact info found in every jar's fabric.mod.json.
# Useful when the resolver picks the wrong project and you want to add a
# KnownSlugs / KnownCfSlugs entry in win/Logic.cs.
#
# Usage:
#   .\dump-contacts.ps1 -Mods 'D:\path\to\mods'

param(
    [Parameter(Mandatory = $true)]
    [string]$Mods
)

$ErrorActionPreference = 'Continue'
Add-Type -AssemblyName System.IO.Compression.FileSystem

if (-not (Test-Path -LiteralPath $Mods)) {
    Write-Output ('folder not found: ' + $Mods)
    exit 1
}

foreach ($j in Get-ChildItem -LiteralPath $Mods -Filter *.jar) {
    try {
        $z = [System.IO.Compression.ZipFile]::OpenRead($j.FullName)
        $e = $z.Entries | Where-Object { $_.FullName -eq 'fabric.mod.json' }
        if ($e) {
            $sr = New-Object System.IO.StreamReader($e.Open())
            $t = $sr.ReadToEnd(); $sr.Close()
            $o = $t | ConvertFrom-Json
            $c = $o.contact
            $line = $j.Name + '  ||  id=' + $o.id + '  ||  name=' + $o.name
            if ($c) {
                foreach ($p in $c.PSObject.Properties) {
                    $line += '  ||  ' + $p.Name + '=' + $p.Value
                }
            } else {
                $line += '  ||  (no contact)'
            }
            Write-Output $line
        } else {
            Write-Output ($j.Name + '  ||  NO fabric.mod.json')
        }
        $z.Dispose()
    } catch {
        Write-Output ($j.Name + ' ERR ' + $_.Exception.Message)
    }
}