using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using OpenBoard.Core;
using Windows.Foundation;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace OpenBoard.App;

/// The small pictures of prototypes' pages on their cards: one JPEG each, at most 480 px wide and
/// 30 KB, in a folder beside the web view's data. It is a cache: a picture is taken again each time
/// its prototype is opened, and the folder can be deleted at any time.
internal static class PrototypePictures
{
    private const uint Width = 480;
    private const uint Height = 300;

    public static string Folder(Launch launch) =>
        PrototypeSite.PicturesFolder(launch.StorePath, launch.IsTest, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    /// The file a prototype's picture is kept in, whether or not it is there yet.
    public static string? File(Launch launch, string prototypeId) => PrototypeSite.PictureFile(Folder(launch), prototypeId);

    /// The picture for a card or for the page while it loads; null while there is none.
    public static Image? Of(Launch launch, string prototypeId)
    {
        // Only a file of the size this class writes: the folder is a cache anyone can put things in.
        if (File(launch, prototypeId) is not { } file || new FileInfo(file) is not { Exists: true, Length: > 0 and <= PrototypeSite.PictureLimit } found
            || found.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
        var image = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
        _ = Load(image, file);
        return image;
    }

    /// Read from the file each time it is shown, and without holding it: it is replaced when the
    /// prototype is next opened.
    private static async Task Load(Image image, string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var content = stream.AsRandomAccessStream();
            var bitmap = new BitmapImage { DecodePixelWidth = (int)Width };
            await bitmap.SetSourceAsync(content);
            image.Source = bitmap;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            // No picture: the card is as it is for a prototype never opened.
        }
    }

    /// Takes the picture of what the web view shows now. False when it would not fit in the limit
    /// (the one before stays).
    public static async Task<bool> Save(CoreWebView2 core, string file)
    {
        using var shot = new InMemoryRandomAccessStream();
        await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, shot);
        shot.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(shot);
        if (decoder.PixelWidth == 0 || decoder.PixelHeight == 0) return false;
        // Never larger than it is, and only the top of a tall page.
        var scale = Math.Min(1.0, (double)Width / decoder.PixelWidth);
        var width = (uint)Math.Max(1, Math.Round(decoder.PixelWidth * scale));
        var height = (uint)Math.Max(1, Math.Round(decoder.PixelHeight * scale));
        var shown = Math.Min(height, Height);
        var transform = new BitmapTransform
        {
            ScaledWidth = width,
            ScaledHeight = height,
            InterpolationMode = BitmapInterpolationMode.Fant,
            Bounds = new BitmapBounds { X = 0, Y = 0, Width = width, Height = shown },
        };
        var pixels = (await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, transform,
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)).DetachPixelData();
        // A busy page needs a lower quality to fit.
        foreach (var quality in new[] { 0.7f, 0.5f, 0.3f, 0.15f })
        {
            using var output = new InMemoryRandomAccessStream();
            var options = new BitmapPropertySet { { "ImageQuality", new BitmapTypedValue(quality, PropertyType.Single) } };
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, output, options);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, width, shown, 96, 96, pixels);
            await encoder.FlushAsync();
            if (output.Size > PrototypeSite.PictureLimit) continue;
            var bytes = new byte[output.Size];
            output.Seek(0);
            await output.AsStreamForRead().ReadExactlyAsync(bytes);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var part = file + ".tmp";
            await System.IO.File.WriteAllBytesAsync(part, bytes);
            System.IO.File.Move(part, file, true);
            return true;
        }
        return false;
    }
}
