using System.Text;
using System.Text.RegularExpressions;
using Pokemon.Protocol;

namespace Client;

static class PokemonRenderer
{
    private static readonly Regex AnsiCode = new(@"\x1B\[[0-?]*[ -/]*[@-~]", RegexOptions.Compiled);

    // 그림이 없는 포켓몬(899번 이후 등)에 쓰는 물음표 그림
    private static readonly string[] Placeholder =
    [
        "  ??????  ",
        " ??    ?? ",
        "      ??  ",
        "     ??   ",
        "    ??    ",
        "          ",
        "    ??    ",
    ];

    public static string[] Load(PokemonView pokemon, int maxRows, int maxColumns, bool flip, bool fitWidth = false) =>
        Load(pokemon.Appearance?.PokemonId ?? pokemon.PokemonId, pokemon.Appearance?.SpeciesId ?? pokemon.SpeciesId,
            maxRows, maxColumns, flip, fitWidth);

    // 폼 번호의 그림 → 같은 종(전국도감 번호)의 그림 → 물음표 순으로 찾는다.
    public static string[] Load(int pokemonId, int speciesId, int maxRows, int maxColumns, bool flip, bool fitWidth = false)
    {
        string? path = new[] { pokemonId, speciesId }
            .Select(id => Path.Combine(AppContext.BaseDirectory, "resources", "pokemon_scripts", $"{id:D4}.txt"))
            .FirstOrDefault(File.Exists);
        if (path == null)
            return Placeholder.Take(maxRows).Select(line => line[..Math.Min(line.Length, maxColumns)]).ToArray();
        string[] source = File.ReadAllLines(path, Encoding.UTF8);
        int sourceRows = source.Length;
        while (sourceRows > 1 && string.IsNullOrWhiteSpace(AnsiCode.Replace(source[sourceRows - 1], "")))
            sourceRows--;
        // 원본은 줄바꿈 뒤에도 색상을 유지한다. 축소로 생략되는 줄의 색상 변경도 먼저 해석한다.
        var sourceCells = ParseLines(source);
        if (fitWidth)
            return FitSprite(sourceCells, sourceRows, maxRows, maxColumns, flip);
        int count = Math.Min(sourceRows, maxRows);
        var lines = new string[count];
        for (int row = 0; row < count; row++)
        {
            int index = count == 1 ? 0 : (int)Math.Round((double)row * (sourceRows - 1) / (count - 1));
            List<(string Ansi, char Character)> cells = sourceCells[index];
            if (flip) cells.Reverse();
            var line = new StringBuilder();
            foreach (var cell in cells.Take(maxColumns))
                line.Append(cell.Ansi).Append(flip ? Mirror(cell.Character) : cell.Character);
            lines[row] = line.Append("\x1b[0m").ToString();
        }
        return lines;
    }

    private static string[] FitSprite(List<(string Ansi, char Character)>[] source, int sourceRows,
        int maxRows, int maxColumns, bool flip)
    {
        int left = int.MaxValue, right = -1;
        foreach (var row in source.Take(sourceRows))
            for (int column = 0; column < row.Count; column++)
            {
                if (row[column].Character == ' ') continue;
                left = Math.Min(left, column);
                right = Math.Max(right, column);
            }
        if (right < left) return [""];

        int sourceWidth = right - left + 1;
        double scale = Math.Min(1, Math.Min((double)maxRows / sourceRows, (double)maxColumns / sourceWidth));
        int rows = Math.Max(1, (int)Math.Round(sourceRows * scale));
        int columns = Math.Max(1, (int)Math.Round(sourceWidth * scale));
        var lines = new string[rows];
        for (int y = 0; y < rows; y++)
        {
            var row = source[(int)((y + 0.5) * sourceRows / rows)];
            var line = new StringBuilder();
            for (int x = 0; x < columns; x++)
            {
                int offset = (int)((x + 0.5) * sourceWidth / columns);
                int column = flip ? right - offset : left + offset;
                if (column >= row.Count) line.Append(' ');
                else line.Append(row[column].Ansi).Append(flip ? Mirror(row[column].Character) : row[column].Character);
            }
            lines[y] = line.Append("\x1b[0m").ToString();
        }
        return lines;
    }

    public static void Draw(string[] lines, int x, int y, bool flash = false)
    {
        for (int row = 0; row < lines.Length; row++)
        {
            Console.SetCursorPosition(x, y + row);
            Console.Write(flash ? Blank(lines[row]) : lines[row]);
            Console.Write("\x1b[0m");
        }
    }

    public static void DrawCell(string[] lines, int x, int y, int row, int column, bool flash = false)
    {
        Console.SetCursorPosition(x, y);
        // 숨김 프레임에서는 공격 이미지 아래의 포켓몬 픽셀도 다시 나타나지 않게 한다.
        if (flash)
        {
            Console.Write("\x1b[0m ");
            return;
        }
        if (row < 0 || row >= lines.Length)
        {
            Console.Write(' ');
            return;
        }

        List<(string Ansi, char Character)> cells = Parse(lines[row]);
        if (column < 0 || column >= cells.Count)
        {
            Console.Write(' ');
            return;
        }
        var cell = cells[column];
        Console.Write(cell.Ansi);
        Console.Write(cell.Character);
        Console.Write("\x1b[0m");
    }

    public static (int MinX, int MaxX) GetHorizontalBounds(string[] lines)
    {
        int minX = int.MaxValue, maxX = -1;
        foreach (string line in lines)
        {
            List<(string Ansi, char Character)> cells = Parse(line);
            for (int column = 0; column < cells.Count; column++)
                if (cells[column].Character != ' ')
                {
                    minX = Math.Min(minX, column);
                    maxX = Math.Max(maxX, column);
                }
        }
        return maxX < 0 ? (0, 0) : (minX, maxX);
    }

    // ANSI 코드를 제외한 실제 글자 수만큼 공백을 써서 포켓몬을 지운다.
    private static string Blank(string line) => "\x1b[0m" + new string(' ', Parse(line).Count);

    internal static List<(string Ansi, char Character)> Parse(string line)
    {
        string ansi = "\x1b[0m";
        return Parse(line, ref ansi);
    }

    internal static List<(string Ansi, char Character)>[] ParseLines(IEnumerable<string> lines)
    {
        string ansi = "\x1b[0m";
        var rows = new List<List<(string Ansi, char Character)>>();
        foreach (string line in lines)
            rows.Add(Parse(line, ref ansi));
        return rows.ToArray();
    }

    private static List<(string Ansi, char Character)> Parse(string line, ref string ansi)
    {
        var cells = new List<(string, char)>();
        for (int index = 0; index < line.Length;)
        {
            if (line[index] == '\x1b')
            {
                Match match = AnsiCode.Match(line, index);
                if (match.Success && match.Index == index)
                {
                    ansi = match.Value;
                    index += match.Length;
                    continue;
                }
            }
            cells.Add((ansi, line[index++]));
        }
        return cells;
    }

    private static char Mirror(char c) => c switch
    {
        '▌' => '▐', '▐' => '▌', '▖' => '▗', '▗' => '▖',
        '▘' => '▝', '▝' => '▘', '◢' => '◣', '◣' => '◢',
        '◤' => '◥', '◥' => '◤', '<' => '>', '>' => '<',
        '(' => ')', ')' => '(', '[' => ']', ']' => '[', '{' => '}', '}' => '{',
        _ => c
    };
}
