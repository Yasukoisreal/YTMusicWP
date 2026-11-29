using System;
using Windows.UI;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Media;

namespace YTMusicWP.Converters
{
    public class IsPlayingToColorConverter : IValueConverter
    {
        private static readonly SolidColorBrush _playingBrush = new SolidColorBrush(Color.FromArgb(255, 29, 185, 84));
        private static readonly SolidColorBrush _normalBrush = new SolidColorBrush(Colors.White);

        public object Convert(object value, Type targetType, object parameter, string language)
        {
            bool isPlaying = value is bool && (bool)value;
            return isPlaying ? _playingBrush : _normalBrush;
        }

        public object ConvertBack(object value, Type targetType, object parameter, string language)
        {
            throw new NotImplementedException();
        }
    }
}
