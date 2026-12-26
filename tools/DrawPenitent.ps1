# Rebuild the original transparent Church sprite and dialogue icon.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$dest = (Resolve-Path "$PSScriptRoot\..\content\Penitent").Path
function Canvas($w,$h) {
    $script:image = [Drawing.Bitmap]::new($w*3,$h*3)
    $script:g = [Drawing.Graphics]::FromImage($image)
    $g.SmoothingMode = 'AntiAlias'
    $g.ScaleTransform(3,3)
}
function Save($name) {
    $g.Dispose()
    $image.Save("$dest\$name.png",[Drawing.Imaging.ImageFormat]::Png)
    $image.Dispose()
}
function Shape($hex,[int[]]$xy,$stroke=0) {
    [Drawing.Point[]]$points = for ($i=0;$i -lt $xy.Length;$i+=2) {
        [Drawing.Point]::new($xy[$i],$xy[$i+1])
    }
    $brush = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml("#$hex"))
    $g.FillPolygon($brush,$points)
    $brush.Dispose()
    if ($stroke) {
        $pen = [Drawing.Pen]::new([Drawing.ColorTranslator]::FromHtml('#201925'),$stroke)
        $pen.LineJoin = 'Round'
        $g.DrawPolygon($pen,$points)
        $pen.Dispose()
    }
}
function Book {
    Shape 672738 (6,18,45,25,50,29,55,25,94,18,97,80,57,86,50,91,43,86,3,80) 4
    Shape e7a948 (6,67,43,73,50,79,57,73,94,67,94,76,56,83,50,86,44,83,6,76) 2
    Shape ffe6a4 (9,12,41,17,50,24,57,17,91,12,94,68,59,73,50,80,40,73,6,68) 3
    Shape d6995b (41,19,50,26,58,18,54,71,50,77,46,71)
    Shape 9c2832 (61,19,69,18,70,92,65,86,60,94)
    Shape 762b38 (28,25,32,37,41,43,32,47,28,63,24,47,15,41,24,37)
    Shape ffce52 (28,36,32,43,28,49,24,42)
    foreach ($y in 27,35,43,51,59) { Shape 9f613d (73,$y,86,($y-3),86,$y,73,($y+3)) }
}
Canvas 100 100
Book
Save book
Canvas 188 308
# Tarnished brass halo, broken at the crown.
Shape d58831 (43,90,29,63,34,34,58,14,79,12,78,23,61,26,46,40,43,59,52,78) 4
Shape ffcc53 (105,13,128,19,147,38,150,63,135,88,122,84,136,60,133,42,120,30,104,25) 4
Shape ffd15d (92,3,99,19,92,34,84,19) 3
# Boots and layered plum cassock.
Shape 483342 (49,272,88,274,83,298,61,304,30,302,31,294,48,285) 5
Shape 483342 (103,270,141,277,143,288,158,295,159,302,115,303,102,298) 5
Shape 443048 (58,106,129,101,144,182,143,205,163,283,144,281,136,289,110,287,97,293,80,286,60,292,24,283,41,228,39,196) 6
Shape 73506a (65,174,75,187,51,284,32,280,56,212)
Shape 261f32 (85,188,82,284,61,286,73,233,74,260)
Shape '271e31' (108,194,129,224,121,211,146,279,133,283,108,260)
Shape ab3440 (78,154,110,154,115,262,96,286,76,264) 4
Shape f1af45 (82,188,85,260,96,274,108,259,106,209,112,261,96,282,79,263)
Shape ffcb5c (96,215,100,236,106,242,100,246,96,261,91,246,85,242,91,236) 2
# Shoulder mantle and peaked hood.
Shape 963044 (58,90,25,109,11,155,48,178,90,191,157,165,178,149,160,111,119,91) 6
Shape e35a44 (24,125,31,111,59,100,88,132,49,119)
Shape e4a44c (19,139,89,172,164,134,165,141,90,181,17,146)
Shape 543852 (37,89,48,49,66,32,106,23,129,42,148,95,123,119,95,137,60,118) 6
Shape 91617a (42,88,51,50,68,35,102,28,76,48,82,38,61,66,52,95)
Shape 321f36 (107,31,126,44,144,94,118,119,124,95,114,57)
Shape e6a748 (50,94,65,61,92,43,119,62,132,99,94,131) 4
Shape 201927 (57,92,73,65,92,52,112,67,125,97,94,124)
Shape ffb733 (73,79,85,83,84,90,78,91)
Shape fff3ac (77,81,83,84,81,88)
Shape ffb733 (102,84,114,79,110,91,103,91)
Shape fff3ac (104,85,111,81,108,88)
Shape 713041 (62,99,95,112,120,100,96,124)
Shape ffd05c (92,45,97,55,92,65,87,55)
# Oversized sleeves, book and gloves.
Shape 563953 (25,128,9,168,17,197,47,213,62,179,39,165) 5
Shape 8a5970 (26,141,16,167,21,187,28,171,45,176,31,164)
Shape 563953 (162,128,179,167,173,197,143,213,126,179,148,160) 5
Shape 35273b (165,150,174,166,170,192,148,204,152,189,163,178)
$saved = $g.Save()
$g.TranslateTransform(38,116)
$g.ScaleTransform(1.12,1.08)
Book
$g.Restore($saved)
Shape db995c (34,177,42,169,49,181,64,186,61,193,67,197,62,207,45,205,34,195) 4
Shape db995c (154,177,146,169,139,181,124,186,127,193,121,197,126,207,143,205,154,195) 4
Shape 794337 (41,185,62,192,60,195,45,191)
Shape 794337 (147,185,126,192,128,195,143,191)
Save penitent
