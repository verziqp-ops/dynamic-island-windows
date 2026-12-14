using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DynamicIsland.Services;

internal static class ImageFileConversion
{
    public static bool Supports(string extension) =>
        (extension.Trim().TrimStart('.').ToLowerInvariant()) is "png" or "jpg" or "jpeg" or "bmp";

    public static (int Count, IReadOnlyList<string> Errors) Execute(IReadOnlyList<BatchRename.Entry> plan)
    {
        int count = 0;
        var errors = new List<string>();
        foreach (var entry in plan)
        {
            try
            {
                CreateCopy(entry);
                count++;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                or NotSupportedException or ArgumentException or InvalidOperationException or FormatException
                or System.Runtime.InteropServices.COMException)
            {
                errors.Add(L.F("Не удалось преобразовать {0}: {1}", entry.Source, ex.Message));
            }
        }
        return (count, errors);
    }

    internal static void CreateCopy(BatchRename.Entry entry)
    {
        string extension = Path.GetExtension(entry.Destination).ToLowerInvariant();
        BitmapEncoder encoder = extension switch
        {
            ".png" => new PngBitmapEncoder(),
            ".jpg" or ".jpeg" => new JpegBitmapEncoder { QualityLevel = 92 },
            ".bmp" => new BmpBitmapEncoder(),
            _ => throw new NotSupportedException(L.T("Для преобразования выберите PNG, JPG, JPEG или BMP.")),
        };

        using var input = File.OpenRead(entry.Source);
        var decoder = BitmapDecoder.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnDemand);
        if (decoder.Frames.Count != 1)
            throw new InvalidDataException(L.T("Поддерживаются только изображения с одним кадром."));
        var frame = decoder.Frames[0];
        if (frame.PixelWidth > 16000 || frame.PixelHeight > 16000 || (long)frame.PixelWidth * frame.PixelHeight > 40_000_000)
            throw new InvalidDataException(L.T("Изображение слишком большое для быстрого преобразования."));

        BitmapSource image = CorrectOrientation(frame);
        if (encoder is JpegBitmapEncoder or BmpBitmapEncoder) image = FlattenOnWhite(image);
        encoder.Frames.Add(BitmapFrame.Create(image, null, null, null));

        // Encode into a private staging file in the destination directory; the original and conflicts are untouched.
        var temp = Path.Combine(Path.GetDirectoryName(entry.Destination)!, ".atoll-" + Guid.NewGuid().ToString("N") + ".tmp");
        bool created = false;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                encoder.Save(stream);
            }
            File.Move(temp, entry.Destination);
            created = false;
        }
        finally
        {
            if (created)
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Write("file conversion cleanup: " + ex.Message); }
        }
    }

    private static BitmapSource CorrectOrientation(BitmapFrame frame)
    {
        ushort orientation = 1;
        try
        {
            if (frame.Metadata is BitmapMetadata metadata)
            {
                string query = metadata.Format == "jpg" ? "/app1/ifd/{ushort=274}" : "/ifd/{ushort=274}";
                if (metadata.GetQuery(query) is ushort value) orientation = value;
            }
        }
        catch (NotSupportedException) { /* The codec has no orientation metadata. */ }
        catch (System.Runtime.InteropServices.COMException) { /* No usable orientation metadata. */ }

        Transform? transform = orientation switch
        {
            2 => new ScaleTransform(-1, 1),
            3 => new RotateTransform(180),
            4 => new ScaleTransform(1, -1),
            5 => new MatrixTransform(0, 1, 1, 0, 0, 0),
            6 => new RotateTransform(90),
            7 => new MatrixTransform(0, -1, -1, 0, 0, 0),
            8 => new RotateTransform(270),
            _ => null,
        };
        return transform == null ? frame : new TransformedBitmap(frame, transform);
    }

    private static BitmapSource FlattenOnWhite(BitmapSource image)
    {
        var bounds = new Rect(0, 0, image.PixelWidth, image.PixelHeight);
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(Brushes.White, null, bounds);
            drawing.DrawImage(image, bounds);
        }
        var bitmap = new RenderTargetBitmap(image.PixelWidth, image.PixelHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return bitmap;
    }

    public static Task<(int Count, IReadOnlyList<string> Errors)> ConvertAsync(IReadOnlyList<BatchRename.Entry> plan)
    {
        var result = new TaskCompletionSource<(int, IReadOnlyList<string>)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try { result.SetResult(Execute(plan)); }
            catch (Exception ex) { result.SetException(ex); }
            finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true, Name = "Atoll image conversion" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return result.Task;
    }
}
