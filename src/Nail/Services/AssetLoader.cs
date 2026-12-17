using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media.Imaging;

namespace Nail.Services
{
    internal static class AssetLoader
    {
        public static BitmapSource LoadIconBitmap(string relativePath)
        {
            using Stream stream = OpenResource(relativePath);
            var decoder = new IconBitmapDecoder(
                stream,
                BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.OnLoad);
            BitmapFrame frame = decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
            frame.Freeze();
            return frame;
        }

        public static BitmapImage LoadBitmapImage(string relativePath)
        {
            using Stream stream = OpenResource(relativePath);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }

        public static System.Drawing.Icon LoadIcon(string relativePath, System.Drawing.Size? size = null)
        {
            using Stream stream = OpenResource(relativePath);
            return size.HasValue ? new System.Drawing.Icon(stream, size.Value) : new System.Drawing.Icon(stream);
        }

        public static System.Drawing.Bitmap LoadDrawingBitmap(string relativePath)
        {
            using Stream stream = OpenResource(relativePath);
            using (var loaded = new System.Drawing.Bitmap(stream))
            {
                return new System.Drawing.Bitmap(loaded);
            }
        }

        public static System.Windows.Input.Cursor LoadCursor(string relativePath)
        {
            using Stream stream = OpenResource(relativePath);
            return new System.Windows.Input.Cursor(stream);
        }

        private static Stream OpenResource(string relativePath)
        {
            try
            {
                var info = Application.GetResourceStream(new Uri(relativePath, UriKind.Relative));
                if (info?.Stream != null)
                {
                    return info.Stream;
                }
            }
            catch
            {
                // Fall through to the absolute pack URI form.
            }

            try
            {
                var uri = new Uri("pack://application:,,,/" + relativePath, UriKind.Absolute);
                var info = Application.GetResourceStream(uri);
                if (info?.Stream != null)
                {
                    return info.Stream;
                }
            }
            catch
            {
                // Fall through to the not-found error.
            }

            throw new FileNotFoundException("找不到内嵌资源：" + relativePath);
        }
    }
}
