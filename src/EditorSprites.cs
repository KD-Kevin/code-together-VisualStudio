using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CodeTogether.VisualStudio
{
    internal enum EditorSprite { Pencil, Highlighter, Eraser, PingFlag, LiveCursor }

    internal static class EditorSprites
    {
        private const int Size = 32;
        private const int SourceSize = 128;
        private const int Stride = Size * 4;
        private static readonly Point[] Hotspots = { new Point(16, 21), new Point(16, 18), new Point(16, 45), new Point(34, 108), new Point(19, 14) };
        private static readonly byte[][] Masks = new byte[Hotspots.Length][];
        private static readonly Dictionary<(EditorSprite Kind, string Color), BitmapSource> Tinted =
            new Dictionary<(EditorSprite, string), BitmapSource>();

        internal static bool Draw(DrawingContext drawing, EditorSprite kind, string color, Point anchor, double size)
        {
            BitmapSource image = GetImage(kind, color);
            if (image == null) return false;
            Point hotspot = Hotspots[(int)kind];
            drawing.DrawImage(image, new Rect(anchor.X - hotspot.X * size / SourceSize, anchor.Y - hotspot.Y * size / SourceSize, size, size));
            return true;
        }

        internal static Cursor CreateCursor(EditorSprite kind, string color)
        {
            BitmapSource image = GetImage(kind, color);
            if (image == null) return null;
            byte[] pixels = new byte[Size * Stride];
            image.CopyPixels(pixels, Stride, 0);
            Point hotspot = Hotspots[(int)kind];
            const int bitmapHeader = 40, directoryLength = 22, maskStride = 4;
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write((ushort)0);
            writer.Write((ushort)2); // Windows cursor directory.
            writer.Write((ushort)1);
            writer.Write((byte)Size);
            writer.Write((byte)Size);
            writer.Write((ushort)0);
            writer.Write((ushort)Math.Round(hotspot.X * Size / SourceSize));
            writer.Write((ushort)Math.Round(hotspot.Y * Size / SourceSize));
            writer.Write(bitmapHeader + pixels.Length + Size * maskStride);
            writer.Write(directoryLength);
            writer.Write(bitmapHeader);
            writer.Write(Size);
            writer.Write(Size * 2); // XOR bitmap rows followed by the AND mask.
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            for (int i = 0; i < 6; i++) writer.Write(0);
            for (int y = Size - 1; y >= 0; y--) writer.Write(pixels, y * Stride, Stride);
            for (int y = Size - 1; y >= 0; y--)
            {
                for (int block = 0; block < maskStride; block++)
                {
                    int mask = 0;
                    for (int x = 0; x < 8; x++)
                        if (pixels[y * Stride + (block * 8 + x) * 4 + 3] == 0) mask |= 0x80 >> x;
                    writer.Write((byte)mask);
                }
            }
            stream.Position = 0;
            return new Cursor(stream, scaleWithDpi: true);
        }

        private static BitmapSource GetImage(EditorSprite kind, string color)
        {
            if (!EditorPalette.IsColor(color)) color = EditorPalette.DefaultColor;
            if (Tinted.TryGetValue((kind, color), out BitmapSource cached)) return cached;
            byte[] original = Masks[(int)kind] ?? (Masks[(int)kind] = ReadSprite(kind));
            if (original == null) return null;
            int rgb = int.Parse(color.Substring(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
            int r = rgb >> 16, g = (rgb >> 8) & 255, b = rgb & 255;
            var tinted = new byte[original.Length];
            for (int i = 0; i < tinted.Length; i += 4)
            {
                tinted[i] = (byte)(original[i] * b / 255);
                tinted[i + 1] = (byte)(original[i + 1] * g / 255);
                tinted[i + 2] = (byte)(original[i + 2] * r / 255);
                tinted[i + 3] = original[i + 3];
            }
            BitmapSource image = BitmapSource.Create(Size, Size, 96, 96, PixelFormats.Bgra32, null, tinted, Stride);
            image.Freeze();
            if (Tinted.Count >= 192) Tinted.Clear();
            Tinted.Add((kind, color), image);
            return image;
        }

        private static byte[] ReadSprite(EditorSprite kind)
        {
            string directory = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            string file = Path.Combine(directory, "Sprites", "IDE", kind + ".png");
            if (!File.Exists(file)) return null;
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri(file);
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = Size;
            image.EndInit();
            var pixels = new byte[Size * Stride];
            new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, Stride, 0);
            return pixels;
        }
    }
}
