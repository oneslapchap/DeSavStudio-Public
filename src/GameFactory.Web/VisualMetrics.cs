namespace GameFactory.Web;

internal sealed record VisualMetrics(double Contrast, double Motion, double? Changed, int BlankFrames, double Brightness)
{
    internal const int Width = 160, Height = 90, FrameBytes = Width * Height * 3, Frames = 3;

    // Compare the playfield, excluding the top and bottom HUD bands. Count
    // material RGB differences instead of small texture or antialiasing noise.
    internal static VisualMetrics Measure(byte[] frames, byte[]? baseline)
    {
        if (frames.Length != FrameBytes * Frames || baseline is not null && baseline.Length != frames.Length)
            throw new InvalidDataException("Incomplete RGB gameplay samples.");
        const int border = 10;
        const int pixels = Width * (Height - border * 2);
        int motion = 0, changed = 0, blank = 0;
        double contrast = 0, brightness = 0;
        for (int frame = 0; frame < Frames; frame++)
        {
            double sum = 0, squares = 0;
            int start = frame * FrameBytes + border * Width * 3;
            for (int i = start; i < start + pixels * 3; i += 3)
            {
                double y = (0.2126 * frames[i] + 0.7152 * frames[i + 1] + 0.0722 * frames[i + 2]) / 255;
                sum += y;
                squares += y * y;
                if (frame > 0 && Different(frames, i, frames, i - FrameBytes)) motion++;
                if (baseline is not null && Different(frames, i, baseline, i)) changed++;
            }
            double mean = sum / pixels;
            double deviation = Math.Sqrt(Math.Max(0, squares / pixels - mean * mean));
            if (deviation < 0.008) blank++;
            brightness += mean;
            contrast += deviation;
        }
        return new(contrast / Frames, 100.0 * motion / (pixels * (Frames - 1)),
            baseline is null ? null : 100.0 * changed / (pixels * Frames), blank, brightness / Frames);
    }

    private static bool Different(byte[] a, int i, byte[] b, int j) =>
        Math.Abs(a[i] - b[j]) + Math.Abs(a[i + 1] - b[j + 1]) + Math.Abs(a[i + 2] - b[j + 2]) >= 36;
}
