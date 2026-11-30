using Pokemon.Protocol;

namespace Client;

// 2:2 전투 화면: 맨 윗줄 필드 효과, 그 아래 포켓몬 4마리(왼쪽 둘 우리 편, 오른쪽 둘 상대), 정보 상자 4개, 메뉴, 로그, 안내.
// 그림 폭은 화면의 1/4. 1단계에서는 연출 없이 화면 전체를 다시 그린다.
static class DoubleBattleRenderer
{
    private const int InformationRows = 22;   // 그림 아래에 정보 상자·메뉴·로그·안내가 차지하는 줄 수
    private static int promptRow;              // 남은 시간을 고쳐 쓸 줄

    public static void Draw(DoubleBattleView view, IReadOnlyList<string> log, IReadOnlyList<string> menuLines,
        string? notification, string prompt, string? result, int? seconds)
    {
        int width = Console.BufferWidth, height = Console.BufferHeight;
        int quarter = Math.Max(10, width / 4);
        TextRenderer.Clear();
        TextRenderer.At(2, 0, TextRenderer.FitToWidth(string.Join("  ", view.FieldEffects ?? []), width - 4));

        // 자리 순서: 우리 편 0·1, 상대 0·1. 우리 편은 상대를 바라보도록 뒤집어 그린다.
        DoubleSlotView[] slots = [.. view.Allies, .. view.Opponents];
        int spriteRows = Math.Max(4, height - InformationRows - 2);
        int tallest = 0;
        for (int index = 0; index < slots.Length; index++)
        {
            if (slots[index].Pokemon is not { } pokemon)
                continue;
            string[] sprite = PokemonRenderer.Load(pokemon, spriteRows, quarter - 2, flip: index < 2);
            PokemonRenderer.Draw(sprite, index * quarter + 1, 1);
            tallest = Math.Max(tallest, sprite.Length);
        }

        int panelY = 1 + Math.Max(1, tallest) + 1;
        for (int index = 0; index < slots.Length; index++)
        {
            bool mine = index == view.MySlot;
            string[] panel = Panel(slots[index], quarter - 2, mine);
            for (int row = 0; row < panel.Length; row++)
                TextRenderer.At(index * quarter + 1, panelY + row, panel[row]);
        }

        int y = panelY + 4;
        string ours = string.Join("  ", view.SideEffects ?? []), theirs = string.Join("  ", view.OpponentSideEffects ?? []);
        if (ours.Length + theirs.Length > 0)
            TextRenderer.At(2, y++, TextRenderer.FitToWidth($"우리 편: {ours}   상대 편: {theirs}", width - 4));

        y++;
        foreach (string line in menuLines)
            TextRenderer.At(2, y++, TextRenderer.FitToWidth(line, width - 4));
        if (menuLines.Count > 0)
            y++;
        foreach (string line in log)
            TextRenderer.At(2, y++, TextRenderer.FitToWidth(line, width - 4));
        y++;
        if (result != null)
            TextRenderer.At(2, y++, result switch { "WIN" => "[승리]", "DRAW" => "[무승부]", _ => "[패배]" });
        if (notification != null)
            TextRenderer.At(2, y++, TextRenderer.FitToWidth(notification, width - 4));
        // 입력 커서가 안내 문구 바로 뒤에 오도록 마지막에 출력한다.
        promptRow = Math.Min(y, height - 1);
        TextRenderer.At(2, promptRow, (seconds is int s ? Timer(s) : "") + prompt);
    }

    public static void UpdateTimer(int seconds)
    {
        int left = Console.CursorLeft, top = Console.CursorTop;
        TextRenderer.At(2, promptRow, Timer(seconds));
        Console.SetCursorPosition(left, top);
    }

    private static string Timer(int seconds) => $"[{seconds,2}초] ";

    // 자리 하나의 정보 상자: 이름·상태, HP 막대, 주인 (내 자리는 ▶)
    private static string[] Panel(DoubleSlotView slot, int width, bool mine)
    {
        string owner = (mine ? "▶ " : "") + slot.Owner;
        if (slot.Pokemon is not { } pokemon)
            return [Fit("(빈 자리)", width), "", Fit(owner, width)];
        string markers = string.Concat(pokemon.Types.Select(type => TypeColorRenderer.Colorize("■", type.ColorRgb)));
        string status = pokemon.Status == null ? "" : " " + StatusColorRenderer.FormatStatus(pokemon.Status);
        int barWidth = Math.Max(4, width - 14);
        int filled = pokemon.MaxHp <= 0 ? 0 : (int)Math.Ceiling(
            (double)Math.Clamp(pokemon.CurrentHp, 0, pokemon.MaxHp) * barWidth / pokemon.MaxHp);
        string color = (long)pokemon.CurrentHp * 5 <= pokemon.MaxHp ? "#FF5A5A"
            : (long)pokemon.CurrentHp * 2 <= pokemon.MaxHp ? "#FF9F43" : "#4CD964";
        string bar = TypeColorRenderer.Colorize(new string('█', filled), color) +
                     TypeColorRenderer.Colorize(new string('░', barWidth - filled), "#46515C");
        return
        [
            markers + " " + Fit(pokemon.Name, width - 6) + status,
            $"{bar} {pokemon.CurrentHp}/{pokemon.MaxHp}",
            Fit(owner, width)
        ];
    }

    private static string Fit(string text, int width) => TextRenderer.FitToWidth(text, Math.Max(1, width)).TrimEnd();
}
