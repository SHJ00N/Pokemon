using Pokemon.Protocol;

namespace Client;

// 상자 한 줄의 너비는 ANSI 색상 코드와 관계없이 터미널 칸 수로 맞춘다.
static class BattlePanelRenderer
{
    public const int Width = 48;
    public const int HealthBarWidth = 20;
    private const int ContentWidth = Width - 4;

    // percent: 상대 포켓몬은 실제 HP 대신 남은 비율(%)만 보여 준다.
    public static string[] Pokemon(PokemonView pokemon, bool percent = false)
    {
        string markers = string.Concat(pokemon.Types.Select(type =>
            TypeColorRenderer.Colorize("■", type.ColorRgb) + " "));
        string status = pokemon.Status == null ? "" : " " + StatusColorRenderer.FormatStatus(pokemon.Status);
        int filled = pokemon.MaxHp <= 0 ? 0 : (int)Math.Ceiling(
            (double)Math.Clamp(pokemon.CurrentHp, 0, pokemon.MaxHp) * HealthBarWidth / pokemon.MaxHp);
        string color = (long)pokemon.CurrentHp * 5 <= pokemon.MaxHp ? "#FF5A5A"
            : (long)pokemon.CurrentHp * 2 <= pokemon.MaxHp ? "#FF9F43" : "#4CD964";
        string bar = TypeColorRenderer.Colorize(new string('█', filled), color) +
            TypeColorRenderer.Colorize(new string('░', HealthBarWidth - filled), "#46515C");
        string amount = percent ? $"{HpPercent(pokemon)}%" : $"{pokemon.CurrentHp}/{pokemon.MaxHp}";
        return Box([markers + pokemon.Name + status, $"HP [{bar}] {amount}"]);
    }

    // 반올림하되, 조금이라도 남았으면 0%로, 조금이라도 깎였으면 100%로 보이지 않게 한다.
    public static int HpPercent(PokemonView pokemon)
    {
        if (pokemon.MaxHp <= 0 || pokemon.CurrentHp <= 0) return 0;
        if (pokemon.CurrentHp >= pokemon.MaxHp) return 100;
        return Math.Clamp((int)Math.Round(pokemon.CurrentHp * 100.0 / pokemon.MaxHp), 1, 99);
    }

    public static string[] Moves(IReadOnlyList<MoveView> moves, bool showMega, MegaFormView? selectedMegaForm)
    {
        var lines = moves.Select((move, index) =>
        {
            string name = $"{index + 1}. " + TypeColorRenderer.Colorize("■", move.Type.ColorRgb) + " " + move.Name;
            if (move.BlockedByGravity)
                name += " (중력 제한)";
            if (move.Pp is not int pp || move.MaxPp is not int maxPp)
                return name;
            string usage = $"PP {pp}/{maxPp}";
            int padding = Math.Max(1, ContentWidth - TextRenderer.DisplayWidth(name) - usage.Length);
            return name + new string(' ', padding) + usage;
        }).ToList();
        if (showMega)
            lines.Add(selectedMegaForm == null ? "5. 메가진화" : $"5. 메가진화 예약 ({selectedMegaForm.Name})");
        return Box(lines, moves.Count > 0 && moves.All(move => move.Pp == 0 || move.BlockedByGravity)
            ? "기술 (선택 시 발버둥)" : "기술");
    }

    public static string[] Switches(BattleView battle, IReadOnlyList<int> candidates, bool showBack)
    {
        var lines = candidates.Select((slot, index) =>
        {
            PokemonView pokemon = battle.Team[slot].Pokemon;
            string status = pokemon.Status == null ? "" : " " + StatusColorRenderer.FormatStatus(pokemon.Status);
            return $"{index + 1}. {pokemon.Name}{status}  HP {pokemon.CurrentHp}/{pokemon.MaxHp}";
        }).ToArray();
        return Box(lines, showBack ? "교체" : "교체할 포켓몬");
    }

    public static string[] StatChanges(PokemonView pokemon) => pokemon.StatChanges is { Length: > 0 } changes
        ? new[] { "능력치 변화" }.Concat(changes.Select(StatusColorRenderer.FormatStatChange)).ToArray() : [];

    public readonly record struct Panel(int X, int Y, string[] Lines);

    public static Panel[] Arrange(BattleView battle, int width, int statusY,
        IReadOnlyList<int>? switchList, bool showBack, bool choosingMegaForm, MegaFormView? selectedMegaForm)
    {
        TeamMemberView active = battle.Team[battle.Active];
        int leftX = 2, rightX = width - Width - 2;
        string[] opponentChanges = StatChanges(battle.Opponent);
        int changesWidth = opponentChanges.Select(TextRenderer.DisplayWidth).DefaultIfEmpty(0).Max();
        MegaFormView[] megaForms = battle.MegaForms ?? [];
        string[] actions = switchList != null ? Switches(battle, switchList, showBack)
            : choosingMegaForm ? Box(megaForms.Select((form, index) => $"{index + 1}. {form.Name}").ToArray(), "메가진화")
            : Moves(active.Moves, showBack && megaForms.Length > 0, selectedMegaForm);
        return [
            new(leftX, statusY, Pokemon(active.Pokemon)),
            new(rightX, statusY, Pokemon(battle.Opponent, percent: true)),
            new(leftX, statusY + 5, actions),
            new(leftX + Width + 3, statusY + 1, StatChanges(active.Pokemon)),
            new(rightX - changesWidth - 3, statusY + 1, opponentChanges)
        ];
    }

    public static void Draw(IReadOnlyList<string> lines, int x, int y)
    {
        for (int row = 0; row < lines.Count; row++)
            TextRenderer.At(x, y + row, lines[row]);
    }

    private static string[] Box(IReadOnlyList<string> lines, string? title = null)
    {
        string border = "+" + new string('-', Width - 2) + "+";
        string top = title == null ? border
            : "+- " + title + " " + new string('-', Width - TextRenderer.DisplayWidth(title) - 5) + "+";
        return new[] { top }.Concat(lines.Select(line => "| " + line +
            new string(' ', Math.Max(0, ContentWidth - TextRenderer.DisplayWidth(line))) + " |"))
            .Append(border).ToArray();
    }
}
