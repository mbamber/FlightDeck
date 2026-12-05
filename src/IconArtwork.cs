using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
namespace FlightDeck
{
    // Shared original artwork for the tray and build-time icon generator.
    internal static class IconArtwork
    {
        internal static Bitmap Render(int size, string count, Color accent)
        {
            var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bitmap)) {
                g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(Color.Transparent);
                g.ScaleTransform(size / 32f, size / 32f);
                using (var tile = Rounded(1, 1, 30, 30, 6))
                using (var fill = new SolidBrush(Color.FromArgb(18,31,48)))
                using (var outline = new Pen(Color.FromArgb(158,180,201), 1)) {
                    g.FillPath(fill, tile); g.DrawPath(outline, tile);
                }
                bool brand = count == null;
                var saved = g.Save();
                g.TranslateTransform(brand ? 7 : 2, brand ? 4 : 5);
                g.ScaleTransform(brand ? 1.25f : .77f, brand ? 1.25f : .95f);
                var plane = new PointF[] { new PointF(7,0), new PointF(9,3), new PointF(9,8),
                    new PointF(14,12), new PointF(14,15), new PointF(9,12), new PointF(9,18),
                    new PointF(12,20), new PointF(12,22), new PointF(7,20), new PointF(2,22),
                    new PointF(2,20), new PointF(5,18), new PointF(5,12), new PointF(0,15),
                    new PointF(0,12), new PointF(5,8), new PointF(5,3) };
                using (var white = new SolidBrush(Color.FromArgb(235,245,255))) g.FillPolygon(white, plane);
                g.Restore(saved);
                if (!brand) {
                    using (var pill = Rounded(14,3,16,26,4))
                    using (var brush = new SolidBrush(accent)) g.FillPath(brush, pill);
                    using (var font = new Font("Segoe UI", count.Length == 1 ? 22 : count.Length == 2 ? 12 : 8, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap }) {
                        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                        g.DrawString(count, font, Brushes.White, new RectangleF(12,2,20,27), format);
                    }
                }
            }
            return bitmap;
        }
        private static GraphicsPath Rounded(float x,float y,float w,float h,float r)
        {
            var p = new GraphicsPath(); float d = r*2;
            p.AddArc(x,y,d,d,180,90); p.AddArc(x+w-d,y,d,d,270,90);
            p.AddArc(x+w-d,y+h-d,d,d,0,90); p.AddArc(x,y+h-d,d,d,90,90); p.CloseFigure(); return p;
        }
        internal static byte[] Encode(string count, Color accent)
        {
            int[] sizes = {16,20,24,32,40,48,64,256}; var frames = new List<byte[]>();
            foreach (int size in sizes)
                using (var bitmap = Render(size,count,accent))
                using (var png = new MemoryStream()) { bitmap.Save(png,ImageFormat.Png); frames.Add(png.ToArray()); }
            using (var output = new MemoryStream())
            using (var writer = new BinaryWriter(output)) {
                writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)sizes.Length);
                int offset = 6+16*sizes.Length;
                for (int i=0;i<sizes.Length;i++) {
                    writer.Write((byte)(sizes[i]==256 ? 0 : sizes[i])); writer.Write((byte)(sizes[i]==256 ? 0 : sizes[i]));
                    writer.Write((byte)0); writer.Write((byte)0); writer.Write((ushort)1); writer.Write((ushort)32);
                    writer.Write(frames[i].Length); writer.Write(offset); offset += frames[i].Length;
                }
                foreach (var frame in frames) writer.Write(frame);
                return output.ToArray();
            }
        }
        internal static Icon Create(string count, Color accent)
        {
            using (var stream = new MemoryStream(Encode(count,accent)))
            using (var icon = new Icon(stream,System.Windows.Forms.SystemInformation.SmallIconSize))
                return (Icon)icon.Clone();
        }
    }
}
