# Original hand-plotted vectors for the private Local menu.
# Renders only these paths. No fonts, third-party art, game or network needed.
# The release embeds the pinned output. Repainting is optional for artists.
using namespace System.Windows
using namespace System.Windows.Media
using namespace System.Windows.Media.Imaging
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Output)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore
$visual = [DrawingVisual]::new()
$board = $visual.RenderOpen()
$dark = '1B1522'
$cream = 'FFF1BC'
$red = 'E93F39'
$brushes = @{}
function Get-InkBrush([string]$color) {
    if (!$color) { return $null }
    if (!$brushes.ContainsKey($color)) {
        $brush = [SolidColorBrush]::new([ColorConverter]::ConvertFromString("#$color"))
        $brush.Freeze()
        $brushes[$color] = $brush
    }
    $brushes[$color]
}
function Write-InkShape([string]$d,[string]$fill,[string]$ink=$dark,[double]$weight=8) {
    $pen = $null
    if ($ink -and $weight -gt 0) {
        $pen = [Pen]::new((Get-InkBrush $ink),$weight)
        $pen.StartLineCap = $pen.EndLineCap = [PenLineCap]::Round
        $pen.LineJoin = [PenLineJoin]::Round
    }
    $board.DrawGeometry((Get-InkBrush $fill),$pen,[Geometry]::Parse($d))
}
function Write-InkLine([string]$d,[string]$ink=$dark,[double]$weight=6) {
    Write-InkShape $d '' $ink $weight
}
function Write-InkDot([double]$x,[double]$y,[double]$rx,[double]$ry,[string]$color) {
    $board.DrawEllipse((Get-InkBrush $color),$null,[Point]::new($x,$y),$rx,$ry)
}
function Write-InkBolt([double]$x,[double]$y,[double]$r=10) {
    Write-InkDot $x $y ($r+3) ($r+3) $dark
    Write-InkDot $x $y $r $r '8996A3'
    Write-InkDot ($x-1) ($y-2) ($r-2) ($r-2) 'C8D3D1'
    $board.PushTransform([TranslateTransform]::new($x,$y))
    Write-InkLine 'M-4,3 L4,-3' $dark 4
    $board.Pop()
}
# Page, 1200 x 800. Small nicks, folded corner, three punched holes.
Write-InkShape 'M43,98 L1141,54 Q1150,59 1149,73 L1170,698 1085,771 72,797 Q60,785 61,752 Z' '610C1120' '' 0
Write-InkShape 'M48,84 Q303,73 523,76 L529,84 537,72 Q944,59 1132,44 L1146,397 1139,407 1148,412 1155,662 1066,754 Q536,754 77,780 L65,682 57,664 64,659 54,392 44,159 51,146 43,141 Z' 'D1A55C' $dark 12
Write-InkShape 'M50,83 Q291,74 520,76 L530,85 539,74 Q927,57 1131,48 L1139,396 1132,410 1142,416 1150,660 1051,740 Q502,740 83,763 L70,677 61,663 69,657 52,190 Z' $cream '' 0
Write-InkShape 'M54,91 L1127,55 1129,70 125,107 90,754 81,755 72,677 64,663 71,658 Z' 'FFF9DC' '' 0
Write-InkShape 'M564,81 L602,79 621,572 581,574 Z' '28A06E28' '' 0
Write-InkLine 'M600,84 Q596,280 622,563 M104,140 L79,126 M111,133 L101,119' '95FFF9D6' 5
Write-InkLine 'M97,201 Q571,181 1108,175 M103,280 L1107,259 M95,369 L1110,345 M99,452 L1110,431 M107,532 L1108,507' '384A8592' 4
Write-InkLine 'M110,108 L128,563' '69D55D4A' 4
Write-InkLine 'M92,630 L92,709 M101,652 L101,684 M1109,128 L1114,192 M1102,165 L1105,188 M865,722 L986,717' '7CA8763F' 4
Write-InkLine 'M1076,738 Q1066,687 1046,656 L1142,655' 'C3904E' 10
Write-InkShape 'M1064,755 Q1073,700 1045,653 Q1096,673 1156,662 Q1129,717 1064,755 Z' 'FFFAD7' $dark 8
Write-InkLine 'M1067,671 Q1084,689 1079,717 L1127,677 Q1104,681 1067,671' 'EFCE80' 9
foreach($y in 229,346,463) {
    $x = 70 + [int]($y/24)
    Write-InkDot $x ($y+3) 15 17 'FFFADE'
    Write-InkDot $x $y 14 15 $dark
    Write-InkDot ($x+1) ($y+2) 9 10 '323E45'
}
# Torn strips of translucent buff tape. A bent corner and a half caught air bubble.
Write-InkShape 'M109,83 L322,9 316,28 329,32 319,46 333,51 325,64 340,73 133,147 139,130 126,123 135,110 117,105 122,95 Z' 'F3F8CA67' $dark 6
Write-InkShape 'M124,86 L307,21 302,33 136,94 Z M139,122 L316,58 321,68 148,132 Z' '9BFFF0A9' '' 0
Write-InkLine 'M265,44 L286,59 292,75 M166,112 Q170,95 190,95' 'B4AE7026' 4
Write-InkShape 'M880,12 L1070,50 1055,60 1064,69 1050,78 1058,85 1045,93 1051,110 862,72 875,61 866,48 876,38 868,32 Z' 'F3F8CA67' $dark 6
Write-InkShape 'M887,23 L1049,54 1041,63 890,34 Z M886,59 L1040,89 1035,96 883,68 Z' 'ADFFF5B2' '' 0
Write-InkLine 'M922,33 L937,52 937,72 M1009,71 L1023,58' 'A4AF7120' 4
# Torn ticket perforation
for ($i=0; $i -lt 34; ++$i) {
    $x = 104 + $i*29
    $y = 574 - [int]($i*.35)
    $end = $x + 14 + ($i%3)
    Write-InkLine "M$x,$y L$end,$y" '8D6346' 4.5
}
# Ink overlay, 700 x 400 at (0,800). Each letter gets its own skeleton.
# Two passes give a slightly offset marker stroke and a dark outer contour.
$board.PushTransform([TranslateTransform]::new(0,800))
Write-InkShape 'M57,99 L411,65 398,93 420,101 413,123 72,155 85,131 60,130 Z' 'FFE26D' '' 0
$crew = @(
    'M143,59 C74,9 49,187 146,141',
    'M181,153 Q176,89 170,43 C236,16 249,87 182,101 M191,100 L246,146',
    'M316,38 L262,42 Q276,90 272,140 L326,136 M273,87 L309,81',
    'M343,36 Q355,106 368,134 L392,63 Q398,94 421,130 L434,26'
)
foreach($letter in $crew) { Write-InkLine $letter $dark 21 }
Write-InkLine 'M69,62 L43,49 M89,23 L83,9 M430,150 L453,157' $red 8
# Skewed mint name label. Caption is the original game's narrow menu font in Unity.
Write-InkShape 'M462,51 L624,27 638,112 473,140 Z' 'B17D3F' '' 0
Write-InkShape 'M453,45 Q542,40 622,20 L634,103 Q526,115 471,130 Z' '54EEBF' $dark 8
Write-InkLine 'M470,53 Q541,48 612,31' 'C0FFDB' 6
Write-InkLine 'M483,119 L626,95' '23B793' 6
$wanted = @(
    'M75,195 Q80,240 93,285 L118,223 139,283 Q151,221 155,182',
    'M168,280 Q174,243 195,179 Q221,235 227,277 M179,249 L211,243',
    'M256,281 L246,176 Q272,202 310,267 L306,168',
    'M339,179 Q367,177 396,170 M368,178 L373,267',
    'M471,169 L421,173 Q422,215 430,265 L475,260 M428,217 L459,210',
    'M503,259 L494,159 C574,147 579,255 503,259 Z',
    'M593,149 Q586,193 589,223'
)
$board.PushTransform([TranslateTransform]::new(3,5))
foreach($letter in $wanted) { Write-InkLine $letter $dark 32 }
Write-InkDot 591 257 16 17 $dark
$board.Pop()
foreach($letter in $wanted) { Write-InkLine $letter $dark 29 }
Write-InkDot 588 252 16 17 $dark
foreach($letter in $wanted) { Write-InkLine $letter 'FA5242' 14 }
Write-InkDot 588 252 8 9 'FA5242'
Write-InkLine 'M136,326 Q300,293 575,294 Q293,309 254,329 M542,312 Q574,310 590,310' 'E63734' 8
Write-InkLine 'M636,167 Q689,150 665,104 C637,71 621,151 682,149 M668,133 L685,148 669,162' '333B53' 7
$board.Pop()
# A separate illustrated vent at (700,800), 500 x 400. The badge ducks behind
# the foreground lip. It is the user's existing unmodified helmet sprite.
$board.PushTransform([TranslateTransform]::new(700,800))
Write-InkShape 'M37,315 Q167,343 423,297 L447,326 Q411,387 118,385 L36,360 18,338 Z' '58C38438' '' 0
Write-InkShape 'M361,290 L410,172 Q429,175 453,191 L479,327 Q449,350 387,347 Z' '627386' $dark 10
Write-InkShape 'M404,169 L420,160 Q460,192 466,244 L481,305 389,317 Z' '99ACB3' $dark 8
Write-InkLine 'M435,198 L451,288 M422,200 L433,287' '354055' 8
Write-InkShape 'M45,326 L77,198 Q121,172 335,183 L377,294 397,348 Q230,372 56,372 Z' '475466' $dark 11
Write-InkShape 'M44,322 Q61,231 78,193 Q200,177 326,172 Q348,203 393,327 Q228,340 51,352 Z' 'A9B3BA' $dark 10
Write-InkShape 'M58,324 L90,203 319,186 326,198 105,219 72,329 Z' 'DDEAE6' '' 0
Write-InkShape 'M89,319 L118,225 Q210,208 309,207 L348,305 Q244,316 89,319 Z' '161423' $dark 8
Write-InkLine 'M115,298 L133,237 301,220 315,254' '343046' 10
Write-InkBolt 79 329 7
Write-InkBolt 370 317 7
Write-InkBolt 91 213 6
Write-InkBolt 325 192 6
Write-InkLine 'M45,291 Q19,263 37,245 M27,302 L10,280 M435,349 L467,346 M462,362 L482,350' $dark 7
# Two little bolts scattered next to the grate.
Write-InkShape 'M43,158 L53,146 75,163 68,172 Z M37,155 L52,137 63,142 44,162 Z' '9BAFB5' $dark 6
Write-InkLine 'M63,153 L56,163' $dark 4
Write-InkShape 'M438,122 L425,118 432,88 443,93 Z M420,114 L441,121 439,135 415,128 Z' 'B0BDC3' $dark 6
Write-InkLine 'M433,102 L440,105' $dark 4
# Three nervous ink marks.
Write-InkLine 'M83,84 L53,66 M107,60 L96,28 M139,54 L145,20' $dark 11
Write-InkLine 'M83,84 L53,66 M107,60 L96,28 M139,54 L145,20' 'F96B32' 5
$board.Pop()
# Two ticket shapes, 500 x 150. Lettering remains live.
foreach ($left in 0,500) {
    $board.PushTransform([TranslateTransform]::new($left,1200))
    $fill = if ($left) { '75D8FF' } else { '76F599' }
    $dim = if ($left) { '3487BF' } else { '29A365' }
    $light = if ($left) { 'CEF4FF' } else { 'CCFFD7' }
    Write-InkShape 'M20,27 L479,15 481,38 Q453,74 482,89 L479,130 Q201,128 21,140 L19,92 Q54,78 21,56 Z' $dim $dark 11
    Write-InkShape 'M18,20 Q252,10 479,13 L480,38 Q445,63 478,84 L475,110 Q257,111 20,124 L19,96 Q48,69 20,55 Z' $fill $dark 7
    Write-InkLine 'M35,32 L270,24 M304,24 L356,24 M45,43 L73,42' $light 7
    Write-InkLine 'M338,103 L461,99 M437,89 L456,88' $dim 6
    Write-InkLine 'M99,33 L100,45 M101,59 L102,70 M102,85 L103,100' $dark 5
    if ($left) {
        Write-InkLine 'M49,61 L49,93 78,92 M56,81 L82,51 63,51 M82,51 L83,70' $dark 8
    } else {
        Write-InkShape 'M49,45 Q57,68 51,94 L89,67 Z' 'FFFEED' $dark 7
    }
    $board.Pop()
}
$board.PushTransform([TranslateTransform]::new(1000,1200))
Write-InkShape 'M22,16 L101,14 Q110,46 103,96 Q82,106 17,101 L12,34 Z' 'B88B50' $dark 9
Write-InkShape 'M24,11 Q55,15 100,10 L102,85 Q66,92 16,87 L13,26 Z' 'FFFADF' $dark 7
Write-InkLine 'M37,53 L80,46' $dark 12
$board.Pop()
$board.PushTransform([TranslateTransform]::new(1120,1200))
Write-InkLine 'M17,39 C19,6 80,13 63,52 C58,66 30,61 42,88' $dark 20
Write-InkLine 'M17,39 C19,6 80,13 63,52 C58,66 30,61 42,88' 'F85437' 10
Write-InkDot 46 115 11 11 $dark
Write-InkDot 46 115 5 5 'F85437'
$board.Pop()
# Lobby trim at (0,1350). A torn stationery label on the vent grill.
$board.PushTransform([TranslateTransform]::new(0,1350))
Write-InkShape 'M11,18 Q300,8 621,15 L1173,14 1192,27 1191,134 1176,150 32,153 10,138 Z' '394154' $dark 10
Write-InkShape 'M15,24 L1170,17 1186,30 1185,115 1170,130 16,136 Z' '59687B' '' 0
Write-InkLine 'M309,23 L681,25 M710,23 L837,21 M1093,23 L1162,24' '94A3B3' 7
Write-InkShape 'M475,36 Q740,31 1142,32 L1147,126 469,135 Z' '1B2532' $dark 6
Write-InkLine 'M483,46 L1132,41' '050F1B' 8
Write-InkBolt 1169 55
Write-InkBolt 1170 112
Write-InkShape 'M32,19 L433,10 420,35 438,47 428,64 441,75 430,90 443,105 432,120 444,139 41,149 53,117 36,97 46,74 33,55 43,40 Z' 'FFDD79' $dark 8
Write-InkLine 'M95,29 L408,20 M74,38 L218,33' 'FFF1B3' 7
Write-InkLine 'M180,132 L419,124 M349,117 L415,114' 'D6A452' 6
$board.Pop()
# Lip and hinged-grate sticker at (0,1510), 400 x 90.
$board.PushTransform([TranslateTransform]::new(0,1510))
Write-InkShape 'M18,24 Q153,27 370,8 L384,59 361,75 35,81 Z' '445065' $dark 10
Write-InkShape 'M18,24 Q232,21 368,8 L381,49 Q163,61 27,58 Z' '9EACB9' $dark 7
Write-InkLine 'M68,34 L208,28 M243,27 L283,24' 'DAE9E6' 6
Write-InkBolt 42 42 7
Write-InkBolt 356 33 7
$board.Pop()
# Folded ticket 400 x 90. Separate tintable seat visor at (1024,1510).
$board.PushTransform([TranslateTransform]::new(400,1510))
Write-InkShape 'M17,12 Q87,16 382,7 L393,26 385,72 20,85 11,56 21,35 9,28 Z' 'FBDB6D' $dark 8
Write-InkLine 'M31,21 L275,16 M293,16 L320,15' 'FFF8BD' 5
Write-InkLine 'M49,71 L369,62' 'E8AC4E' 6
$board.Pop()
$board.PushTransform([TranslateTransform]::new(800,1510))
Write-InkLine 'M12,61 Q62,19 203,18 M117,59 L197,40' $red 14
$board.Pop()
$board.PushTransform([TranslateTransform]::new(1024,1510))
Write-InkShape 'M10,25 Q58,5 72,24 Q83,70 17,62 Q2,58 10,25 Z' '939393' '0B0B0B' 8
Write-InkShape 'M13,28 Q58,10 69,27 Q73,46 28,50 Q9,53 13,28 Z' 'FFFFFF' '' 0
$board.Pop()
$board.PushTransform([TranslateTransform]::new(1112,1510))
Write-InkLine 'M12,50 C19,27 46,71 68,31' $dark 8
Write-InkLine 'M51,25 L72,25 69,50' $dark 8
$board.Pop()
# Title tickets: the game still owns each label, icon, hit area and click.
# Paired rest/hover prints at (0/600,1600+132*row), each 600 by 132.
# Draw the marks separately at small sizes to keep the outline legible.
function Write-CrewStub([int]$row,[string]$face,[string]$lit,[string]$shade,[string]$stub,[string]$edge) {
    foreach ($over in 0,1) {
        $board.PushTransform([TranslateTransform]::new(($over*600),(1600+132*$row)))
        $rim = if ($over) { 'B1FFDC' } else { $dark }
        $paper = if ($over) { $lit } else { $face }
        $glint = if ($over) { 'EAFFEF' } else { $edge }
        # The black bit just under the right edge is a folded sheet, not a transparent notch.
        Write-InkShape 'M10,24 Q149,18 316,18 L584,17 589,46 Q568,60 589,80 L585,112 Q410,125 189,122 L11,125 9,90 Q30,72 9,55 Z' '880D0D1A' '' 0
        Write-InkShape 'M11,11 Q152,6 341,11 L581,8 587,42 Q562,58 586,77 L580,112 Q447,115 331,114 L15,119 10,85 Q32,65 10,48 Z' $shade $rim 10
        Write-InkShape 'M16,16 Q214,10 381,16 L577,14 581,40 Q556,58 580,80 L578,94 Q322,106 19,102 L16,88 Q37,64 15,47 Z' $paper '' 0
        if ($row -lt 5) {
            $cut = if ($row -eq 4) { 123 } else { 171 }
            $board.PushTransform([ScaleTransform]::new(($cut/171),1))
            Write-InkShape 'M17,16 L165,13 159,100 20,102 16,87 Q37,65 16,46 Z' $stub '' 0
            Write-InkLine 'M169,13 L169,26 M167,45 L166,56 M165,75 L164,85 M163,101 L162,111' $dark 8
            Write-InkLine 'M26,28 L30,23 83,21 M104,21 L123,21' '91FFFFFF' 5
            $board.Pop()
            Write-InkLine "M$($cut+21),22 Q320,19 385,22 M406,22 L447,21" $glint 5
        } else {
            Write-InkLine 'M35,25 Q115,19 207,22 M222,22 L253,22' $glint 6
            Write-InkBolt 57 65 12
        }
        Write-InkLine 'M568,24 L571,35 M557,102 L473,104' $glint 5
        if ($row -eq 0) {
            # A hand-drawn launch arrow on the Play ticket.
            Write-InkShape 'M213,51 L285,47 282,28 342,58 276,92 280,71 214,74 226,62 Z' 'FFF8D5' $dark 7
            Write-InkLine 'M255,58 L305,55' 'FFC768' 6
        } elseif ($row -eq 1) {
            # An open vent and one wobbling screw under the AI button.
            Write-InkShape 'M211,78 L235,45 327,47 347,82 346,92 209,90 Z' '768299' $dark 7
            Write-InkShape 'M231,71 L241,53 316,53 327,75 Z' '232033' $dark 6
            Write-InkShape 'M235,44 L230,20 318,15 326,45 Z' 'AAB9C3' $dark 7
            Write-InkLine 'M252,29 L299,27 M255,38 L300,36' $dark 5
            Write-InkLine 'M213,53 L201,44 M218,37 L213,25 M343,45 L355,31' $dark 6
            Write-InkDot 222 83 4 4 'E0FAF6'
            Write-InkDot 335 83 4 4 'E0FAF6'
        }
        $board.Pop()
    }
}
Write-CrewStub 0 'C9353F' 'F44845' '88263A' 'FF8371' 'FF9A80'
Write-CrewStub 1 'FFDD71' 'FFF3AA' 'D99837' 'FFF0B2' 'FFF9E0'
Write-CrewStub 2 '2464A1' '2E83BD' '203956' '7ECCF2' '62A9DF'
Write-CrewStub 3 '6D4891' '9569BF' '442A61' 'C5A3ED' 'C292DB'
Write-CrewStub 4 '126162' '128981' '113948' '68CABC' '63BEAC'
Write-CrewStub 5 '3B4B62' '546B8C' '202637' '73839B' '8095B3'
Write-CrewStub 6 '773446' 'BA4855' '4D2636' 'EE7174' 'D2707A'
$board.Close()
$bitmap = [RenderTargetBitmap]::new(1200,2524,96,96,[PixelFormats]::Pbgra32)
$bitmap.Render($visual)
$encoder = [PngBitmapEncoder]::new()
$encoder.Frames.Add([BitmapFrame]::Create($bitmap))
$stream = [IO.File]::Open([IO.Path]::GetFullPath($Output),[IO.FileMode]::CreateNew,[IO.FileAccess]::Write)
try { $encoder.Save($stream) } finally { $stream.Dispose() }
