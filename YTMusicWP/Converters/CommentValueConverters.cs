using System;
using Windows.UI;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Data;
using Windows.UI.Xaml.Media;

namespace YTMusicWP.Converters
{
    public sealed class BoolToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language)
        {
            bool flag = value is bool && (bool)value;
            string param = parameter as string;
            if (string.Equals(param, "Invert", StringComparison.OrdinalIgnoreCase))
            {
                flag = !flag;
            }
            return flag ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, string language)
        {
            bool vis = value is Visibility && (Visibility)value == Visibility.Visible;
            string param = parameter as string;
            if (string.Equals(param, "Invert", StringComparison.OrdinalIgnoreCase))
            {
                return !vis;
            }
            return vis;
        }
    }

    public sealed class StringNotEmptyToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language)
        {
            string text = value as string;
            bool visible = !string.IsNullOrEmpty(text);
            string param = parameter as string;
            if (string.Equals(param, "Invert", StringComparison.OrdinalIgnoreCase))
            {
                visible = !visible;
            }
            return visible ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, string language)
        {
            throw new NotImplementedException();
        }
    }

    public sealed class CommentMaxLinesConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language)
        {
            bool expanded = value is bool && (bool)value;
            return expanded ? 0 : 4;
        }

        public object ConvertBack(object value, Type targetType, object parameter, string language)
        {
            throw new NotImplementedException();
        }
    }

    public sealed class CommentReactionBrushConverter : IValueConverter
    {
        private static readonly SolidColorBrush LikeActiveBrush = new SolidColorBrush(Color.FromArgb(255, 0x1D, 0xB9, 0x54));
        private static readonly SolidColorBrush DislikeActiveBrush = new SolidColorBrush(Color.FromArgb(255, 0xFF, 0x5B, 0x5B));
        private static readonly SolidColorBrush InactiveBrush = new SolidColorBrush(Color.FromArgb(255, 0xB3, 0xB3, 0xB3));

        public object Convert(object value, Type targetType, object parameter, string language)
        {
            bool active = value is bool && (bool)value;
            if (!active) return InactiveBrush;
            string param = parameter as string;
            if (string.Equals(param, "Dislike", StringComparison.OrdinalIgnoreCase))
            {
                return DislikeActiveBrush;
            }
            return LikeActiveBrush;
        }

        public object ConvertBack(object value, Type targetType, object parameter, string language)
        {
            throw new NotImplementedException();
        }
    }

    public sealed class CreatorPillBrushConverter : IValueConverter
    {
        private static readonly SolidColorBrush CreatorBg = new SolidColorBrush(Color.FromArgb(255, 0xD8, 0xD8, 0xD8));
        private static readonly SolidColorBrush CreatorFg = new SolidColorBrush(Color.FromArgb(255, 0x12, 0x12, 0x12));
        private static readonly SolidColorBrush NormalBg = new SolidColorBrush(Colors.Transparent);
        private static readonly SolidColorBrush NormalFg = new SolidColorBrush(Color.FromArgb(255, 0xCC, 0xCC, 0xCC));

        public object Convert(object value, Type targetType, object parameter, string language)
        {
            bool isCreator = value is bool && (bool)value;
            string param = parameter as string;
            if (string.Equals(param, "Foreground", StringComparison.OrdinalIgnoreCase))
            {
                return isCreator ? CreatorFg : NormalFg;
            }
            return isCreator ? CreatorBg : NormalBg;
        }

        public object ConvertBack(object value, Type targetType, object parameter, string language)
        {
            throw new NotImplementedException();
        }
    }

    public sealed class BoolToChevronConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language)
        {
            bool open = value is bool && (bool)value;
            return open ? "\u25B2" : "\u25BC";
        }

        public object ConvertBack(object value, Type targetType, object parameter, string language)
        {
            throw new NotImplementedException();
        }
    }
}
