using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VpnClient.App;

/// <summary>Иконка окна: логотип из ресурсов приложения, растеризованный один раз при старте.</summary>
internal static class AppIcon
{
    public static ImageSource Create()
    {
        var shield = (Geometry)Application.Current.FindResource("LogoShield");
        var glyph = (Geometry)Application.Current.FindResource("LogoPower");
        var brush = (Brush)Application.Current.FindResource("LogoBrush");

        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            const double size = 256;
            drawing.PushTransform(new ScaleTransform(size / 24, size / 24));
            drawing.DrawGeometry(brush, null, shield);
            drawing.DrawGeometry(
                null,
                new Pen(Brushes.White, 2.1)
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round,
                    LineJoin = PenLineJoin.Round,
                },
                glyph);
        }

        var bitmap = new RenderTargetBitmap(256, 256, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }
}
