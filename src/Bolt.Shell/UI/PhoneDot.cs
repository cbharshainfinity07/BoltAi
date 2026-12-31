using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Bolt.Shell.UI;

/// <summary>
/// While a phone sees and controls this PC, the notch carries a red dot. When the notch has made room for a window, this one takes over:
/// a red dot at the left edge of the screen. Point at it, and it opens to say who it is, with a button that ends it at once.
/// </summary>
public sealed class PhoneDot : Window
{
    readonly StackPanel _more;

    public PhoneDot(string phone, Action stop)
    {
        WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Brushes.Transparent; ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false; ShowActivated = false; Topmost = true; SizeToContent = SizeToContent.WidthAndHeight; Title = "Bolt: phone control";
        var shape = new FrameworkElementFactory(typeof(Border));
        shape.SetValue(Border.BackgroundProperty, Brushes.White); shape.SetValue(Border.CornerRadiusProperty, new CornerRadius(14)); shape.SetValue(Border.PaddingProperty, new Thickness(14, 4, 14, 5));
        shape.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        var end = new Button { Content = "Stop", Foreground = Brushes.Black, FontSize = 13, FontWeight = FontWeights.SemiBold, Focusable = false, VerticalAlignment = VerticalAlignment.Center, Cursor = System.Windows.Input.Cursors.Hand, Template = new ControlTemplate(typeof(Button)) { VisualTree = shape } };
        end.Click += (_, _) => stop();
        _more = new StackPanel { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed };
        _more.Children.Add(new TextBlock { Text = $"{phone} controls this PC", Foreground = Brushes.White, FontSize = 13, Margin = new Thickness(10, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center });
        _more.Children.Add(end);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x3A)), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(_more);
        Content = new Border { Background = Brushes.Black, BorderBrush = new SolidColorBrush(Color.FromArgb(60, 255, 255, 255)), BorderThickness = new Thickness(0, 1, 1, 1), CornerRadius = new CornerRadius(0, 12, 12, 0), Padding = new Thickness(5, 0, 6, 0), Height = 40, HorizontalAlignment = HorizontalAlignment.Left, Child = row };
        MouseEnter += (_, _) => Open(true);
        MouseLeave += (_, _) => Open(false);
        SizeChanged += (_, _) => { var a = SystemParameters.WorkArea; Left = a.Left; Top = a.Top + (a.Height - ActualHeight) / 2; };
        SourceInitialized += (_, _) => { var h = new WindowInteropHelper(this).Handle; SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x08000000 | 0x80); };      // never takes the focus, not in Alt+Tab
    }

    public void Open(bool open) => _more.Visibility = open ? Visibility.Visible : Visibility.Collapsed;

    [DllImport("user32")] static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32")] static extern int SetWindowLong(IntPtr h, int i, int v);
}
