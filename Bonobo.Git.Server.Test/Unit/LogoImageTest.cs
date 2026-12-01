using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using Bonobo.Git.Server.Helpers;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Bonobo.Git.Server.Test.Unit
{
    [TestClass]
    public class LogoImageTest
    {
        private static MemoryStream Image(int width, int height, ImageFormat format)
        {
            using (var bitmap = new Bitmap(width, height))
            {
                using (var g = Graphics.FromImage(bitmap))
                {
                    g.Clear(Color.SteelBlue);
                }
                var stream = new MemoryStream();
                bitmap.Save(stream, format);
                stream.Position = 0;
                return stream;
            }
        }

        private static Size Decode(byte[] png)
        {
            using (var image = System.Drawing.Image.FromStream(new MemoryStream(png)))
            {
                Assert.AreEqual(ImageFormat.Png.Guid, image.RawFormat.Guid, "stored as PNG");
                return image.Size;
            }
        }

        [TestMethod]
        public void SupportedFormatsAreConvertedToPng()
        {
            foreach (var format in new[] { ImageFormat.Png, ImageFormat.Jpeg, ImageFormat.Gif, ImageFormat.Bmp, ImageFormat.Tiff })
            {
                byte[] png;
                Assert.AreEqual(LogoImage.Check.Ok, LogoImage.Convert(Image(50, 40, format), out png), format.ToString());
                Assert.AreEqual(new Size(50, 40), Decode(png), "small images are not enlarged");
            }
        }

        [TestMethod]
        public void IconsAreAccepted()
        {
            var stream = new MemoryStream();
            using (var bitmap = new Bitmap(32, 32))
            using (var icon = Icon.FromHandle(bitmap.GetHicon()))
            {
                icon.Save(stream);
            }
            stream.Position = 0;
            byte[] png;
            Assert.AreEqual(LogoImage.Check.Ok, LogoImage.Convert(stream, out png));
        }

        [TestMethod]
        public void LargeImagesAreScaledToFitKeepingTheirShape()
        {
            byte[] png;
            Assert.AreEqual(LogoImage.Check.Ok, LogoImage.Convert(Image(800, 400, ImageFormat.Png), out png));
            Assert.AreEqual(new Size(192, 96), Decode(png));
            Assert.AreEqual(LogoImage.Check.Ok, LogoImage.Convert(Image(300, 900, ImageFormat.Jpeg), out png));
            Assert.AreEqual(new Size(64, 192), Decode(png));
        }

        [TestMethod]
        public void FilesOverOneMebibyteAreRejected()
        {
            var big = new MemoryStream(new byte[LogoImage.MaxFileBytes + 1]);
            byte[] png;
            Assert.AreEqual(LogoImage.Check.TooLarge, LogoImage.Convert(big, out png));
            Assert.IsNull(png);
        }

        [TestMethod]
        public void NonImagesAreRejectedWhateverTheirName()
        {
            var svg = new MemoryStream(Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>"));
            byte[] png;
            Assert.AreEqual(LogoImage.Check.NotASupportedImage, LogoImage.Convert(svg, out png));
            Assert.AreEqual(LogoImage.Check.NotASupportedImage, LogoImage.Convert(new MemoryStream(new byte[0]), out png));
            Assert.AreEqual(LogoImage.Check.NotASupportedImage, LogoImage.Convert(new MemoryStream(Encoding.ASCII.GetBytes("RIFF....WEBPVP8 ")), out png));
        }

        [TestMethod]
        public void ValidateLeavesTheStreamWhereItWas()
        {
            var stream = Image(10, 10, ImageFormat.Png);
            Assert.AreEqual(LogoImage.Check.Ok, LogoImage.Validate(stream));
            Assert.AreEqual(0, stream.Position);
        }
    }
}
