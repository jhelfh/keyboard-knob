$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

public static class KeyboardKnobIconBuilder
{
    static PointF[] Points(params float[] values)
    {
        var points = new PointF[values.Length / 2];
        for (var i = 0; i < points.Length; i++) points[i] = new PointF(values[2 * i], values[2 * i + 1]);
        return points;
    }

    static Bitmap Draw(int size)
    {
        var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        using (var tile = new SolidBrush(Color.FromArgb(8, 16, 9)))
        using (var knob = new SolidBrush(Color.FromArgb(17, 35, 20)))
        using (var frame = new Pen(Color.FromArgb(68, 122, 76), 2.6f))
        using (var highlight = new Pen(Color.FromArgb(174, 255, 158), 4.0f))
        using (var monitor = new Pen(Color.FromArgb(99, 174, 100), 2.6f))
        {
            graphics.Clear(Color.Transparent);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.ScaleTransform(size / 64f, size / 64f);
            var shell = Points(12, 3, 52, 3, 61, 12, 61, 52, 52, 61, 12, 61, 3, 52, 3, 12);
            var dial = Points(25, 14, 39, 14, 49, 24, 49, 38, 39, 48, 25, 48, 15, 38, 15, 24);
            frame.LineJoin = highlight.LineJoin = LineJoin.Miter;
            highlight.StartCap = highlight.EndCap = LineCap.Square;
            graphics.FillPolygon(tile, shell);
            graphics.DrawPolygon(frame, shell);
            graphics.FillPolygon(knob, dial);
            graphics.DrawPolygon(highlight, dial);
            graphics.DrawLine(highlight, 32, 31, 39, 23);
            if (size >= 24) graphics.DrawLine(monitor, 25, 54, 39, 54);
        }
        return bitmap;
    }

    static byte[] Encode(Bitmap bitmap, bool png)
    {
        using (var output = new MemoryStream())
        {
            if (png) bitmap.Save(output, ImageFormat.Png);
            else using (var writer = new BinaryWriter(output))
            {
                int size = bitmap.Width;
                int andStride = (size + 31) / 32 * 4;
                writer.Write(40); writer.Write(size); writer.Write(size * 2);
                writer.Write((ushort)1); writer.Write((ushort)32); writer.Write(0); writer.Write(size * size * 4);
                for (int i = 0; i < 4; i++) writer.Write(0);
                var andMask = new byte[size * andStride];
                for (int y = size - 1; y >= 0; y--)
                for (int x = 0; x < size; x++)
                {
                    var c = bitmap.GetPixel(x, y);
                    writer.Write(c.B); writer.Write(c.G); writer.Write(c.R); writer.Write(c.A);
                    if (c.A == 0) andMask[(size - 1 - y) * andStride + x / 8] |= (byte)(0x80 >> (x % 8));
                }
                writer.Write(andMask);
            }
            return output.ToArray();
        }
    }

    public static void Build(string iconPath, string previewPath)
    {
        int[] sizes = { 16, 24, 32, 48, 64, 128, 256 };
        var frames = new byte[sizes.Length][];
        for (int i = 0; i < sizes.Length; i++)
        using (var bitmap = Draw(sizes[i]))
        {
            frames[i] = Encode(bitmap, sizes[i] >= 128);
            if (sizes[i] == 256 && previewPath != null) File.WriteAllBytes(previewPath, frames[i]);
        }
        using (var writer = new BinaryWriter(File.Create(iconPath)))
        {
            writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)sizes.Length);
            var offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                writer.Write((byte)(sizes[i] & 255)); writer.Write((byte)(sizes[i] & 255));
                writer.Write((byte)0); writer.Write((byte)0); writer.Write((ushort)1); writer.Write((ushort)32);
                writer.Write(frames[i].Length); writer.Write(offset); offset += frames[i].Length;
            }
            foreach (var frame in frames) writer.Write(frame);
        }
    }
}
'@
$root = Split-Path $PSScriptRoot -Parent
$assets = Join-Path $root 'src\KeyboardKnob.Desktop\Assets'
$artifacts = Join-Path $root 'artifacts'
$null = New-Item -ItemType Directory -Force -Path $assets, $artifacts
[KeyboardKnobIconBuilder]::Build((Join-Path $assets 'AppIcon.ico'), (Join-Path $artifacts 'keyboard-knob-icon.png'))
