namespace QuakeSpasmLauncher.Core.Services;

internal static class VideoModeParser
{
    public static bool TryParseResolution(string value, out int width, out int height)
    {
        width = 0;
        height = 0;

        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var parts = value.Trim().Split(['x', 'X'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 ||
            !int.TryParse(parts[0], out width) ||
            !int.TryParse(parts[1], out height) ||
            width <= 0 ||
            height <= 0)
        {
            width = 0;
            height = 0;
            return false;
        }

        return true;
    }
}
