# Mengubah bingkai yang lubang fotonya ditandai KOTAK HITAM menjadi PNG dengan lubang TRANSPARAN,
# lalu mencetak koordinat setiap lubang (slots) dalam format JSON template.
#
# Cara pakai (Windows PowerShell, dari folder proyek):
#   powershell -ExecutionPolicy Bypass -File tools\lubang-hitam-ke-transparan.ps1 `
#       -InputPath web\public\templates\nama.png -OutputPath web\public\templates\nama.png
#
# Hanya area hitam yang besar (>= 0,5% luas gambar) yang dianggap lubang; tulisan/hiasan hitam kecil tetap utuh.
# Simpan dulu file aslinya di tempat lain jika InputPath dan OutputPath sama.

param(
    [Parameter(Mandatory = $true)][string]$InputPath,
    [Parameter(Mandatory = $true)][string]$OutputPath,
    # Piksel dianggap "hitam" jika R, G, dan B semuanya di bawah nilai ini (0-255).
    [int]$Threshold = 40
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

public static class BlackHoles
{
    // Mengembalikan daftar lubang [x, y, w, h], urut dari atas ke bawah lalu kiri ke kanan.
    public static List<int[]> Convert(string input, string output, int threshold)
    {
        Bitmap bmp;
        using (var src = new Bitmap(input))
        {
            bmp = src.Clone(new Rectangle(0, 0, src.Width, src.Height), PixelFormat.Format32bppArgb);
        }
        int w = bmp.Width, h = bmp.Height;
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        var px = new byte[data.Stride * h];
        Marshal.Copy(data.Scan0, px, 0, px.Length);

        var dark = new bool[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * data.Stride + x * 4; // BGRA
                dark[y * w + x] = px[i + 3] > 0 && px[i] < threshold && px[i + 1] < threshold && px[i + 2] < threshold;
            }

        var seen = new bool[w * h];
        var queue = new int[w * h];
        var holes = new List<int[]>();
        int minArea = (int)(w * h * 0.005);
        for (int start = 0; start < w * h; start++)
        {
            if (!dark[start] || seen[start]) continue;
            int head = 0, tail = 0, count = 0;
            int minX = w, minY = h, maxX = 0, maxY = 0;
            queue[tail++] = start; seen[start] = true;
            var members = new List<int>();
            while (head < tail)
            {
                int p = queue[head++], x = p % w, y = p / w;
                count++; members.Add(p);
                if (x < minX) minX = x; if (x > maxX) maxX = x;
                if (y < minY) minY = y; if (y > maxY) maxY = y;
                if (x > 0 && dark[p - 1] && !seen[p - 1]) { seen[p - 1] = true; queue[tail++] = p - 1; }
                if (x < w - 1 && dark[p + 1] && !seen[p + 1]) { seen[p + 1] = true; queue[tail++] = p + 1; }
                if (y > 0 && dark[p - w] && !seen[p - w]) { seen[p - w] = true; queue[tail++] = p - w; }
                if (y < h - 1 && dark[p + w] && !seen[p + w]) { seen[p + w] = true; queue[tail++] = p + w; }
            }
            if (count < minArea) continue;
            // Area hitam besar ini adalah lubang foto: jadikan transparan.
            foreach (int p in members) px[(p / w) * data.Stride + (p % w) * 4 + 3] = 0;
            holes.Add(new[] { minX, minY, maxX - minX + 1, maxY - minY + 1 });
        }

        Marshal.Copy(px, 0, data.Scan0, px.Length);
        bmp.UnlockBits(data);
        bmp.Save(output, ImageFormat.Png);
        bmp.Dispose();

        holes.Sort((a, b) => Math.Abs(a[1] - b[1]) < Math.Min(a[3], b[3]) / 2 ? a[0].CompareTo(b[0]) : a[1].CompareTo(b[1]));
        return holes;
    }
}
'@

$inPath = (Resolve-Path $InputPath).Path
$outPath = [IO.Path]::GetFullPath((Join-Path (Get-Location) $OutputPath))
# Tulis ke file sementara dulu supaya InputPath dan OutputPath boleh sama.
$temp = [IO.Path]::GetTempFileName() + '.png'
$holes = [BlackHoles]::Convert($inPath, $temp, $Threshold)
Move-Item -Force $temp $outPath

$size = [System.Drawing.Image]::FromFile($outPath)
$width = $size.Width; $height = $size.Height
$size.Dispose()

Write-Host "Tersimpan: $outPath ($width x $height), $($holes.Count) lubang dijadikan transparan." -ForegroundColor Green
$slots = ($holes | ForEach-Object { '    { "x": ' + $_[0] + ', "y": ' + $_[1] + ', "w": ' + $_[2] + ', "h": ' + $_[3] + ' }' }) -join ",`n"
Write-Output "{`n  `"width`": $width,`n  `"height`": $height,`n  `"slots`": [`n$slots`n  ]`n}"
