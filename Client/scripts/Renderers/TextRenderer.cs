using System.Text;
using System.Text.RegularExpressions;

namespace Client;

static class TextRenderer
{
    private static readonly Regex AnsiCode = new(@"\x1B\[[0-?]*[ -/]*[@-~]", RegexOptions.Compiled);
    public static void Write(string text) => Console.Write(text);
    public static void WriteLine(string text = "") => Console.WriteLine(text);

    // 보이는 화면과 위로 스크롤되는 이전 출력까지 지운다.
    // Console.Clear()만 쓰면 터미널의 스크롤 기록에 이전 화면이 남는다.
    public static void Clear()
    {
        Console.Clear();
        Console.Write("\x1b[3J");
    }

    // 창 밖으로 나가는 부분은 잘라서 쓴다. 창이 좁거나 낮아도 커서 위치 예외로 클라이언트가 죽지 않는다.
    // 마지막 열에 쓰면 터미널이 줄을 넘기거나 화면을 올리므로 마지막 열 앞까지만 쓴다.
    public static void At(int x, int y, string text)
    {
        int width = Console.BufferWidth, height = Console.BufferHeight;
        int left = Math.Max(0, x);
        int columns = width - 1 - left;
        if (y < 0 || y >= height || columns <= 0) return;
        Console.SetCursorPosition(left, y);
        Write(Clip(text, left - x, columns));
    }

    // 앞의 skip칸을 건너뛰고 columns칸까지만 남긴다. 색상 코드는 칸을 차지하지 않으므로 모두 남긴다.
    public static string Clip(string text, int skip, int columns)
    {
        if (skip <= 0 && DisplayWidth(text) <= columns) return text;
        var result = new StringBuilder();
        int column = 0;
        for (int i = 0; i < text.Length;)
        {
            if (text[i] == '\x1b' && AnsiCode.Match(text, i) is { Success: true } code && code.Index == i)
            {
                result.Append(code.Value);
                i += code.Length;
                continue;
            }
            Rune.DecodeFromUtf16(text.AsSpan(i), out Rune rune, out int consumed);
            int size = Width(rune);
            int start = Math.Max(column, skip), end = Math.Min(column + size, skip + columns);
            if (start == column && end == column + size)
                result.Append(rune.ToString());
            else if (end > start)
                result.Append(' ', end - start);   // 경계에 걸친 전각 문자는 보이는 칸만큼 공백으로 채운다.
            column += size;
            i += consumed;
        }
        return result.ToString();
    }

    // 마지막 글자의 받침 유무에 따라 조사를 고른다. 예: Josa("이상해씨", "이", "가") → "가"
    public static string Josa(string word, string afterFinal, string afterVowel)
    {
        char last = word[^1];
        bool hasFinal = last is >= '가' and <= '힣' && (last - '가') % 28 != 0;
        return hasFinal ? afterFinal : afterVowel;
    }

    // 터미널에 표시되는 칸 수. 한글 등 전각 문자는 두 칸이다.
    public static int DisplayWidth(string text) => AnsiCode.Replace(text, "").EnumerateRunes().Sum(Width);

    // 한글 등 전각 문자는 두 칸으로 계산한다.
    public static string FitToWidth(string text, int width)
    {
        if (width <= 0) return "";
        int total = text.EnumerateRunes().Sum(Width);
        if (total <= width) return text + new string(' ', width - total);
        var result = new StringBuilder();
        int used = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            int size = Width(rune);
            if (used + size > width - 1) break;
            result.Append(rune);
            used += size;
        }
        return result.Append('…').Append(' ', width - used - 1).ToString();
    }

    private static int Width(Rune rune) => rune.Value is >= 0x1100 and <= 0x11FF
        or >= 0x2E80 and <= 0xA4CF or >= 0xAC00 and <= 0xD7AF
        or >= 0xF900 and <= 0xFAFF or >= 0xFF01 and <= 0xFF60 ? 2 : 1;
}
