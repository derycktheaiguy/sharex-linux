// ShareX Linux: replaces Controls/Media/NativeVideoThumbnails.cs. GPL-3.0-or-later.
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace ShareX.Tools;

internal static class NativeVideoThumbnails
{
    public static Task<IReadOnlyList<VideoTrimmerThumbnail>> CreateAsync(string path, double duration, CancellationToken token) =>
        Task.Run<IReadOnlyList<VideoTrimmerThumbnail>>(async () =>
        {
            List<VideoTrimmerThumbnail> thumbnails = [];
            try
            {
                LinuxVideoInfo info = await LinuxFFmpeg.ProbeAsync(path, null, token);
                for (int i = 0; i < 12; i++)
                {
                    double target = duration * i / 12;
                    if (await LinuxVideoReader.ReadStillAsync(path, info, target, token, 160, 90) is not { } frame) continue;
                    WriteableBitmap bitmap = new(new PixelSize(frame.Width, frame.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
                    WindowsMediaPlayer.CopyPixels(frame.Pixels, bitmap);
                    thumbnails.Add(new(target, bitmap));
                }
                return thumbnails;
            }
            catch
            {
                foreach (var thumbnail in thumbnails) thumbnail.Image.Dispose();
                throw;
            }
        }, token);
}
