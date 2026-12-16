
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using System.IO;

namespace MuvieRemote.Agent;

public static class ScreenCapture
{
    public static byte[] CaptureToPng()
    {
        Rectangle bounds = Screen.PrimaryScreen?.Bounds
            ?? throw new InvalidOperationException(
                "No primary display was found.");

        using Bitmap bitmap = new(bounds.Width, bounds.Height);
        using (Graphics graphics = Graphics.FromImage(bitmap))
        {
            graphics.CopyFromScreen(
                bounds.Left,
                bounds.Top,
                0,
                0,
                bounds.Size);
        }

        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    public static string CaptureToFile()
    {
        string folder = Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
            "MuvieRemote",
            "ScreenCaptures");

        Directory.CreateDirectory(folder);

        string filePath = Path.Combine(
            folder,
            $"screen-{DateTime.Now:yyyyMMdd-HHmmss}.png");

        Rectangle bounds = Screen.PrimaryScreen?.Bounds
            ?? throw new InvalidOperationException(
                "No primary display was found.");

        using Bitmap bitmap = new(
            bounds.Width,
            bounds.Height);

        using (Graphics graphics = Graphics.FromImage(bitmap))
        {
            graphics.CopyFromScreen(
                bounds.Left,
                bounds.Top,
                0,
                0,
                bounds.Size);
        }

        bitmap.Save(filePath, ImageFormat.Png);

        return filePath;
    }
}
