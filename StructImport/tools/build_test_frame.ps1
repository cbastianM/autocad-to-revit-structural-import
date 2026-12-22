$ErrorActionPreference = 'Stop'
try { $acad = [System.Runtime.InteropServices.Marshal]::GetActiveObject("AutoCAD.Application") } catch { $acad = New-Object -ComObject AutoCAD.Application }
$acad.Visible = $true

# Un solo archivo fijo: se abre si ya existe (y se vacia) o se crea una sola vez
$path = (Join-Path $PSScriptRoot "..\..\sample_structure_N1.dwg")
if (Test-Path $path) {
    $doc = $acad.Documents.Open($path)
} else {
    $null = $acad.Documents.Add("")
    $doc = $null
    for ($w = 0; $w -lt 20 -and $null -eq $doc; $w++) {
        Start-Sleep -Milliseconds 300
        $doc = $acad.ActiveDocument
    }
    $doc.SaveAs($path)
}
if ($null -eq $doc) { throw "No se obtuvo el documento de AutoCAD" }
$ms = $null
for ($r = 0; $r -lt 20 -and $null -eq $ms; $r++) { try { $ms = $doc.ModelSpace } catch { Start-Sleep -Milliseconds 500 } }
if ($null -eq $ms) { throw "No se pudo obtener ModelSpace" }
for ($r = 0; $r -lt 20; $r++) { try { $doc.SetVariable("INSUNITS", 4); break } catch { Start-Sleep -Milliseconds 500 } }
for ($k = $ms.Count - 1; $k -ge 0; $k--) {
    for ($r = 0; $r -lt 20; $r++) { try { $ms.Item($k).Delete(); break } catch { Start-Sleep -Milliseconds 300 } }
}
"Archivo de trabajo: " + $doc.FullName

function Invoke-Retry([scriptblock]$Action) {
    for ($attempt = 1; $attempt -le 10; $attempt++) {
        try { return (& $Action) }
        catch {
            if ($attempt -eq 10) { throw }
            Start-Sleep -Milliseconds 400
        }
    }
}

foreach ($ln in @("S-COL","S-COL-TXT","S-BEAM","S-BEAM-TXT","S-SLAB","S-SLAB-TXT","S-GRID","S-GRID-TXT","S-LEVL","S-LEVL-TXT")) {
    try { $doc.Layers.Item($ln) | Out-Null } catch { Invoke-Retry { $doc.Layers.Add($ln) | Out-Null } }
}

function Set-Layer([string]$name) {
    Invoke-Retry { $script:doc.ActiveLayer = $script:doc.Layers.Item($name) } | Out-Null
}

function Get-Pt([double]$x, [double]$y) {
    [double[]]$p = [double[]]::new(3)
    $p[0] = $x; $p[1] = $y; $p[2] = 0.0
    return ,$p
}

function Add-Rect([double]$x0, [double]$y0, [double]$x1, [double]$y1, [string]$layer) {
    Set-Layer $layer
    [double[]]$v = [double[]]::new(8)
    $v[0] = $x0; $v[1] = $y0; $v[2] = $x1; $v[3] = $y0
    $v[4] = $x1; $v[5] = $y1; $v[6] = $x0; $v[7] = $y1
    Invoke-Retry {
        $pl = $script:ms.AddLightWeightPolyline($v)
        $pl.Closed = $true
    } | Out-Null
}

function Add-Line([double]$x0, [double]$y0, [double]$x1, [double]$y1, [string]$layer) {
    Set-Layer $layer
    $p1 = Get-Pt $x0 $y0
    $p2 = Get-Pt $x1 $y1
    Invoke-Retry { $script:ms.AddLine($p1, $p2) | Out-Null } | Out-Null
}

function Add-Circle([double]$x, [double]$y, [double]$r, [string]$layer) {
    Set-Layer $layer
    $c = Get-Pt $x $y
    Invoke-Retry { $script:ms.AddCircle($c, $r) | Out-Null } | Out-Null
}

function Add-Tag([string]$txt, [double]$x, [double]$y, [double]$h, [string]$layer) {
    Set-Layer $layer
    $p = Get-Pt $x $y
    Invoke-Retry {
        $t = $script:ms.AddText($txt, $p, $h)
        $t.Alignment = 4
        $t.TextAlignmentPoint = $p
    } | Out-Null
}

$xs = @([double]0, [double]5000, [double]10000)
$ys = @([double]0, [double]4000, [double]8000)
$xl = @("A", "B", "C")
$yl = @("1", "2", "3")

# Ejes y burbujas
for ($i = 0; $i -lt 3; $i++) {
    $gx = $xs[$i]
    $gy = $ys[$i]
    Add-Line $gx -1000.0 $gx 9000.0 "S-GRID"
    Add-Line -1000.0 $gy 11000.0 $gy "S-GRID"
    Add-Circle $gx -1350.0 350.0 "S-GRID"
    Add-Tag $xl[$i] $gx -1350.0 250.0 "S-GRID-TXT"
    Add-Circle -1350.0 $gy 350.0 "S-GRID"
    Add-Tag $yl[$i] -1350.0 $gy 250.0 "S-GRID-TXT"
}

# Losa
Add-Rect 0.0 0.0 10000.0 8000.0 "S-SLAB"
Add-Tag "LOSA e=12" 2500.0 2000.0 250.0 "S-SLAB-TXT"

# Columnas 30x50 (ancho en X = 300, profundidad en Y = 500)
for ($i = 0; $i -lt 3; $i++) {
    for ($j = 0; $j -lt 3; $j++) {
        $x = $xs[$i]
        $y = $ys[$j]
        Add-Rect ($x - 150.0) ($y - 250.0) ($x + 150.0) ($y + 250.0) "S-COL"
        Add-Tag "C1 30X50" ($x - 350.0) ($y - 450.0) 200.0 "S-COL-TXT"
    }
}

# Vigas V1 (direccion X) 25x50: 3 filas x 2 tramos
for ($j = 0; $j -lt 3; $j++) {
    for ($i = 0; $i -lt 2; $i++) {
        $x0 = $xs[$i] + 150.0
        $x1 = $xs[$i + 1] - 150.0
        $y = $ys[$j]
        Add-Rect $x0 ($y - 125.0) $x1 ($y + 125.0) "S-BEAM"
        Add-Tag "V1 25X50" (($xs[$i] + $xs[$i + 1]) / 2.0) ($y + 300.0) 200.0 "S-BEAM-TXT"
    }
}

# Vigas V2 (direccion Y) 25x50: 3 columnas x 2 tramos
for ($i = 0; $i -lt 3; $i++) {
    for ($j = 0; $j -lt 2; $j++) {
        $x = $xs[$i]
        $y0 = $ys[$j] + 250.0
        $y1 = $ys[$j + 1] - 250.0
        Add-Rect ($x - 125.0) $y0 ($x + 125.0) $y1 "S-BEAM"
        Add-Tag "V2 25X50" ($x + 300.0) (($ys[$j] + $ys[$j + 1]) / 2.0) 200.0 "S-BEAM-TXT"
    }
}

# Nivel
Add-Tag "N.P.T. +3.00" 11500.0 4000.0 250.0 "S-LEVL-TXT"

# ---- Planta N2 (+6.00): misma retícula desplazada en Y ----
$dy = -14000.0
for ($i = 0; $i -lt 3; $i++) {
    for ($j = 0; $j -lt 3; $j++) {
        $x = $xs[$i]; $y = $ys[$j] + $dy
        Add-Rect ($x - 150.0) ($y - 250.0) ($x + 150.0) ($y + 250.0) "S-COL"
        Add-Tag "C1 30X50" ($x - 350.0) ($y - 450.0) 200.0 "S-COL-TXT"
    }
}
for ($j = 0; $j -lt 3; $j++) {
    for ($i = 0; $i -lt 2; $i++) {
        $x0 = $xs[$i] + 150.0; $x1 = $xs[$i + 1] - 150.0; $y = $ys[$j] + $dy
        Add-Rect $x0 ($y - 125.0) $x1 ($y + 125.0) "S-BEAM"
        Add-Tag "V1 25X50" (($xs[$i] + $xs[$i + 1]) / 2.0) ($y + 300.0) 200.0 "S-BEAM-TXT"
    }
}
for ($i = 0; $i -lt 3; $i++) {
    for ($j = 0; $j -lt 2; $j++) {
        $x = $xs[$i]; $y0 = $ys[$j] + 250.0 + $dy; $y1 = $ys[$j + 1] - 250.0 + $dy
        Add-Rect ($x - 125.0) $y0 ($x + 125.0) $y1 "S-BEAM"
        Add-Tag "V2 25X50" ($x + 300.0) ((($ys[$j] + $ys[$j + 1]) / 2.0) + $dy) 200.0 "S-BEAM-TXT"
    }
}
Add-Rect 0.0 $dy 10000.0 (8000.0 + $dy) "S-SLAB"
Add-Tag "LOSA e=12" 2500.0 (2000.0 + $dy) 250.0 "S-SLAB-TXT"
Add-Tag "N.P.T. +6.00" 11500.0 (4000.0 + $dy) 250.0 "S-LEVL-TXT"

# ---- Ejes de la planta N2 (mismo sistema que N1, desplazado en Y) ----
for ($i = 0; $i -lt 3; $i++) {
    $gx = $xs[$i]; $gy = $ys[$i] + $dy
    Add-Line $gx (-1000.0 + $dy) $gx (9000.0 + $dy) "S-GRID"
    Add-Line -1000.0 $gy 11000.0 $gy "S-GRID"
    Add-Circle $gx (-1350.0 + $dy) 350.0 "S-GRID"
    Add-Tag $xl[$i] $gx (-1350.0 + $dy) 250.0 "S-GRID-TXT"
    Add-Circle -1350.0 $gy 350.0 "S-GRID"
    Add-Tag $yl[$i] -1350.0 $gy 250.0 "S-GRID-TXT"
}

# ---- Alzado eje 1 (x de 20000 a 30000): niveles, columnas con altura, vigas y losas ----
$ox = 20000.0
foreach ($lv in @(0.0, 3000.0, 6000.0)) {
    Add-Line ($ox - 1000.0) $lv ($ox + 11000.0) $lv "S-LEVL"
}
Add-Tag "N.P.T. +0.00" ($ox - 2000.0) 250.0 250.0 "S-LEVL-TXT"
Add-Tag "N.P.T. +3.00" ($ox - 2000.0) 3250.0 250.0 "S-LEVL-TXT"
Add-Tag "N.P.T. +6.00" ($ox - 2000.0) 6250.0 250.0 "S-LEVL-TXT"
Add-Tag "ALZADO EJE 1" ($ox + 5000.0) -900.0 300.0 "S-LEVL-TXT"

# Columnas continuas de 0 a 6000 (ancho 300), con altura de cada tramo
for ($i = 0; $i -lt 3; $i++) {
    $cx = $ox + $xs[$i]
    Add-Rect ($cx - 150.0) 0.0 ($cx + 150.0) 6000.0 "S-COL"
    Add-Tag "H=3.00" ($cx + 450.0) 1500.0 200.0 "S-COL-TXT"
    Add-Tag "H=3.00" ($cx + 450.0) 4500.0 200.0 "S-COL-TXT"
}

# Losas (espesor 120, cara superior en el nivel) y vigas colgadas (peralte 500)
foreach ($lv in @(3000.0, 6000.0)) {
    Add-Rect $ox ($lv - 120.0) ($ox + 10000.0) $lv "S-SLAB"
    Add-Tag "LOSA e=12" ($ox + 5000.0) ($lv + 150.0) 200.0 "S-SLAB-TXT"
    for ($i = 0; $i -lt 2; $i++) {
        $x0 = $ox + $xs[$i] + 150.0; $x1 = $ox + $xs[$i + 1] - 150.0
        Add-Rect $x0 ($lv - 620.0) $x1 ($lv - 120.0) "S-BEAM"
        Add-Tag "V1 25X50" ((($x0 + $x1) / 2.0)) ($lv - 800.0) 200.0 "S-BEAM-TXT"
    }
}

# Verificacion: conteo por capa
$conteo = @{}
for ($k = 0; $k -lt $ms.Count; $k++) {
    $l = $ms.Item($k).Layer
    if ($conteo.ContainsKey($l)) { $conteo[$l] = $conteo[$l] + 1 } else { $conteo[$l] = 1 }
}
$doc.Save()
"Guardado: " + $doc.FullName
"Documento: " + $doc.Name
"Entidades totales: " + $ms.Count
$conteo.GetEnumerator() | Sort-Object Name | ForEach-Object { $_.Name + " : " + $_.Value }
