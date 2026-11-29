using System;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Media.Imaging;

namespace YTMusicWP.Converters
{
    /// <summary>
    /// Decodes small circular avatar URLs at a capped pixel width BEFORE assigning UriSource
    /// to avoid 4-5MB full-resolution image allocations on 512MB RAM WP8.1 devices.
    /// </summary>
    public sealed class SmallAvatarConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language)
        {
            string url = value as string;
            if (string.IsNullOrEmpty(url)) return null;
            if (url.StartsWith("//")) url = "https:" + url;

            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri)) return null;

            int decodePx = 72;
            string paramStr = parameter as string;
            int parsed;
            if (!string.IsNullOrEmpty(paramStr) && int.TryParse(paramStr, out parsed) && parsed > 0)
            {
                decodePx = parsed;
            }

            var bmp = new BitmapImage();
            bmp.DecodePixelWidth = decodePx;
            bmp.UriSource = uri;
            return bmp;
        }

        public object ConvertBack(object value, Type targetType, object parameter, string language)
        {
            throw new NotImplementedException();
        }
    }
}
