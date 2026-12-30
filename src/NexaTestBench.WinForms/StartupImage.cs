using System.Diagnostics;

namespace NexaTestBench.WinForms;

internal sealed class StartupImage : Form
{
    protected override bool ShowWithoutActivation => true;
    protected override CreateParams CreateParams
    {
        get
        {
            var parameters = base.CreateParams;
            parameters.ExStyle |= 0x08000080; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            return parameters;
        }
    }

    internal static StartupImage? Open() => Open(() =>
        typeof(StartupImage).Assembly.GetManifestResourceStream("Nexa.Startup.jpg")
            ?? File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Splash", "NexaOps.Simulator.jpg")));

    internal static StartupImage? Open(Func<Stream> open)
    {
        try
        {
            using var stream = open();
            var window = new StartupImage();
            try
            {
                using var bitmap = Image.FromStream(stream, false, true);
                window.FormBorderStyle = FormBorderStyle.None;
                window.ShowInTaskbar = false;
                window.StartPosition = FormStartPosition.Manual;
                window.BackgroundImage = new Bitmap(bitmap);
                window.BackgroundImageLayout = ImageLayout.Zoom;
                var area = Screen.FromPoint(Cursor.Position).WorkingArea;
                var scale = Math.Min(1, Math.Min(area.Width * 0.85 / bitmap.Width, area.Height * 0.85 / bitmap.Height));
                var size = new Size(Math.Max(1, (int)(bitmap.Width * scale)), Math.Max(1, (int)(bitmap.Height * scale)));
                window.Bounds = new Rectangle(area.Left + (area.Width - size.Width) / 2, area.Top + (area.Height - size.Height) / 2,
                    size.Width, size.Height);
                window.Show();
                window.Refresh();
                return window;
            }
            catch
            {
                window.Dispose();
                throw;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or OutOfMemoryException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException)
        {
            Trace.WriteLine("Splash: " + ex.Message);
            return null;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            var image = BackgroundImage;
            BackgroundImage = null;
            image?.Dispose();
        }
        base.Dispose(disposing);
    }
}
