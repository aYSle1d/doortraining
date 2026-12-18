using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinForms = System.Windows.Forms;
using DrawingColor = System.Drawing.Color;
using DrawingPen = System.Drawing.Pen;

namespace DoorTraining.App.Services;

public sealed class TrayIconService : IDisposable
{
    private readonly WinForms.NotifyIcon _notifyIcon;
    private readonly WinForms.ToolStripMenuItem _itemOpen;
    private readonly WinForms.ToolStripMenuItem _itemLaunch;
    private readonly WinForms.ToolStripMenuItem _itemVanilla;
    private readonly WinForms.ToolStripMenuItem _itemExit;
    private readonly Icon _icon;

    public event Action? OnOpenRequested;
    public event Action? OnLaunchRequested;
    public event Action? OnRestoreVanillaRequested;
    public event Action? OnExitRequested;

    public TrayIconService()
    {
        _icon = CreateBrandIcon();

        _itemOpen = new WinForms.ToolStripMenuItem();
        _itemOpen.Click += (_, _) => OnOpenRequested?.Invoke();

        _itemLaunch = new WinForms.ToolStripMenuItem();
        _itemLaunch.Click += (_, _) => OnLaunchRequested?.Invoke();

        _itemVanilla = new WinForms.ToolStripMenuItem();
        _itemVanilla.Click += (_, _) => OnRestoreVanillaRequested?.Invoke();

        _itemExit = new WinForms.ToolStripMenuItem();
        _itemExit.Click += (_, _) => OnExitRequested?.Invoke();

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add(_itemOpen);
        menu.Items.Add(_itemLaunch);
        menu.Items.Add(_itemVanilla);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(_itemExit);

        _notifyIcon = new WinForms.NotifyIcon
        {
            Icon = _icon,
            Text = "DoorTraining — Doorman 2+3",
            Visible = true,
            ContextMenuStrip = menu
        };
        _notifyIcon.DoubleClick += (_, _) => OnOpenRequested?.Invoke();

        RefreshLabels();
    }

    public void RefreshLabels()
    {
        var loc = AppLocalizationService.Instance;
        _itemOpen.Text = loc["tray.open"];
        _itemLaunch.Text = loc["tray.launch"];
        _itemVanilla.Text = loc["tray.vanilla"];
        _itemExit.Text = loc["tray.exit"];
    }

    public void ShowBalloon(string title, string message)
    {
        try
        {
            _notifyIcon.ShowBalloonTip(2500, title, message, WinForms.ToolTipIcon.Info);
        }
        catch { }
    }

    public static ImageSource CreateWindowIconSource()
    {
        using var bmp = CreateBrandBitmap(64);
        using var ms = new MemoryStream();
        bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
        ms.Position = 0;
        var img = new BitmapImage();
        img.BeginInit();
        img.CacheOption = BitmapCacheOption.OnLoad;
        img.StreamSource = ms;
        img.EndInit();
        img.Freeze();
        return img;
    }

    private static Bitmap CreateBrandBitmap(int size)
    {
        var bmp = new Bitmap(size, size);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;

        float s = size / 32f;
        using var bgBrush = new SolidBrush(DrawingColor.FromArgb(255, 15, 21, 30));
        g.FillEllipse(bgBrush, 1 * s, 1 * s, 30 * s, 30 * s);

        using var ringPen = new DrawingPen(DrawingColor.FromArgb(255, 240, 184, 73), 2.2f * s);
        g.DrawEllipse(ringPen, 2.5f * s, 2.5f * s, 27 * s, 27 * s);

        using var doorBrush = new SolidBrush(DrawingColor.FromArgb(255, 0, 229, 160));
        g.FillRectangle(doorBrush, 11 * s, 8 * s, 10 * s, 16 * s);
        using var innerBrush = new SolidBrush(DrawingColor.FromArgb(255, 15, 21, 30));
        g.FillRectangle(innerBrush, 13.5f * s, 10.5f * s, 5 * s, 11 * s);

        return bmp;
    }

    private static Icon CreateBrandIcon()
    {
        using var bmp = CreateBrandBitmap(32);
        var hIcon = bmp.GetHicon();
        return Icon.FromHandle(hIcon);
    }

    public void Dispose()
    {
        try { _notifyIcon.Visible = false; } catch { }
        try { _notifyIcon.Dispose(); } catch { }
        try { _icon.Dispose(); } catch { }
    }
}
