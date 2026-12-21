using System.Text;

namespace NetStar.Core.Terminal;

public sealed record AnsiTextSegment(
    string Text,
    string? ForegroundHex = null,
    bool Bold = false,
    bool Underline = false);

/// <summary>
/// Parses ANSI SGR escape sequences (<c>\x1b[...m</c>) into styled text segments
/// suitable for rendering colored build/runtime output logs.
/// </summary>
public static class AnsiTextParser
{
    private static readonly string[] StandardPalette =
    [
        "#1E1E2E", // 0 Black
        "#F38BA8", // 1 Red
        "#A6E3A1", // 2 Green
        "#F9E2AF", // 3 Yellow
        "#89B4FA", // 4 Blue
        "#CBA6F7", // 5 Magenta
        "#94E2D5", // 6 Cyan
        "#CDD6F4", // 7 White
        "#6C7086", // 8 Bright Black
        "#F38BA8", // 9 Bright Red
        "#A6E3A1", // 10 Bright Green
        "#F9E2AF", // 11 Bright Yellow
        "#89B4FA", // 12 Bright Blue
        "#F5C2E7", // 13 Bright Magenta
        "#89DCEB", // 14 Bright Cyan
        "#FFFFFF"  // 15 Bright White
    ];

    public static IReadOnlyList<AnsiTextSegment> Parse(string? input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return [];
        }

        var segments = new List<AnsiTextSegment>();
        var buffer = new StringBuilder();
        string? fgHex = null;
        var bold = false;
        var underline = false;

        void Flush()
        {
            if (buffer.Length == 0)
            {
                return;
            }

            segments.Add(new AnsiTextSegment(buffer.ToString(), fgHex, bold, underline));
            buffer.Clear();
        }

        var i = 0;
        while (i < input.Length)
        {
            var c = input[i];
            if (c == '\x1b' && i + 1 < input.Length && input[i + 1] == '[')
            {
                var end = i + 2;
                while (end < input.Length && input[end] is (>= '0' and <= '9') or ';')
                {
                    end++;
                }

                if (end < input.Length)
                {
                    var terminator = input[end];
                    if (terminator == 'm')
                    {
                        Flush();
                        var codes = input.Substring(i + 2, end - (i + 2));
                        ApplySgr(codes, ref fgHex, ref bold, ref underline);
                    }

                    i = end + 1;
                    continue;
                }
            }

            buffer.Append(c);
            i++;
        }

        Flush();
        return segments;
    }

    private static void ApplySgr(string codeString, ref string? fgHex, ref bool bold, ref bool underline)
    {
        if (string.IsNullOrEmpty(codeString))
        {
            fgHex = null;
            bold = false;
            underline = false;
            return;
        }

        var parts = codeString.Split(';');
        for (var idx = 0; idx < parts.Length; idx++)
        {
            if (!int.TryParse(parts[idx], out var code))
            {
                continue;
            }

            switch (code)
            {
                case 0:
                    fgHex = null;
                    bold = false;
                    underline = false;
                    break;
                case 1:
                    bold = true;
                    break;
                case 4:
                    underline = true;
                    break;
                case 22:
                    bold = false;
                    break;
                case 24:
                    underline = false;
                    break;
                case 39:
                    fgHex = null;
                    break;
                case >= 30 and <= 37:
                    fgHex = StandardPalette[code - 30];
                    break;
                case >= 90 and <= 97:
                    fgHex = StandardPalette[code - 90 + 8];
                    break;
                case 38 when idx + 2 < parts.Length && parts[idx + 1] == "5" && int.TryParse(parts[idx + 2], out var colorIndex):
                    fgHex = Xterm256ToHex(colorIndex);
                    idx += 2;
                    break;
                case 38 when idx + 4 < parts.Length && parts[idx + 1] == "2"
                    && int.TryParse(parts[idx + 2], out var r)
                    && int.TryParse(parts[idx + 3], out var g)
                    && int.TryParse(parts[idx + 4], out var b):
                    fgHex = $"#{Math.Clamp(r, 0, 255):X2}{Math.Clamp(g, 0, 255):X2}{Math.Clamp(b, 0, 255):X2}";
                    idx += 4;
                    break;
            }
        }
    }

    private static string Xterm256ToHex(int index)
    {
        if (index is >= 0 and < 16)
        {
            return StandardPalette[index];
        }

        if (index is >= 16 and <= 231)
        {
            var v = index - 16;
            var r = (v / 36) % 6;
            var g = (v / 6) % 6;
            var b = v % 6;
            static int Level(int n) => n == 0 ? 0 : 55 + n * 40;
            return $"#{Level(r):X2}{Level(g):X2}{Level(b):X2}";
        }

        if (index is >= 232 and <= 255)
        {
            var gray = 8 + (index - 232) * 10;
            return $"#{gray:X2}{gray:X2}{gray:X2}";
        }

        return StandardPalette[7];
    }
}
