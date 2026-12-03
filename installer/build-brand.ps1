param([Parameter(Mandatory = $true)][string]$OutputDirectory)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null

function RoundedPath([float]$X, [float]$Y, [float]$Width, [float]$Height, [float]$Radius) {
    $path = [Drawing.Drawing2D.GraphicsPath]::new()
    $span = 2 * $Radius
    $path.AddArc($X, $Y, $span, $span, 180, 90)
    $path.AddArc(($X + $Width - $span), $Y, $span, $span, 270, 90)
    $path.AddArc(($X + $Width - $span), ($Y + $Height - $span), $span, $span, 0, 90)
    $path.AddArc($X, ($Y + $Height - $span), $span, $span, 90, 90)
    $path.CloseFigure()
    $path
}

function PaintMark([Drawing.Graphics]$Canvas, [float]$X, [float]$Y, [float]$Size) {
    $state = $Canvas.Save()
    $Canvas.TranslateTransform($X, $Y)
    $Canvas.ScaleTransform($Size / 256, $Size / 256)
    $Canvas.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $dark = [Drawing.ColorTranslator]::FromHtml('#203554')
    $teal = [Drawing.ColorTranslator]::FromHtml('#197A83')
    $white = [Drawing.ColorTranslator]::FromHtml('#F4FAFF')
    $mint = [Drawing.ColorTranslator]::FromHtml('#B4F0E1')

    $shape = RoundedPath 8 8 240 240 58
    $background = [Drawing.Drawing2D.LinearGradientBrush]::new(
        [Drawing.RectangleF]::new(0, 0, 256, 256), $dark, $teal, 38)
    $monitor = RoundedPath 47 59 156 105 17
    $phone = RoundedPath 146 103 66 101 15
    $pen = [Drawing.Pen]::new($white, 12)
    $stand = [Drawing.SolidBrush]::new($white)
    $phoneFill = [Drawing.SolidBrush]::new($mint)
    $phoneScreen = [Drawing.SolidBrush]::new($dark)
    $display = RoundedPath 157 114 44 67 8
    $base = RoundedPath 84 182 46 11 5.5
    try {
        $Canvas.FillPath($background, $shape)
        $Canvas.DrawPath($pen, $monitor)
        $Canvas.FillRectangle($stand, 101, 163, 12, 22)
        $Canvas.FillPath($stand, $base)
        $Canvas.FillPath($phoneFill, $phone)
        $Canvas.FillPath($phoneScreen, $display)
        $Canvas.FillEllipse($phoneScreen, 174, 187, 10, 10)
    } finally {
        foreach ($resource in @($shape, $background, $monitor, $phone, $pen, $stand, $phoneFill, $phoneScreen, $display, $base)) {
            $resource.Dispose()
        }
        $Canvas.Restore($state)
    }
}

$sizes = @(16, 20, 24, 32, 40, 48, 64, 128, 256)
$frames = New-Object 'System.Collections.Generic.List[byte[]]'
foreach ($size in $sizes) {
    $bitmap = [Drawing.Bitmap]::new($size, $size, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    $bytes = [IO.MemoryStream]::new()
    try {
        PaintMark $graphics 0 0 $size
        $bitmap.Save($bytes, [Drawing.Imaging.ImageFormat]::Png)
        $frames.Add($bytes.ToArray())
        if ($size -eq 256) { [IO.File]::WriteAllBytes((Join-Path $OutputDirectory 'PhoneStage-icon.png'), $bytes.ToArray()) }
    } finally {
        $graphics.Dispose()
        $bitmap.Dispose()
        $bytes.Dispose()
    }
}

$icon = [IO.BinaryWriter]::new([IO.File]::Create((Join-Path $OutputDirectory 'PhoneStage.ico')))
try {
    $icon.Write([uint16]0)
    $icon.Write([uint16]1)
    $icon.Write([uint16]$sizes.Count)
    $offset = 6 + $sizes.Count * 16
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $size = [byte]($sizes[$i] % 256)
        $icon.Write($size)
        $icon.Write($size)
        $icon.Write([byte]0)
        $icon.Write([byte]0)
        $icon.Write([uint16]1)
        $icon.Write([uint16]32)
        $icon.Write([uint32]$frames[$i].Length)
        $icon.Write([uint32]$offset)
        $offset += $frames[$i].Length
    }
    foreach ($frame in $frames) { $icon.Write($frame) }
} finally { $icon.Dispose() }

foreach ($view in @(@{Name='banner';Width=493;Height=58}, @{Name='welcome';Width=493;Height=312})) {
    $image = [Drawing.Bitmap]::new($view.Width, $view.Height, [Drawing.Imaging.PixelFormat]::Format24bppRgb)
    $graphics = [Drawing.Graphics]::FromImage($image)
    try {
        $graphics.Clear([Drawing.Color]::White)
        if ($view.Name -eq 'banner') {
            PaintMark $graphics 436 4 50
        } else {
            $rail = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#EBF4F7'))
            try { $graphics.FillRectangle($rail, 0, 0, 160, 312) } finally { $rail.Dispose() }
            PaintMark $graphics 24 93 112
        }
        $image.Save((Join-Path $OutputDirectory ($view.Name + '.bmp')), [Drawing.Imaging.ImageFormat]::Bmp)
    } finally {
        $graphics.Dispose()
        $image.Dispose()
    }
}
