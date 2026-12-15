using System.Text;

namespace Rbs.Infrastructure.Rendering;

/// <summary>Minimal ESC/POS writer for 80 mm (48 columns) and 58 mm (32 columns) thermal printers.</summary>
public sealed class EscPos(int columns = 48)
{
    private readonly MemoryStream _buffer = new();
    public int Columns { get; } = columns;

    public EscPos Init() => Raw(0x1B, 0x40);
    public EscPos Center() => Raw(0x1B, 0x61, 1);
    public EscPos Left() => Raw(0x1B, 0x61, 0);
    public EscPos Bold(bool on) => Raw(0x1B, 0x45, (byte)(on ? 1 : 0));
    public EscPos Large(bool on) => Raw(0x1D, 0x21, (byte)(on ? 0x11 : 0x00));
    public EscPos Cut() => Feed(3).Raw(0x1D, 0x56, 0x42, 0x00);
    public EscPos Feed(int lines) => Raw(0x1B, 0x64, (byte)lines);

    public EscPos Line(string text = "")
    {
        var bytes = Encoding.ASCII.GetBytes(Ascii(text) + "\n");
        _buffer.Write(bytes);
        return this;
    }

    public EscPos Rule(char c = '-') => Line(new string(c, Columns));

    /// <summary>Left text and right-aligned value on one line, wrapping the left text when needed.</summary>
    public EscPos Pair(string left, string right)
    {
        var room = Columns - right.Length - 1;
        if (left.Length > room)
        {
            Line(left[..Math.Min(left.Length, Columns)]);
            left = "";
        }
        return Line(left.PadRight(Columns - right.Length) + right);
    }

    public byte[] ToArray() => _buffer.ToArray();

    private EscPos Raw(params byte[] bytes)
    {
        _buffer.Write(bytes);
        return this;
    }

    /// <summary>Printers without a Devanagari code page print ASCII; anything else becomes '?'.</summary>
    private static string Ascii(string s) => new(s.Select(ch => ch is >= ' ' and <= '~' ? ch : '?').ToArray());
}
