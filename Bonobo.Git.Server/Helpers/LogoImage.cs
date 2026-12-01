using System;
using System.ComponentModel.DataAnnotations;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Web;
using Bonobo.Git.Server.App_GlobalResources;

namespace Bonobo.Git.Server.Helpers
{
    /// <summary>
    /// The rules for group icons and repository logos, based on GitLab's avatar rules: at most
    /// 1 MiB; PNG, JPG, GIF, BMP, TIFF or ICO, checked by decoding the image rather than by its
    /// file name; scaled down to fit within 192×192 (never enlarged) and stored as PNG.
    /// </summary>
    public static class LogoImage
    {
        public const int MaxFileBytes = 1024 * 1024;
        public const int MaxPixels = 192;
        public const string AcceptedFileTypes = ".png,.jpg,.jpeg,.gif,.bmp,.tif,.tiff,.ico";

        private static readonly Guid[] AcceptedFormats =
        {
            ImageFormat.Png.Guid, ImageFormat.Jpeg.Guid, ImageFormat.Gif.Guid, ImageFormat.Bmp.Guid,
            ImageFormat.MemoryBmp.Guid, ImageFormat.Tiff.Guid, ImageFormat.Icon.Guid,
        };

        public enum Check
        {
            Ok,
            TooLarge,
            NotASupportedImage,
        }

        /// <summary>Checks an uploaded file.  The stream's position is restored afterwards.</summary>
        public static Check Validate(Stream input)
        {
            byte[] png;
            return Convert(input, out png);
        }

        /// <summary>Converts an uploaded file to the stored PNG, or returns why it can't.</summary>
        public static Check Convert(Stream input, out byte[] png)
        {
            png = null;
            if (input == null)
            {
                return Check.NotASupportedImage;
            }

            var start = input.CanSeek ? input.Position : 0;
            byte[] bytes;
            using (var buffer = new MemoryStream())
            {
                var chunk = new byte[81920];
                int read;
                while ((read = input.Read(chunk, 0, chunk.Length)) > 0)
                {
                    buffer.Write(chunk, 0, read);
                    if (buffer.Length > MaxFileBytes)
                    {
                        break;
                    }
                }
                bytes = buffer.ToArray();
            }
            if (input.CanSeek)
            {
                input.Position = start;
            }
            if (bytes.Length > MaxFileBytes)
            {
                return Check.TooLarge;
            }
            if (bytes.Length == 0)
            {
                return Check.NotASupportedImage;
            }

            try
            {
                using (var source = new MemoryStream(bytes))
                using (var image = Image.FromStream(source, true, true))
                {
                    if (!AcceptedFormats.Contains(image.RawFormat.Guid) || image.Width < 1 || image.Height < 1)
                    {
                        return Check.NotASupportedImage;
                    }
                    png = ToPng(image);
                    return Check.Ok;
                }
            }
            catch (ArgumentException)
            {
                // GDI+ couldn't decode it (e.g. SVG, WebP or a renamed text file).
                return Check.NotASupportedImage;
            }
            catch (OutOfMemoryException)
            {
                // GDI+ reports some invalid images this way.
                return Check.NotASupportedImage;
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                return Check.NotASupportedImage;
            }
        }

        private static byte[] ToPng(Image image)
        {
            double scale = Math.Min(1.0, Math.Min((double)MaxPixels / image.Width, (double)MaxPixels / image.Height));
            int width = Math.Max(1, (int)Math.Round(image.Width * scale));
            int height = Math.Max(1, (int)Math.Round(image.Height * scale));

            using (var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb))
            {
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    graphics.CompositingQuality = CompositingQuality.HighQuality;
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    graphics.SmoothingMode = SmoothingMode.HighQuality;
                    using (var attributes = new ImageAttributes())
                    {
                        // Avoids a faint border from sampling outside the image.
                        attributes.SetWrapMode(WrapMode.TileFlipXY);
                        graphics.DrawImage(image, new Rectangle(0, 0, width, height), 0, 0, image.Width, image.Height, GraphicsUnit.Pixel, attributes);
                    }
                }
                using (var output = new MemoryStream())
                {
                    bitmap.Save(output, ImageFormat.Png);
                    return output.ToArray();
                }
            }
        }

        public static string Message(Check check)
        {
            switch (check)
            {
                case Check.TooLarge:
                    return Resources.Logo_TooLarge;
                case Check.NotASupportedImage:
                    return Resources.Logo_NotASupportedImage;
                default:
                    return null;
            }
        }
    }

    /// <summary>Validates an uploaded group icon or repository logo with <see cref="LogoImage"/>.</summary>
    [AttributeUsage(AttributeTargets.Property)]
    public sealed class ValidLogoAttribute : ValidationAttribute
    {
        protected override ValidationResult IsValid(object value, ValidationContext validationContext)
        {
            var file = value as HttpPostedFileBase;
            if (file == null || file.ContentLength == 0)
            {
                return ValidationResult.Success;
            }
            var check = LogoImage.Validate(file.InputStream);
            return check == LogoImage.Check.Ok ? ValidationResult.Success : new ValidationResult(LogoImage.Message(check));
        }
    }
}
