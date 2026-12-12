using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using CustomDock.Controls;

namespace CustomDock.Notch;

/// <summary>
/// A short burst of confetti inside the notch for a celebration (the weekly focus goal, a streak). Only with full
/// motion; with reduced motion the notice alone says it.
/// </summary>
public sealed partial class MediaNotchWindow
{
    private static readonly Color[] ConfettiColors =
    {
        Color.FromRgb(0xFF, 0x45, 0x3A), Color.FromRgb(0xFF, 0x9F, 0x0A), Color.FromRgb(0xFF, 0xD6, 0x0A),
        Color.FromRgb(0x30, 0xD1, 0x58), Color.FromRgb(0x0A, 0x84, 0xFF), Color.FromRgb(0xBF, 0x5A, 0xF2),
    };

    private readonly Canvas _confetti = new() { Width = WindowWidth, Height = WindowHeight, IsHitTestVisible = false };
    private readonly Random _confettiRandom = new();

    private void BurstConfetti()
    {
        if (Motion.IsReduced) return;
        _confetti.Children.Clear();
        double center = WindowWidth / 2, half = CompactSize.W / 2 - 16;
        for (int i = 0; i < 42; i++)
        {
            double r() => _confettiRandom.NextDouble();
            var piece = new Rectangle
            {
                Width = 3 + 3 * r(), Height = 6 + 4 * r(), RadiusX = 1, RadiusY = 1,
                Fill = new SolidColorBrush(ConfettiColors[i % ConfettiColors.Length]),
                RenderTransformOrigin = new Point(0.5, 0.5),
            };
            var spin = new RotateTransform(360 * r());
            piece.RenderTransform = spin;
            double x = center - half + 2 * half * r();
            Canvas.SetLeft(piece, x);
            Canvas.SetTop(piece, -10);
            _confetti.Children.Add(piece);

            var begin = TimeSpan.FromMilliseconds(350 * r());
            var length = TimeSpan.FromMilliseconds(1300 + 900 * r());
            var fall = new DoubleAnimation(-10, CompactSize.H + 6 + 10 * r(), length) { BeginTime = begin, EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } };
            var drift = new DoubleAnimation(x, x + (r() - 0.5) * 70, length) { BeginTime = begin, EasingFunction = new SineEase() };
            var turn = new DoubleAnimation(spin.Angle, spin.Angle + (r() < 0.5 ? -1 : 1) * (300 + 400 * r()), length) { BeginTime = begin };
            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(400)) { BeginTime = begin + length - TimeSpan.FromMilliseconds(400) };
            piece.BeginAnimation(Canvas.TopProperty, fall);
            piece.BeginAnimation(Canvas.LeftProperty, drift);
            spin.BeginAnimation(RotateTransform.AngleProperty, turn);
            piece.BeginAnimation(OpacityProperty, fade);
        }
        var cleanup = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        cleanup.Tick += (_, _) =>
        {
            cleanup.Stop();
            _confetti.Children.Clear();
        };
        cleanup.Start();
    }
}
