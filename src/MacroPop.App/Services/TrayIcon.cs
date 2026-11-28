using System.Runtime.InteropServices;
using MacroPop.Overlay.Theme;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace MacroPop.App.Services;

/// <summary>Notification-area icon: green when idle, red while any macro runs or while recording, grey when paused.</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Drawing.Icon _idle, _running, _paused;
    private readonly Forms.ToolStripMenuItem _pauseItem;

    /// <summary>The app's planet icon at tray size, or null if it can't be read (then the drawn green icon is used).</summary>
    private static Drawing.Icon? AppIcon()
    {
        try
        {
            var res = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/MacroPop;component/Assets/MacroPop.ico"));
            if (res is null) return null;
            using var s = res.Stream;
            return new Drawing.Icon(s, Forms.SystemInformation.SmallIconSize);
        }
        catch { return null; }
    }

    public TrayIcon(Action open, Action togglePause, Action stopAll, Action exit)
    {
        _idle = AppIcon() ?? MakeIcon(Drawing.Color.FromArgb(0xA6, 0xF2, 0x8C));
        _running = MakeIcon(Drawing.Color.FromArgb(0xFF, 0x5A, 0x4A));
        _paused = MakeIcon(Drawing.Color.FromArgb(0x80, 0x80, 0x80));

        _pauseItem = new Forms.ToolStripMenuItem("Pause hooks (pass-through)", null, (_, _) => togglePause());
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open Macro", null, (_, _) => open());
        menu.Items.Add(_pauseItem);
        menu.Items.Add("Stop all macros", null, (_, _) => stopAll());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => exit());

        _icon = new Forms.NotifyIcon
        {
            Icon = _idle,
            Text = "Macro",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) open(); };
    }

    public void Update(bool running, bool recording, bool paused, bool watching = false)
    {
        _icon.Icon = paused ? _paused : running || recording ? _running : _idle;
        _icon.Text = paused ? "Macro · paused" : recording ? "Macro · recording"
            : watching ? "Macro · watching a color" : running ? "Macro · running" : "Macro";
        _pauseItem.Checked = paused;
    }

    public void ShowMessage(string text) => _icon.ShowBalloonTip(3000, "Macro", text, Forms.ToolTipIcon.Info);

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        foreach (var i in new[] { _idle, _running, _paused }) DestroyIcon(i);
    }

    /// <summary>16×16 icon: the pixel-font "P" in the given color on a near-black tile.</summary>
    private static Drawing.Icon MakeIcon(Drawing.Color color)
    {
        using var bmp = new Drawing.Bitmap(16, 16);
        using (var g = Drawing.Graphics.FromImage(bmp))
        {
            g.Clear(Drawing.Color.FromArgb(0x14, 0x14, 0x14));
            using var brush = new Drawing.SolidBrush(color);
            var glyph = PixelFont.Get('P')!;
            for (int r = 0; r < PixelFont.Height; r++)
            for (int c = 0; c < PixelFont.Width; c++)
                if (glyph[r][c] == '#') g.FillRectangle(brush, 3 + c * 2, 1 + r * 2, 2, 2);
        }
        var h = bmp.GetHicon();
        return Drawing.Icon.FromHandle(h);
    }

    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint handle);
    private static void DestroyIcon(Drawing.Icon icon) { try { DestroyIcon(icon.Handle); } catch { } }
}
