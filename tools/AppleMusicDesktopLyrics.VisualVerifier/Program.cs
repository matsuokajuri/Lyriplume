using System.Text.Json;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;

if (args.Length == 0)
{
    PrintUsage();
    return 2;
}

var engine = OcrEngine.TryCreateFromUserProfileLanguages()
    ?? throw new InvalidOperationException(
        "Windows OCR is unavailable for the current user languages.");

if (string.Equals(args[0], "batch", StringComparison.OrdinalIgnoreCase))
{
    if (args.Length != 2)
    {
        PrintUsage();
        return 2;
    }

    var directory = Path.GetFullPath(args[1]);
    foreach (var imagePath in Directory.EnumerateFiles(directory, "*.png")
                 .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
    {
        Console.WriteLine(JsonSerializer.Serialize(
            await RecognizeAsync(engine, imagePath, null)));
    }

    return 0;
}

var argumentOffset = string.Equals(args[0], "ocr", StringComparison.OrdinalIgnoreCase)
    ? 1
    : 0;
if (args.Length - argumentOffset is not (1 or 5))
{
    PrintUsage();
    return 2;
}

var singleImagePath = Path.GetFullPath(args[argumentOffset]);
BitmapBounds? bounds = null;
if (args.Length - argumentOffset == 5)
{
    bounds = new BitmapBounds
    {
        X = uint.Parse(args[argumentOffset + 1]),
        Y = uint.Parse(args[argumentOffset + 2]),
        Width = uint.Parse(args[argumentOffset + 3]),
        Height = uint.Parse(args[argumentOffset + 4])
    };
}

Console.WriteLine(JsonSerializer.Serialize(
    await RecognizeAsync(engine, singleImagePath, bounds)));
return 0;

static async Task<object> RecognizeAsync(
    OcrEngine engine,
    string imagePath,
    BitmapBounds? bounds)
{
    var file = await StorageFile.GetFileFromPathAsync(imagePath);
    using var input = await file.OpenReadAsync();
    var decoder = await BitmapDecoder.CreateAsync(input);
    var transform = new BitmapTransform();
    if (bounds is { } crop)
    {
        transform.Bounds = crop;
    }

    using var bitmap = await decoder.GetSoftwareBitmapAsync(
        BitmapPixelFormat.Bgra8,
        BitmapAlphaMode.Premultiplied,
        transform,
        ExifOrientationMode.IgnoreExifOrientation,
        ColorManagementMode.DoNotColorManage);
    var result = await engine.RecognizeAsync(bitmap);
    return new
    {
        imagePath,
        result.Text,
        lines = result.Lines.Select(line => new
        {
            line.Text,
            words = line.Words.Select(word => new
            {
                word.Text,
                bounds = new
                {
                    word.BoundingRect.X,
                    word.BoundingRect.Y,
                    word.BoundingRect.Width,
                    word.BoundingRect.Height
                }
            })
        })
    };
}

static void PrintUsage()
{
    Console.Error.WriteLine(
        "Usage:\n" +
        "  VisualVerifier ocr <image> [x y width height]\n" +
        "  VisualVerifier batch <png-directory>");
}
