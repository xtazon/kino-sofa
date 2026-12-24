using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using LibVLCSharp.Shared;
using VlcPlayer = LibVLCSharp.Shared.MediaPlayer;

namespace KinoSofa;

/// <summary>Takes 4 pictures from the movie file itself, spread over the film but not from its ending.</summary>
public static class ScreenshotMaker
{
    private static readonly double[] Places = [0.12, 0.30, 0.48, 0.66];
    private const int PictureWidth = 1280;

    public static async Task<List<string>> MakeAsync(LibVLC vlc, Movie movie)
    {
        var made = new List<string>();
        if (movie.DurationMs < 10000 || movie.Width == 0) return made;

        for (var i = 0; i < Places.Length; i++)
        {
            // A dark picture says nothing about the movie, so look a little further on.
            for (var attempt = 0; attempt < 4; attempt++)
            {
                var seconds = movie.DurationMs / 1000.0 * (Places[i] + attempt * 0.012);
                var picture = await GrabAsync(vlc, movie, seconds);
                if (picture is null || (Brightness(picture) < 28 && attempt < 3)) continue;
                var name = $"shot-{movie.Id}-{i + 1}.jpg";
                await Task.Run(() => SaveJpeg(picture, Path.Combine(MetadataService.PicturesDir, name)));
                made.Add(name);
                break;
            }
        }
        return made;
    }

    private static async Task<BitmapSource?> GrabAsync(LibVLC vlc, Movie movie, double seconds)
    {
        var width = PictureWidth;
        var height = (int)(width / movie.Aspect) & ~1;
        var pitch = width * 4;
        var buffer = Marshal.AllocHGlobal(pitch * height);
        var done = new TaskCompletionSource<BitmapSource?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var frames = 0;

        // VLC keeps using these until the player has stopped, so they must stay alive until then.
        VlcPlayer.LibVLCVideoLockCb onLock = (_, planes) => { Marshal.WriteIntPtr(planes, buffer); return IntPtr.Zero; };
        VlcPlayer.LibVLCVideoDisplayCb onDisplay = (_, _) =>
        {
            // The first pictures after a jump can be damaged.
            if (Interlocked.Increment(ref frames) != 6) return;
            var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, buffer, pitch * height, pitch);
            bitmap.Freeze();
            done.TrySetResult(bitmap);
        };

        var player = new VlcPlayer(vlc);
        try
        {
            player.SetVideoFormat("RV32", (uint)width, (uint)height, (uint)pitch);
            player.SetVideoCallbacks(onLock, null, onDisplay);
            player.EncounteredError += (_, _) => done.TrySetResult(null);
            player.EndReached += (_, _) => done.TrySetResult(null);
            using var media = new Media(vlc, movie.Path, FromType.FromPath);
            media.AddOption(FormattableString.Invariant($":start-time={seconds:0.0}"));
            media.AddOption(":no-audio");
            media.AddOption(":no-spu");
            player.Play(media);
            return await Task.WhenAny(done.Task, Task.Delay(15000)) == done.Task ? await done.Task : null;
        }
        finally
        {
            await Task.Run(() => { player.Stop(); player.Dispose(); });
            GC.KeepAlive(onLock);
            GC.KeepAlive(onDisplay);
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static double Brightness(BitmapSource picture)
    {
        var small = new TransformedBitmap(picture, new ScaleTransform(0.05, 0.05));
        var pixels = new byte[small.PixelWidth * small.PixelHeight * 4];
        small.CopyPixels(pixels, small.PixelWidth * 4, 0);
        double sum = 0;
        for (var i = 0; i < pixels.Length; i += 4) sum += (pixels[i] + pixels[i + 1] + pixels[i + 2]) / 3.0;
        return sum / (pixels.Length / 4);
    }

    private static void SaveJpeg(BitmapSource picture, string file)
    {
        var encoder = new JpegBitmapEncoder { QualityLevel = 88 };
        encoder.Frames.Add(BitmapFrame.Create(picture));
        using var stream = File.Create(file);
        encoder.Save(stream);
    }
}
