using Pokemon.Protocol;

namespace Client;

// 전투 화면의 상자들(정보 상자, 기록 창, 명령 창). 상자 한 줄의 너비는 ANSI 색상 코드와 관계없이 터미널 칸 수로 맞춘다.
static class BattlePanelRenderer
{
    public const int Width = 48;
    public const int HealthBarWidth = 20;
    public const int Level = 50;          // 서버 BattlePokemon.Level과 같다. 모든 포켓몬이 레벨 50이다.
    private const int ContentWidth = Width - 4;
    private const string AliveColor = "#E8E8E8", FaintedColor = "#5A6570";

    // 2:2 화면 등에서 쓰는 HP 상자(이름 + HP 두 줄). percent: 상대 포켓몬은 실제 HP 대신 남은 비율(%)만 보여 준다.
    public static string[] Pokemon(PokemonView pokemon, bool percent = false) =>
        Box([Markers(pokemon) + pokemon.Name + Status(pokemon), HpLine(pokemon, percent)]);

    // 대각선 배치의 정보 상자(5줄): 이름·상태이상·레벨·남은 포켓몬(●●○), HP 막대, 능력치 변화
    public static string[] InfoBox(PokemonView pokemon, string title, bool percent, int alive, int teamSize)
    {
        string balls = TypeColorRenderer.Colorize(new string('●', Math.Clamp(alive, 0, teamSize)), AliveColor) +
            TypeColorRenderer.Colorize(new string('○', Math.Max(0, teamSize - alive)), FaintedColor);
        string left = Markers(pokemon) + pokemon.Name + Status(pokemon) + $"  Lv.{Level}";
        int room = ContentWidth - teamSize - 1;
        string nameLine = TextRenderer.FitToWidth(left, room) + " " + balls;
        string changes = pokemon.StatChanges is { Length: > 0 } list
            ? string.Join("  ", list.Select(StatusColorRenderer.FormatStatChange)) : "";
        return Box([nameLine, HpLine(pokemon, percent), changes], title);
    }

    // 정보 상자 바로 아래 줄: 그 편에 걸린 효과(리플렉터·스텔스록 등). 효과가 없으면 빈칸으로 덮어 지난 내용을 지운다.
    public static string SideEffects(string[]? effects) =>
        TextRenderer.FitToWidth(string.Join("  ", effects ?? []), Width);

    private static string Markers(PokemonView pokemon) =>
        string.Concat(pokemon.Types.Select(type => TypeColorRenderer.Colorize("■", type.ColorRgb) + " "));

    private static string Status(PokemonView pokemon) =>
        pokemon.Status == null ? "" : " " + StatusColorRenderer.FormatStatus(pokemon.Status);

    private static string HpLine(PokemonView pokemon, bool percent)
    {
        int filled = pokemon.MaxHp <= 0 ? 0 : (int)Math.Ceiling(
            (double)Math.Clamp(pokemon.CurrentHp, 0, pokemon.MaxHp) * HealthBarWidth / pokemon.MaxHp);
        string color = (long)pokemon.CurrentHp * 5 <= pokemon.MaxHp ? "#FF5A5A"
            : (long)pokemon.CurrentHp * 2 <= pokemon.MaxHp ? "#FF9F43" : "#4CD964";
        string bar = TypeColorRenderer.Colorize(new string('█', filled), color) +
            TypeColorRenderer.Colorize(new string('░', HealthBarWidth - filled), "#46515C");
        string amount = percent ? $"{HpPercent(pokemon)}%" : $"{Math.Max(0, pokemon.CurrentHp)}/{pokemon.MaxHp}";
        return $"HP [{bar}] {amount}";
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
        return Box(lines, $"기록 ({InGameState.HistoryCommand}: 전체 보기)", width);
    }

    // 명령 창에 보일 것. Menu는 InGameState의 입력 단계 이름(Main, Fight, MegaEvolution, Switch, ForcedSwitch,
    // MoveSwitch, Surrender, Waiting)이고, Busy는 연출 중에 보일 안내다(그때는 입력을 받지 않는다).
    // MoveEffectiveness: 기술마다 지금 상대에게 쓸 때의 상성 배율(변화기는 null)
    public sealed record Command(string Menu, IReadOnlyList<int>? SwitchList, bool ShowBack,
        MegaFormView? SelectedMegaForm, string? Busy, double?[]? MoveEffectiveness = null);

    public static string[] CommandWindow(BattleView battle, Command command, int width)
    {
        int content = width - 4;
        TeamMemberView active = battle.Team[battle.Active];
        MegaFormView[] megaForms = battle.MegaForms ?? [];
        string Pair(string left, string right) => TextRenderer.FitToWidth(left, content / 2) + right;

        if (command.Busy != null)
            return Box([command.Busy, "", ""], "진행 중", width);
        if (command.SwitchList != null)
        {
            var lines = command.SwitchList.Select((slot, index) =>
            {
                PokemonView pokemon = battle.Team[slot].Pokemon;
                return $"{index + 1} {pokemon.Name}{Status(pokemon)}  HP {pokemon.CurrentHp}/{pokemon.MaxHp}";
            }).Take(2).ToList();
            while (lines.Count < 2) lines.Add("");
            lines.Add(command.ShowBack ? "0 취소" : "");
            return Box(lines, command.ShowBack ? "교체" : "교체할 포켓몬", width);
        }
        switch (command.Menu)
        {
            case "Fight":
            {
                string[] cells = active.Moves.Select((move, index) => MoveCell(move, index + 1, content / 2 - 1,
                    command.MoveEffectiveness is { } list && index < list.Length ? list[index] : null)).ToArray();
                string Cell(int index) => index < cells.Length ? cells[index] : "";
                string mega = megaForms.Length == 0 ? ""
                    : command.SelectedMegaForm == null ? "5 메가진화" : $"5 메가진화 예약 ({command.SelectedMegaForm.Name})";
                string title = active.Moves.Length > 0 && active.Moves.All(move => move.Pp == 0 || move.BlockedByGravity)
                    ? "기술 (고르면 발버둥)" : "기술 · ×는 상대에게 쓸 때의 상성";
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
                return Box(["항복하면 패배합니다.", "", Pair("1 항복", "0 뒤로")], "항복", width);
            case "Main":
                return Box([Pair("1 싸운다", "2 교체"), Pair("3 항복", ""), ""], "행동", width);
            default:
                return Box(["상대방의 행동을 기다리고 있습니다.", "", "3 항복"], "대기", width);
        }
    }

    // 기술 칸: 번호, 타입 표식, 이름, PP, 상성(×2 초록, ×0.5 주황, ×0 회색). 이름이 길면 줄인다.
    private const int EffectivenessWidth = 5;   // "×0.25"
    private static string MoveCell(MoveView move, int number, int width, double? effectiveness)
    {
        string usage = move.Pp is int pp && move.MaxPp is int maxPp ? $"{pp}/{maxPp}" : "";
        string name = move.Name + (move.BlockedByGravity ? "(중력)" : "");
        string head = $"{number} " + TypeColorRenderer.Colorize("■", move.Type.ColorRgb) + " ";
        int nameWidth = Math.Max(4, width - 4 - 5 - 1 - EffectivenessWidth - 1);
        return head + TextRenderer.FitToWidth(name, nameWidth) + " " + usage.PadLeft(5) + " " + EffectivenessLabel(effectiveness);
    }

    private static string EffectivenessLabel(double? multiplier) => multiplier switch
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
        string top = title == null ? border
            : "+- " + title + " " + new string('-', Math.Max(0, width - TextRenderer.DisplayWidth(title) - 5)) + "+";
        return new[] { top }.Concat(lines.Select(line => "| " + TextRenderer.FitToWidth(line, content) + " |"))
            .Append(border).ToArray();
    }
}
