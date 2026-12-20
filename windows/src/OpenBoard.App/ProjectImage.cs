using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace OpenBoard.App;

internal static class ProjectImage
{
    public const string Prefix = "data:image/png;base64,";

    public static async Task<string> ReadAsync(string path)
    {
        if (new FileInfo(path).Length > 32 * 1024 * 1024)
            throw new InvalidDataException("Choose a PNG smaller than 32 MB.");
        var input = await File.ReadAllBytesAsync(path);
        using var source = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(source.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(input);
            await writer.StoreAsync();
        }
        source.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(source);
        if (decoder.DecoderInformation.CodecId != BitmapDecoder.PngDecoderId)
            throw new InvalidDataException("Choose a PNG image.");
        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateForTranscodingAsync(output, decoder);
        var scale = Math.Min(1, 256.0 / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        encoder.BitmapTransform.ScaledWidth = Math.Max(1, (uint)(decoder.PixelWidth * scale));
        encoder.BitmapTransform.ScaledHeight = Math.Max(1, (uint)(decoder.PixelHeight * scale));
        await encoder.FlushAsync();
        if (output.Size > 1024 * 1024) throw new InvalidDataException("The icon image is too large.");
        output.Seek(0);
        using var reader = new DataReader(output);
        await reader.LoadAsync((uint)output.Size);
        var bytes = new byte[(int)output.Size];
        reader.ReadBytes(bytes);
        return Prefix + Convert.ToBase64String(bytes);
    }

    public static BitmapImage Decode(string icon)
    {
        var bytes = Convert.FromBase64String(icon[Prefix.Length..]);
        if (bytes.Length > 1024 * 1024) throw new InvalidDataException("The icon image is too large.");
        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
        {
            writer.WriteBytes(bytes);
            writer.StoreAsync().AsTask().GetAwaiter().GetResult();
        }
        stream.Seek(0);
        var bitmap = new BitmapImage();
        bitmap.SetSource(stream);
        return bitmap;
    }
}
