using System.Runtime.InteropServices.WindowsRuntime;
using CustomDock.Core;
using DockHub.Core.Diagnostics;
using DockHub.Core.Settings;
using DockHub.Platform;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace DockHub.Dock;

/// <summary>
/// 1.x's "Real refraction" for the shaped glass (off by default): about 30 times a second the dock copies the part of
/// the screen under its bar, frosts it, bends it at the edges (LiquidLens) and shows that in the bar's shape, over the
/// blur. Meanwhile the window keeps itself out of screen copies, or it would see itself. It stops while power is saved
/// and while the dock is hidden, and never starts where Windows can't leave the window out.
/// </summary>
internal sealed partial class DockWindow
{
    private static readonly TimeSpan RefractionFrame = TimeSpan.FromMilliseconds(33);

    private DispatcherQueueTimer? _refractionTimer;
    private Border? _refractionLayer;
    private WriteableBitmap? _refractionBitmap;
    private LiquidLens? _lens;
    private byte[] _screenPiece = [], _bent = [];
    private bool _refracting, _refractionRefused;

    /// <summary>Frames drawn since it last started, and how it stands (measurement).</summary>
    public string RefractionState => _refractionRefused ? "refused" : _refracting ? $"on, {_refractionFrames} frames of {_lens?.Width}x{_lens?.Height}" : "off";

    private int _refractionFrames;

    private bool RefractionWanted => Hwnd != 0 && Glass == GlassKind.Shaped && Shared.LiquidRefraction && !_refractionRefused && !_host.PowerProfile.Saving;

    /// <summary>Starts or stops it for the settings, the glass and the power as they are now.</summary>
    public void UpdateRefraction()
    {
        bool wanted = RefractionWanted;
        if (wanted == _refracting) return;
        if (!wanted)
        {
            StopRefraction();
            return;
        }
        if (!ScreenPiece.Exclude(Hwnd, true))
        {
            _refractionRefused = true;
            Log.Info("refraction: Windows can't leave the dock out of screen copies here, so the plain glass stays");
            return;
        }
        _refracting = true;
        _refractionFrames = 0;
        if (_refractionLayer is null)
        {
            _refractionLayer = new Border { IsHitTestVisible = false };
            _root.Children.Insert(_root.Children.IndexOf(_tintHost), _refractionLayer);
        }
        if (_refractionTimer is null)
        {
            _refractionTimer = _ui.CreateTimer();
            _refractionTimer.Interval = RefractionFrame;
            _refractionTimer.Tick += (_, _) => DrawRefraction();
        }
        _refractionTimer.Start();
        DrawRefraction();
    }

    /// <summary>Holds the last frame and lets screen copies see the dock, for a picture of it (measurement).</summary>
    public void HoldRefraction()
    {
        if (!_refracting) return;
        _refractionTimer?.Stop();
        ScreenPiece.Exclude(Hwnd, false);
    }

    private void StopRefraction()
    {
        if (!_refracting) return;
        _refracting = false;
        _refractionTimer?.Stop();
        if (_refractionLayer is not null)
        {
            _root.Children.Remove(_refractionLayer);
            _refractionLayer = null;
        }
        _refractionBitmap = null;
        _lens = null;
        _screenPiece = _bent = [];
        if (Hwnd != 0) ScreenPiece.Exclude(Hwnd, false);
    }

    private void DrawRefraction()
    {
        if (!_refracting || _refractionLayer is null || _hidden || _fullscreenHidden) return;
        try
        {
            var bar = BarBox(withHeadroom: false);
            var px = bar.Scaled(DpiScale);
            int left = WindowRect.X + (int)Math.Round(px.X), top = WindowRect.Y + (int)Math.Round(px.Y);
            int width = (int)Math.Round(px.Width), height = (int)Math.Round(px.Height);
            if (width < 8 || height < 8 || width > 8192 || height > 8192) return;
            // Worked out at half the screen's resolution and drawn stretched: the glass is frosted, so nothing is lost,
            // and a frame costs a quarter as much.
            int w = width / 2, h = height / 2;
            double scale = DpiScale / 2;
            if (_lens is null || _refractionBitmap is null || _lens.Width != w || _lens.Height != h)
            {
                _lens = new LiquidLens(w, h, radius: Metrics.Corner * scale, depth: 14 * scale, bend: 9 * scale);
                _screenPiece = new byte[w * h * 4];
                _bent = new byte[w * h * 4];
                _refractionBitmap = new WriteableBitmap(w, h);
                _refractionLayer.Background = new ImageBrush { ImageSource = _refractionBitmap, Stretch = Stretch.Fill };
            }
            if (!ScreenPiece.Copy(left, top, width, height, w, h, _screenPiece)) return;
            LiquidLens.Frost(_screenPiece, w, h, Math.Max(1, (int)Math.Round(3 * scale)));
            _lens.Render(_screenPiece, _bent);
            _bent.CopyTo(0, _refractionBitmap.PixelBuffer, 0, _bent.Length);
            _refractionBitmap.Invalidate();
            Canvas.SetLeft(_refractionLayer, bar.X);
            Canvas.SetTop(_refractionLayer, bar.Y);
            _refractionLayer.Width = bar.Width;
            _refractionLayer.Height = bar.Height;
            _refractionLayer.CornerRadius = new CornerRadius(Metrics.Corner);
            _refractionFrames++;
        }
        catch (Exception e)
        {
            Log.Error("refraction", e);
            _refractionRefused = true;
            StopRefraction();
        }
    }
}
