$ErrorActionPreference = 'Continue'
Add-Type -AssemblyName System.IO.Compression.FileSystem

$mods = 'D:\pcl\.minecraft\versions\LGRsHIGHWOULD\mods'
foreach ($j in Get-ChildItem $mods -Filter *.jar) {
    try {
        $z = [System.IO.Compression.ZipFile]::OpenRead($j.FullName)
        $e = $z.Entries | Where-Object { $_.FullName -eq 'fabric.mod.json' }
        if ($e) {
            $sr = New-Object System.IO.StreamReader($e.Open())
            $t = $sr.ReadToEnd(); $sr.Close()
            $o = $t | ConvertFrom-Json
            $c = $o.contact
            $line = $j.Name + '  ||  id=' + $o.id
            if ($c) {
                foreach ($p in $c.PSObject.Properties) {
                    $line += '  ||  ' + $p.Name + '=' + $p.Value
                }
            } else {
                $line += '  ||  (no contact)'
            }
            Write-Output $line
        }
        $z.Dispose()
    } catch {
        Write-Output ($j.Name + ' ERR ' + $_.Exception.Message)
    }
}