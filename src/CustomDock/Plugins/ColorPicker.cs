using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using CustomDock.Core;
using CustomDock.Native;

namespace CustomDock.Plugins;

/// <summary>
/// Picks the color of one pixel: a see-through layer over every screen with a swatch beside the pointer.
/// Click to pick, Esc or right-click to cancel. Only that one pixel is read.
/// </summary>
public static class ColorPicker
{
    [DllImport("gdi32.dll")]
    private static extern uint GetPixel(IntPtr hdc, int x, int y);

    private static Task<string?>? s_open;

    public static Task<string?> PickAsync() => s_open ??= Run();

    private static async Task<string?> Run()
    {
        try
        {
            var done = new TaskCompletionSource<string?>();
            var swatch = new Border
            {
                Width = 120, Height = 34, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(2),
                BorderBrush = Brushes.White, IsHitTestVisible = false,
            };
            var label = new TextBlock
            {
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                FontFamily = new FontFamily("Consolas"), FontSize = 14, FontWeight = FontWeights.SemiBold,
            };
            swatch.Child = label;
            var canvas = new Canvas { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), Cursor = Cursors.Cross };
            canvas.Children.Add(swatch);
            var hint = new TextBlock
            {
                Text = L.T("Click to pick a color. Esc cancels."), Foreground = Brushes.White, FontSize = 13,
                Padding = new Thickness(12, 6, 12, 6), Background = new SolidColorBrush(Color.FromArgb(200, 20, 20, 20)), IsHitTestVisible = false,
            };
            canvas.Children.Add(hint);

            var window = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
                ShowInTaskbar = false, Topmost = true, ResizeMode = ResizeMode.NoResize, Content = canvas,
                Left = SystemParameters.VirtualScreenLeft, Top = SystemParameters.VirtualScreenTop,
                Width = SystemParameters.VirtualScreenWidth, Height = SystemParameters.VirtualScreenHeight,
                Title = "DockHub color picker",
            };
            Canvas.SetLeft(hint, SystemParameters.PrimaryScreenWidth / 2 - SystemParameters.VirtualScreenLeft - 120);
            Canvas.SetTop(hint, 24 - SystemParameters.VirtualScreenTop);

            string current = Read();
            void Update()
            {
                current = Read();
                var color = (Color)ColorConverter.ConvertFromString(current);
                swatch.Background = new SolidColorBrush(color);
                label.Text = current;
                label.Foreground = color.R * 0.3 + color.G * 0.59 + color.B * 0.11 > 140 ? Brushes.Black : Brushes.White;
                var at = Mouse.GetPosition(canvas);
                Canvas.SetLeft(swatch, at.X + 18);
                Canvas.SetTop(swatch, at.Y + 18);
            }
            void Finish(string? result)
            {
                if (done.Task.IsCompleted) return;
                done.TrySetResult(result);
                window.Close();
            }

            canvas.MouseMove += (_, _) => Update();
            canvas.MouseLeftButtonDown += (_, e) => { e.Handled = true; window.Hide(); Finish(Read()); };
            canvas.MouseRightButtonDown += (_, _) => Finish(null);
            window.KeyDown += (_, e) => { if (e.Key == Key.Escape) Finish(null); };
            window.Deactivated += (_, _) => Finish(null);
            window.Closed += (_, _) => done.TrySetResult(null);
            window.Show();
            window.Activate();
            Update();
            return await done.Task;
        }
        catch (Exception ex)
        {
            Log.Warn($"Color picker failed: {ex.Message}");
            return null;
        }
        finally
        {
            s_open = null;
        }
    }

    /// <summary>The color under the pointer as #RRGGBB.</summary>
    private static string Read()
    {
        NativeMethods.GetCursorPos(out var point);
        var hdc = NativeMethods.GetDC(IntPtr.Zero);
        try
        {
            uint bgr = hdc == IntPtr.Zero ? 0 : GetPixel(hdc, point.X, point.Y);
            if (bgr == 0xFFFFFFFF) bgr = 0;
            return $"#{bgr & 0xFF:X2}{(bgr >> 8) & 0xFF:X2}{(bgr >> 16) & 0xFF:X2}";
        }
        finally
        {
            if (hdc != IntPtr.Zero) NativeMethods.ReleaseDC(IntPtr.Zero, hdc);
        }
    }
}
