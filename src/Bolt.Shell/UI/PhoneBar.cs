using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Bolt.Shell.UI;

/// <summary>As long as a phone sees and controls this PC, a small bar at the bottom of the screen says so, with a button that ends it at once.</summary>
public sealed class PhoneBar : Window
{
    public PhoneBar(string phone, Action stop)
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false; ShowActivated = false; Topmost = true; SizeToContent = SizeToContent.WidthAndHeight; Title = "Bolt: phone control";
        var shape = new FrameworkElementFactory(typeof(Border));
        shape.SetValue(Border.BackgroundProperty, Brushes.White); shape.SetValue(Border.CornerRadiusProperty, new CornerRadius(17)); shape.SetValue(Border.PaddingProperty, new Thickness(18, 7, 18, 8));
        shape.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var end = new Button { Content = "Stop", Foreground = Brushes.Black, FontSize = 14, FontWeight = FontWeights.SemiBold, Focusable = false, Cursor = System.Windows.Input.Cursors.Hand, Template = new ControlTemplate(typeof(Button)) { VisualTree = shape } };
        end.Click += (_, _) => stop();
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new System.Windows.Shapes.Ellipse { Width = 9, Height = 9, Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x3A)), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new TextBlock { Text = $"{phone} sees and controls this PC", Foreground = Brushes.White, FontSize = 14, Margin = new Thickness(10, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(end);
        Content = new Border { Background = Brushes.Black, BorderBrush = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(24), Padding = new Thickness(18, 7, 8, 7), Child = row };
        SizeChanged += (_, _) => { var a = SystemParameters.WorkArea; Left = a.Left + (a.Width - ActualWidth) / 2; Top = a.Bottom - ActualHeight - 14; };
        SourceInitialized += (_, _) => { var h = new WindowInteropHelper(this).Handle; SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x08000000 | 0x80); };      // never takes the focus, not in Alt+Tab
    }

    [DllImport("user32")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32")] static extern int SetWindowLong(IntPtr h, int i, int v);
}
