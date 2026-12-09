using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using StjMediaViewer.Core.Util;

namespace StjMediaViewer.App.Services.Clip;

/// <summary>
/// CLIP 图像预处理：解码 → 短边缩放 → 中心裁切 224×224 → 按 CLIP 的 mean/std 归一化，
/// 输出 NCHW 的 float[3*224*224]（R 通道在前）。纯手写双线性采样，避免引入
/// System.Drawing / Skia 之类的额外依赖。
/// </summary>
public static class ClipImagePreprocessor
{
    public const int Size = 224;

    private static readonly float[] Mean = { 0.48145466f, 0.4578275f, 0.40821073f };
    private static readonly float[] Std = { 0.26862954f, 0.26130258f, 0.27577711f };

    public static async Task<float[]?> FromJpegAsync(byte[] jpeg, CancellationToken ct = default)
    {
        if (jpeg.Length == 0) return null;

        SoftwareBitmap? bitmap = null;
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream))
            {
                writer.WriteBytes(jpeg);
                await writer.StoreAsync();
                writer.DetachStream();
            }
            stream.Seek(0);

            var decoder = await BitmapDecoder.CreateAsync(stream);
            bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore);
            ct.ThrowIfCancellationRequested();

            var width = bitmap.PixelWidth;
            var height = bitmap.PixelHeight;
            if (width <= 0 || height <= 0) return null;

            var stride = width * 4;
            var pixels = new byte[stride * height];
            var buffer = new Windows.Storage.Streams.Buffer((uint)pixels.Length);
            bitmap.CopyToBuffer(buffer);
            using (var reader = DataReader.FromBuffer(buffer))
            {
                reader.ReadBytes(pixels);
            }

            return BuildTensor(pixels, width, height, stride);
        }
        catch (Exception ex)
        {
            Log.Warn("CLIP 预处理失败（图片解码）", ex);
            return null;
        }
        finally
        {
            bitmap?.Dispose();
        }
    }

    private static float[] BuildTensor(byte[] bgra, int width, int height, int stride)
    {
        var tensor = new float[3 * Size * Size];

        // 很多截图/长图带纯白或纯黑的边框（比如游戏分享图上下白条），
        // 直接中心裁切会把边框算进画面，向量就被拉偏。先裁掉一圈纯色边。
        var (cropLeft, cropTop, cropWidth, cropHeight) = TrimUniformBorders(bgra, width, height, stride);

        var side = Math.Min(cropWidth, cropHeight);
        var left = cropLeft + (cropWidth - side) / 2.0;
        var top = cropTop + (cropHeight - side) / 2.0;
        var scale = (double)side / Size;

        for (var y = 0; y < Size; y++)
        {
            var srcY = top + (y + 0.5) * scale - 0.5;
            var y0 = (int)Math.Floor(srcY);
            var fy = (float)(srcY - y0);
            if (y0 < cropTop) { y0 = cropTop; fy = 0; }
            var y1 = Math.Min(y0 + 1, cropTop + cropHeight - 1);

            for (var x = 0; x < Size; x++)
            {
                var srcX = left + (x + 0.5) * scale - 0.5;
                var x0 = (int)Math.Floor(srcX);
                var fx = (float)(srcX - x0);
                if (x0 < cropLeft) { x0 = cropLeft; fx = 0; }
                var x1 = Math.Min(x0 + 1, cropLeft + cropWidth - 1);

                var i00 = y0 * stride + x0 * 4;
                var i10 = y0 * stride + x1 * 4;
                var i01 = y1 * stride + x0 * 4;
                var i11 = y1 * stride + x1 * 4;

                var b = Lerp(Lerp(bgra[i00], bgra[i10], fx), Lerp(bgra[i01], bgra[i11], fx), fy);
                var g = Lerp(Lerp(bgra[i00 + 1], bgra[i10 + 1], fx), Lerp(bgra[i01 + 1], bgra[i11 + 1], fx), fy);
                var r = Lerp(Lerp(bgra[i00 + 2], bgra[i10 + 2], fx), Lerp(bgra[i01 + 2], bgra[i11 + 2], fx), fy);

                var offset = y * Size + x;
                tensor[offset] = ((r / 255f) - Mean[0]) / Std[0];
                tensor[Size * Size + offset] = ((g / 255f) - Mean[1]) / Std[1];
                tensor[2 * Size * Size + offset] = ((b / 255f) - Mean[2]) / Std[2];
            }
        }

        return tensor;
    }

    /// <summary>
    /// 裁掉四周的纯色边（纯白或纯黑）。行/列只要采样点都接近同一种极亮/极暗颜色就算边框，
    /// 最多各裁掉 25%，避免把正常画面当成边框吃掉。
    /// </summary>
    private static (int Left, int Top, int Width, int Height) TrimUniformBorders(
        byte[] bgra, int width, int height, int stride)
    {
        var maxTrimY = height / 4;
        var maxTrimX = width / 4;
        int top = 0, bottom = height - 1, left = 0, right = width - 1;

        bool IsBorderPixel(int offset, out bool light, out bool dark)
        {
            var b0 = bgra[offset];
            var g0 = bgra[offset + 1];
            var r0 = bgra[offset + 2];
            light = r0 > 235 && g0 > 235 && b0 > 235;
            dark = r0 < 24 && g0 < 24 && b0 < 24;
            return light || dark;
        }

        bool RowIsBorder(int y)
        {
            var offset = y * stride;
            if (!IsBorderPixel(offset, out var light, out var dark)) return false;
            var b0 = bgra[offset];
            var g0 = bgra[offset + 1];
            var r0 = bgra[offset + 2];
            for (var i = 1; i < 16; i++)
            {
                var o = offset + Math.Min(width - 1, i * width / 16) * 4;
                if (Math.Abs(bgra[o] - b0) > 12 || Math.Abs(bgra[o + 1] - g0) > 12 || Math.Abs(bgra[o + 2] - r0) > 12)
                    return false;
            }
            return true;
        }

        bool ColIsBorder(int x)
        {
            var offset = x * 4;
            if (!IsBorderPixel(offset, out _, out _)) return false;
            var b0 = bgra[offset];
            var g0 = bgra[offset + 1];
            var r0 = bgra[offset + 2];
            for (var i = 1; i < 16; i++)
            {
                var o = Math.Min(height - 1, i * height / 16) * stride + x * 4;
                if (Math.Abs(bgra[o] - b0) > 12 || Math.Abs(bgra[o + 1] - g0) > 12 || Math.Abs(bgra[o + 2] - r0) > 12)
                    return false;
            }
            return true;
        }

        while (top < maxTrimY && bottom - top > height / 2 && RowIsBorder(top)) top++;
        while (height - 1 - bottom < maxTrimY && bottom - top > height / 2 && RowIsBorder(bottom)) bottom--;
        while (left < maxTrimX && right - left > width / 2 && ColIsBorder(left)) left++;
        while (width - 1 - right < maxTrimX && right - left > width / 2 && ColIsBorder(right)) right--;

        return (left, top, Math.Max(1, right - left + 1), Math.Max(1, bottom - top + 1));
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
}
