using Pokemon.Protocol;

namespace Client;

// 전투 화면의 상자들(정보 상자, 기록 창, 명령 창). 상자 한 줄의 너비는 ANSI 색상 코드와 관계없이 터미널 칸 수로 맞춘다.
static class BattlePanelRenderer
{
    public const int Width = 48;
    public const int HealthBarWidth = 20;
    public const int Level = 50;          // 서버 BattlePokemon.Level과 같다. 모든 포켓몬이 레벨 50이다.
    private const string AliveColor = "#E8E8E8", FaintedColor = "#5A6570";

    // 대각선 배치의 정보 상자(5줄): 이름·상태이상·레벨·남은 포켓몬(●●○), HP 막대, 능력치 변화
    public static string[] InfoBox(PokemonView? pokemon, string title, bool percent, int alive, int teamSize, int width = Width)
    {
        if (pokemon == null) return Box(["빈 자리", "", ""], title, width);
        int content = width - 4;
        string balls = TypeColorRenderer.Colorize(new string('●', Math.Clamp(alive, 0, teamSize)), AliveColor) +
            TypeColorRenderer.Colorize(new string('○', Math.Max(0, teamSize - alive)), FaintedColor);
        bool compact = width < Width;
        string left = Markers(pokemon) + pokemon.Name + (compact ? "" : Status(pokemon) + $"  Lv.{Level}");
        int room = content - teamSize - 1;
        if (compact && TextRenderer.DisplayWidth(left) > room) left = pokemon.Name;
        string nameLine = compact && TextRenderer.DisplayWidth(left) > room
            ? left : TextRenderer.FitToWidth(left, room) + " " + balls;
        string changes = pokemon.StatChanges is { Length: > 0 } list
            ? string.Join("  ", list.Select(StatusColorRenderer.FormatStatChange)) : "";
        if (compact && pokemon.Status != null) changes = Status(pokemon).TrimStart() + "  " + changes;
        return Box([nameLine, HpLine(pokemon, percent, content), changes], title, width);
    }

    // 정보 상자 바로 아래 줄: 그 편에 걸린 효과(리플렉터·스텔스록 등). 효과가 없으면 빈칸으로 덮어 지난 내용을 지운다.
    public static string SideEffects(string[]? effects, int width = Width) =>
        TextRenderer.FitToWidth(string.Join("  ", effects ?? []), width);

    private static string Markers(PokemonView pokemon) =>
        string.Concat(pokemon.Types.Select(type => TypeColorRenderer.Colorize("■", type.ColorRgb) + " "));

    private static string Status(PokemonView pokemon) =>
        pokemon.Status == null ? "" : " " + StatusColorRenderer.FormatStatus(pokemon.Status);

    private static string HpLine(PokemonView pokemon, bool percent, int width)
    {
        string amount = percent ? $"{HpPercent(pokemon)}%" : $"{Math.Max(0, pokemon.CurrentHp)}/{pokemon.MaxHp}";
        int amountWidth = percent ? 4 : pokemon.MaxHp.ToString().Length * 2 + 1;
        bool showLabel = width >= amountWidth + 9;
        int barWidth = Math.Clamp(width - (showLabel ? 6 : 3) - amountWidth, 1, HealthBarWidth);
        int filled = pokemon.MaxHp <= 0 ? 0 : (int)Math.Ceiling(
            (double)Math.Clamp(pokemon.CurrentHp, 0, pokemon.MaxHp) * barWidth / pokemon.MaxHp);
        string color = (long)pokemon.CurrentHp * 5 <= pokemon.MaxHp ? "#FF5A5A"
            : (long)pokemon.CurrentHp * 2 <= pokemon.MaxHp ? "#FF9F43" : "#4CD964";
        string bar = TypeColorRenderer.Colorize(new string('█', filled), color) +
            TypeColorRenderer.Colorize(new string('░', barWidth - filled), "#46515C");
        return (showLabel ? "HP " : "") + $"[{bar}] {amount}";
    }

    // 반올림하되, 조금이라도 남았으면 0%로, 조금이라도 깎였으면 100%로 보이지 않게 한다.
    public static int HpPercent(PokemonView pokemon)
    {
        if (pokemon.MaxHp <= 0 || pokemon.CurrentHp <= 0) return 0;
        if (pokemon.CurrentHp >= pokemon.MaxHp) return 100;
        return Math.Clamp((int)Math.Round(pokemon.CurrentHp * 100.0 / pokemon.MaxHp), 1, 99);
    }

    // 기록 창: 최근 기록 몇 줄. 가장 최근 줄이 맨 아래에 오고, 그 전 줄들은 흐리게 보인다.
    private const string OlderLogColor = "#8A939B";
    // sides: 기록 줄마다 우리 편(true)·상대 편(false)·그 밖(null). 최근 줄은 밝게, 지난 줄은 어둡게 칠한다.
    public static string[] LogWindow(IReadOnlyList<string> log, IReadOnlyList<bool?> sides, int width)
    {
        int rows = BattleLayout.WindowHeight - 2;
        int skip = Math.Max(0, log.Count - rows);
        var lines = log.Skip(skip).Select((line, index) =>
        {
            bool latest = skip + index == log.Count - 1;
            bool? mine = skip + index < sides.Count ? sides[skip + index] : null;
            return BattleLogColor.Paint(latest ? line : TextRenderer.FitToWidth(line, width - 4), mine,
                older: !latest, neutralColor: latest ? null : OlderLogColor);
        }).ToList();
        while (lines.Count < rows) lines.Insert(0, "");
        string title = $"기록 ({InGameState.HistoryCommand}: 전체 보기)";
        if (TextRenderer.DisplayWidth(title) > width - 5) title = $"기록 ({InGameState.HistoryCommand})";
        return Box(lines, title, width);
    }

    // 명령 창에 보일 것. Menu는 InGameState의 입력 단계 이름(Main, Fight, MegaEvolution, Switch, ForcedSwitch,
    // MoveSwitch, Surrender, Waiting)이고, Busy는 연출 중에 보일 안내다(그때는 입력을 받지 않는다).
    // MoveEffectiveness: 기술마다 지금 상대에게 쓸 때의 상성 배율(변화기는 null)
    public sealed record Command(string Menu, IReadOnlyList<int>? SwitchList, bool ShowBack,
        MegaFormView? SelectedMegaForm, string? Busy, double?[]? MoveEffectiveness = null,
        string[]? Targets = null, bool IsDouble = false, string[]? MoveTargets = null);

    public static string[] CommandWindow(TeamMemberView[] team, int? activeIndex, MegaFormView[]? forms, Command command, int width)
    {
        int content = width - 4;
        MoveView[] moves = activeIndex is int index ? team[index].Moves : [];
        MegaFormView[] megaForms = forms ?? [];
        string Pair(string left, string right) => TextRenderer.FitToWidth(left, content / 2) + right;

        if (command.Busy != null)
            return Box([command.Busy, "", ""], "진행 중", width);
        if (command.SwitchList != null)
        {
            var lines = command.SwitchList.Select((slot, choice) =>
            {
                PokemonView pokemon = team[slot].Pokemon;
                return $"{(command.IsDouble ? slot : choice) + 1} {pokemon.Name}{Status(pokemon)}  HP {pokemon.CurrentHp}/{pokemon.MaxHp}";
            }).Take(2).ToList();
            while (lines.Count < 2) lines.Add("");
            lines.Add(command.ShowBack ? "0 취소" : "");
            return Box(lines, command.ShowBack ? "교체" : "교체할 포켓몬", width);
        }
        switch (command.Menu)
        {
            case "Target":
                return Box((command.Targets ?? []).Concat(Enumerable.Repeat("", 3)).Take(3).ToArray(), "대상 선택", width);
            case "Fight":
            {
                string[] cells = moves.Select((move, choice) => MoveCell(move, choice + 1, content / 2 - 1,
                    command.IsDouble ? TargetLabel(command.MoveTargets?.ElementAtOrDefault(choice))
                        : EffectivenessLabel(command.MoveEffectiveness?.ElementAtOrDefault(choice)))).ToArray();
                string Cell(int index) => index < cells.Length ? cells[index] : "";
                string mega = megaForms.Length == 0 ? ""
                    : command.SelectedMegaForm == null ? "5 메가진화" : $"5 메가진화 예약 ({command.SelectedMegaForm.Name})";
                string title = moves.Length > 0 && moves.All(move => move.Pp == 0 || move.BlockedByGravity)
                    ? "기술 (고르면 발버둥)" : command.IsDouble ? "기술" : "기술 · ×는 상대에게 쓸 때의 상성";
                return Box([Pair(Cell(0), Cell(1)), Pair(Cell(2), Cell(3)), Pair(mega, "0 취소")], title, width);
            }
            case "MegaEvolution":
            {
                var lines = megaForms.Select((form, index) => $"{index + 1} {form.Name}").Take(2).ToList();
                while (lines.Count < 2) lines.Add("");
                lines.Add("0 뒤로");
                return Box(lines, "메가진화", width);
            }
            case "Surrender":
                return Box([command.IsDouble ? "항복하면 우리 편이 패배합니다." : "항복하면 패배합니다.",
                    "", Pair("1 항복", "0 뒤로")], "항복", width);
            case "Main":
                return Box([Pair("1 싸운다", "2 교체"), Pair("3 항복", ""), ""], "행동", width);
            case "Out":
                return Box(["팀원의 전투를 지켜봅니다.", "", "3 항복"], "관전", width);
            default:
                return Box([command.IsDouble ? "팀원과 상대의 행동을 기다리고 있습니다." : "상대방의 행동을 기다리고 있습니다.",
                    "", "3 항복"], "대기", width);
        }
    }

    // 기술 칸: 번호, 타입 표식, 이름, PP, 상성(×2 초록, ×0.5 주황, ×0 회색). 이름이 길면 줄인다.
    private const int EffectivenessWidth = 5;   // "×0.25"
    private static string MoveCell(MoveView move, int number, int width, string detail)
    {
        string usage = move.Pp is int pp && move.MaxPp is int maxPp ? $"{pp}/{maxPp}" : "";
        string name = move.Name + (move.BlockedByGravity ? "(중력)" : "");
        string head = $"{number} " + TypeColorRenderer.Colorize("■", move.Type.ColorRgb) + " ";
        int detailWidth = Math.Max(EffectivenessWidth, TextRenderer.DisplayWidth(detail));
        int nameWidth = Math.Max(4, width - 4 - 5 - 1 - detailWidth - 1);
        return head + TextRenderer.FitToWidth(name, nameWidth) + " " + usage.PadLeft(5) + " " + detail;
    }

    private static string TargetLabel(string? target) => target switch
    {
        "all-opponents" => "적 전체",
        "all-other-pokemon" => "주변",
        "random-opponent" => "무작위",
        "user" => "자신",
        "users-field" or "user-and-allies" or "ally" => "아군",
        "entire-field" or "opponents-field" => "필드",
        _ => ""
    };

    internal static string EffectivenessLabel(double? multiplier) => multiplier switch
    {
        null or 1 => "",
        0 => TypeColorRenderer.Colorize("×0", "#8A939B"),
        > 1 => TypeColorRenderer.Colorize($"×{multiplier:0.##}", "#4CD964"),
        _ => TypeColorRenderer.Colorize($"×{multiplier:0.##}", "#FF9F43")
    };

    public static void Draw(IReadOnlyList<string> lines, int x, int y)
    {
        for (int row = 0; row < lines.Count; row++)
            TextRenderer.At(x, y + row, lines[row]);
    }

    // 상자 그리기. 줄이 상자보다 길면 잘라서 테두리가 어긋나지 않게 한다.
    private static string[] Box(IReadOnlyList<string> lines, string? title = null, int width = Width)
    {
        int content = width - 4;
        string border = "+" + new string('-', width - 2) + "+";
        if (title != null && TextRenderer.DisplayWidth(title) > width - 5)
            title = TextRenderer.FitToWidth(title, width - 5);
        string top = title == null ? border
            : "+- " + title + " " + new string('-', Math.Max(0, width - TextRenderer.DisplayWidth(title) - 5)) + "+";
        return new[] { top }.Concat(lines.Select(line => "| " + TextRenderer.FitToWidth(line, content) + " |"))
            .Append(border).ToArray();
    }
}
