using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
namespace FlightDeck
{
    internal static class GenerateArtwork
    {
        public static void Main(string[] args)
        {
            string directory=args[0]; Directory.CreateDirectory(directory);
            File.WriteAllBytes(Path.Combine(directory,"FlightDeck.ico"),IconArtwork.Encode(null,Color.Teal));
            using (var logo=IconArtwork.Render(256,null,Color.Teal)) logo.Save(Path.Combine(directory,"FlightDeck.png"),ImageFormat.Png);
            string[] labels={"OFF","ON","MIXED","ATTENTION","UNKNOWN","10 DEVICES"};
            string[] counts={"0","4","2","3","?","10"};
            Color[] colors={Color.FromArgb(77,91,111),Color.FromArgb(0,114,93),Color.FromArgb(151,94,0),Color.FromArgb(181,48,61),Color.FromArgb(181,48,61),Color.FromArgb(0,114,93)};
            using(var sheet=new Bitmap(720,230))
            using(var g=Graphics.FromImage(sheet))
            using(var font=new Font("Segoe UI",9)) {
                g.Clear(Color.FromArgb(241,245,249));
                for(int i=0;i<counts.Length;i++) {
                    int x=i*120+12; g.DrawString(labels[i],font,Brushes.Black,x,10);
                    using(var large=IconArtwork.Render(64,counts[i],colors[i])) g.DrawImageUnscaled(large,x,36);
                    using(var small=IconArtwork.Render(16,counts[i],colors[i])) g.DrawImageUnscaled(small,x,116);
                    g.FillRectangle(Brushes.Black,x-4,150,90,50);
                    using(var small=IconArtwork.Render(16,counts[i],colors[i])) g.DrawImageUnscaled(small,x,167);
                    using(var medium=IconArtwork.Render(32,counts[i],colors[i])) g.DrawImageUnscaled(medium,x+34,158);
                }
                sheet.Save(Path.Combine(directory,"tray-preview.png"),ImageFormat.Png);
            }
        }
    }
}
