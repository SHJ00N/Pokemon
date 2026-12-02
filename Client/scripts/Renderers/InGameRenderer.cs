using Pokemon.Protocol;

namespace Client;

static class InGameRenderer
{

    private static readonly BattleSpriteBuffer spriteBuffer = new();
    private static BattleLayout? battleLayout;

    // 목록에 표시하는 이름. 같은 종의 다른 폼과 구분해야 하면 폼 이름을 붙인다. 예: 라이츄 (알로라의 모습)
    public static string DisplayName(PokemonCatalogEntry entry) =>
        entry.FormName == null ? entry.Name : $"{entry.Name} ({entry.FormName})";

    // 남은 시간은 입력 줄 맨 앞(이 열)에 그린다. 그리지 않은 화면이면 null
    private static int? timerColumn;

    // 남은 시간 표시. 매초 같은 폭으로 고쳐 쓸 수 있게 폭을 고정한다.
    private static string FormatTimer(int seconds) =>
        TextRenderer.FitToWidth(seconds > 0 ? $"[남은 시간 {seconds,3}초]" : "[시간 초과]", 17) + " ";

    // 화면 전체를 다시 그리지 않고 입력 줄의 남은 시간만 고쳐 쓴다.
    // 커서 위치를 저장(ESC 7)하고 줄 맨 앞으로 가서 쓴 뒤 되돌리므로(ESC 8), 입력 중인 글자는 그대로 남는다.
    public static void UpdateTimer(int seconds)
    {
        if (timerColumn is not int column)
            return;
        string moveRight = column > 0 ? $"\x1b[{column}C" : "";
        // "\x1b7"은 C#에서 \x가 16진수를 최대 4자리까지 읽어 'Ʒ'(U+01B7) 한 글자가 된다. \u는 정확히 4자리만 읽는다.
        Console.Write($"\u001b7\r{moveRight}{FormatTimer(seconds)}\u001b8");
    }


    // command: 전투 화면 명령 창에 보일 것(입력 단계, 교체 목록 등). opponentFainted: 지금까지 쓰러진 상대 포켓몬 수
    // timerSeconds: 선택 제한시간의 남은 초. null이면 표시하지 않는다.
    // 팀 선택 화면의 포켓몬 목록 한 쪽. Entries는 지금 쪽에 보이는 포켓몬, Total은 필터에 맞는 전체 수다.
    public sealed record PokemonListView(PokemonCatalogEntry[] Entries, int Total, int Page, int PageCount,
        int? Generation, string? Type, bool MegaOnly, string? Search, PokemonNumbers Numbers);

    // 포켓몬 목록 한 쪽에 들어가는 수. 제목·필터·안내·파티·입력 줄(13줄)을 빼고 남는 줄을 쓴다.
    public static int PokemonPageSize() => Math.Max(5, Console.WindowHeight - 13);

    private static readonly string SaveHint = $"{InGameState.SaveCommand} 1~3: 이 팀을 파티 칸에 저장 (다음 팀 선택에서 {InGameState.PartyCommand} 1로 불러오기)";

    // 기술 선택 화면의 기술 목록 한 쪽. Total은 검색에 맞는 기술 수, LearnableCount는 배울 수 있는 기술 전체 수다.
    public sealed record MoveListView(MoveView[] Entries, int Total, int Page, int PageCount, string? Search, int LearnableCount);

    // 기술 목록 한 쪽에 들어가는 수. 제목·표 머리·선택 내용·안내·입력 줄(13줄)을 빼고 남는 줄을 쓴다.
    public static int MovePageSize() => Math.Max(5, Console.WindowHeight - 13);

    public static void Draw(PokemonCatalogResponse? catalog,
        PokemonListView? pokemonList, MoveListView? moveList, IReadOnlyList<string> teamNames,
        PokemonCatalogEntry? selectedPokemon, IReadOnlyList<int> selectedMoves, bool submitted,
        BattleView? battle, string? notification, IReadOnlyList<string> battleLog, IReadOnlyList<bool?> logSides, string prompt,
        BattlePanelRenderer.Command? command, int opponentFainted, PreviewView? preview, string parties,
        string? result, ResultSummary? summary, int? timerSeconds)
    {
        timerColumn = null;
        if (battle != null && result == null && command != null)
        {
            DrawBattle(battle, notification, battleLog, logSides, prompt, command, opponentFainted, timerSeconds);
            return;
        }
        TextRenderer.Clear();
        battleLayout = null;
        spriteBuffer.Reset();
        if (result != null)
        {
            DrawResult(result, notification, summary);
            return;
        }

        TextRenderer.WriteLine("[게임 중] 포켓몬과 기술 선택");
        if (catalog == null)
            TextRenderer.WriteLine("서버에서 포켓몬 목록을 받는 중입니다.");
        else if (preview != null)
        {
            DrawTeamPreview(preview);
            TextRenderer.WriteLine(SaveHint);
        }
        else if (submitted)
        {
            TextRenderer.WriteLine("선택한 팀: " + string.Join(" / ", teamNames));
            TextRenderer.WriteLine("상대방의 선택을 기다립니다.");
            TextRenderer.WriteLine($"{Label(InGameState.LeaveCommand)}: 방에서 나가기");
            TextRenderer.WriteLine(SaveHint);
        }
        else if (selectedPokemon == null)
        {
            if (pokemonList == null) return;   // 포켓몬을 고르는 중에는 항상 목록이 함께 온다.
            DrawPokemonCatalog(pokemonList);
            if (teamNames.Count > 0)
                TextRenderer.WriteLine("선택한 팀: " + string.Join(" / ", teamNames));
            string generation = pokemonList.Generation is int value ? $"{value}세대" : "전체";
            string mega = pokemonList.MegaOnly ? "가능한 포켓몬만" : "전체";
            TextRenderer.WriteLine($"{Label("필터")}  세대: {generation} / 타입: {pokemonList.Type ?? "전체"} / 메가진화: {mega}" +
                $" / 검색: {pokemonList.Search ?? "없음"}");
            TextRenderer.WriteLine($"{Label("필터 예")}: 세대 3 / 타입 물 / 메가진화 / 검색 리자 (끄기: 세대 0, 검색 0 처럼 0)");
            TextRenderer.WriteLine($"{Colorize("쪽 넘기기", PageLabelColor)}: {InGameState.NextPageCommand} / {InGameState.PreviousPageCommand}    {SelectionCommands}");
            TextRenderer.WriteLine(TextRenderer.FitToWidth($"{Colorize("저장한 파티", PartyLabelColor)} ({InGameState.PartyCommand} 1로 불러와 바로 내기)  {parties}",
                Math.Max(20, Console.WindowWidth - 1)));
            TextRenderer.WriteLine($"{teamNames.Count + 1}번째 포켓몬의 번호나 이름을 입력하세요. 이름 일부만 입력하면 검색합니다.");
        }
        else
        {
            if (moveList == null) return;   // 기술을 고르는 중에는 항상 목록이 함께 온다.
            var movesById = catalog.Moves.ToDictionary(move => move.MoveId);
            DrawMoveCatalog(selectedPokemon, moveList, selectedMoves);
            TextRenderer.WriteLine("선택한 팀: " + string.Join(" / ", teamNames));
            // 고른 기술은 목록에서 고른 기술을 칠한 색과 같은 색으로 보인다.
            TextRenderer.WriteLine(Colorize("선택한 기술: " + string.Join(" / ", selectedMoves.Select(id => movesById[id].Name)),
                SelectedPokemonColor));
            int requiredMoves = PokemonSelection.RequiredMoveCount(selectedPokemon.LearnableMoveIds.Length);
            bool chooseAll = requiredMoves < PokemonSelection.MaxMoves;
            TextRenderer.WriteLine(chooseAll ? "0. 배울 수 있는 기술 모두 선택 후 확정"
                : $"0. 기술 {requiredMoves}개 무작위 선택 후 확정 (현재 선택한 기술을 대체)");
            TextRenderer.WriteLine($"{Colorize("쪽 넘기기", PageLabelColor)}: {InGameState.NextPageCommand} / {InGameState.PreviousPageCommand}    {Label("검색")}: 기술 이름 일부나 타입 (끄기: 검색 0)");
            TextRenderer.WriteLine(SelectionCommands);
            // 팀에 같은 종이 없으므로 이름으로 몇 번째인지 찾는다.
            int order = teamNames.ToList().IndexOf(DisplayName(selectedPokemon)) + 1;
            TextRenderer.Write($"{order}번째 포켓몬 ");
            TypeColorRenderer.WriteColored(DisplayName(selectedPokemon), SelectedPokemonColor);
            string instruction = chooseAll ? $"배울 수 있는 기술 {requiredMoves}개 모두" : $"서로 다른 기술 {requiredMoves}개";
            TextRenderer.WriteLine($"의 {selectedMoves.Count + 1}번 기술 번호나 이름을 입력하세요 ({instruction}).");
        }
        if (notification != null) TextRenderer.WriteLine("\n" + notification);
        // 마지막 줄이 입력 줄이다. 남은 시간 뒤에서 입력한다.
        if (catalog != null && timerSeconds is int seconds)
        {
            TextRenderer.Write(FormatTimer(seconds) + "> ");   // 팀을 낸 뒤에도 나가기를 입력할 수 있다.
            timerColumn = 0;
        }
    }

    // ---------- 팀 미리보기 ----------
    public sealed record PreviewView(PokemonCatalogEntry[] Mine, string[][] MineMoves, PokemonCatalogEntry[] Opponent,
        double?[][] Give, double[][] Take, int? ChosenLead);

    private static string Marked(PokemonCatalogEntry entry) =>
        string.Concat(entry.Types.Select(type => TypeColorRenderer.Colorize("■", type.ColorRgb) + " ")) + DisplayName(entry);

    private static void DrawTeamPreview(PreviewView view)
    {
        const int column = 52, cell = 18;
        TextRenderer.WriteLine("[팀 미리보기] 상대 팀을 확인하고 선봉(먼저 내보낼 포켓몬)을 고르세요.");
        TextRenderer.WriteLine();
        TextRenderer.WriteLine("  " + TextRenderer.FitToWidth("내 팀", column) + "상대 팀 (기술은 공개되지 않음)");
        for (int i = 0; i < Math.Max(view.Mine.Length, view.Opponent.Length); i++)
        {
            string mine = i < view.Mine.Length ? $"{i + 1}. {Marked(view.Mine[i])}" + (view.ChosenLead == i + 1
                ? "  " + TypeColorRenderer.Colorize("← 선봉", SelectedPokemonColor) : "") : "";
            string opponent = i < view.Opponent.Length ? Marked(view.Opponent[i]) : "";
            TextRenderer.WriteLine("  " + TextRenderer.FitToWidth(mine, column) + opponent);
            if (i < view.MineMoves.Length)
                TextRenderer.WriteLine("       " + TextRenderer.FitToWidth(string.Join(" / ", view.MineMoves[i]), column - 5));
        }
        TextRenderer.WriteLine();
        TextRenderer.WriteLine("  상성 참고 (타입만 봄)   왼쪽: 내 공격 기술로 줄 때 가장 좋은 배율 · 오른쪽: 상대 타입 기술을 받을 때 가장 큰 배율");
        TextRenderer.WriteLine("  " + TextRenderer.FitToWidth("", cell) +
            string.Concat(view.Opponent.Select(entry => TextRenderer.FitToWidth(entry.Name, cell))));
        for (int i = 0; i < view.Mine.Length; i++)
        {
            string row = "  " + TextRenderer.FitToWidth($"{i + 1} {view.Mine[i].Name}", cell);
            for (int j = 0; j < view.Opponent.Length; j++)
                row += TextRenderer.FitToWidth(GiveLabel(view.Give[i][j]) + " / " + TakeLabel(view.Take[i][j]), cell);
            TextRenderer.WriteLine(row);
        }
        TextRenderer.WriteLine();
        TextRenderer.WriteLine(view.ChosenLead is int lead
            ? $"선봉: {DisplayName(view.Mine[lead - 1])}. 상대방이 고르면 전투가 시작됩니다."
            : $"선봉으로 내보낼 포켓몬 번호(1~{view.Mine.Length})를 입력하세요. 시간이 지나면 1번이 나갑니다.");
        TextRenderer.WriteLine($"{InGameState.LeaveCommand}: 방에서 나가기");
    }

    // 줄 때: 좋으면 초록, 나쁘면 주황, 효과 없음은 회색. 받을 때: 아프면 빨강, 덜 아프면 초록
    private static string GiveLabel(double? value) => value switch
    {
        null => "-",
        0 => TypeColorRenderer.Colorize("×0", "#8A939B"),
        > 1 => TypeColorRenderer.Colorize($"×{value:0.##}", "#4CD964"),
        < 1 => TypeColorRenderer.Colorize($"×{value:0.##}", "#FF9F43"),
        _ => "×1"
    };

    private static string TakeLabel(double value) => value switch
    {
        0 => TypeColorRenderer.Colorize("×0", "#8A939B"),
        > 1 => TypeColorRenderer.Colorize($"×{value:0.##}", "#FF5A5A"),
        < 1 => TypeColorRenderer.Colorize($"×{value:0.##}", "#4CD964"),
        _ => "×1"
    };

    private static void DrawPokemonCatalog(PokemonListView list)
    {
        TextRenderer.WriteLine(list.Total == 0 ? "포켓몬 목록"
            : $"포켓몬 목록  {list.Page + 1}/{list.PageCount}쪽 (모두 {list.Total}마리)");
        if (list.Total == 0)
            TextRenderer.WriteLine("필터에 맞는 포켓몬이 없습니다.");
        foreach (PokemonCatalogEntry entry in list.Entries)
        {
            // 폼은 도감 번호 뒤에 순서를 붙여 표시한다. 예: 720-1 후파 (굴레를 벗어난 후파)
            TextRenderer.Write($"{list.Numbers.Label(entry),5}. {TextRenderer.FitToWidth(DisplayName(entry), 32)}");
            foreach (TypeView type in entry.Types)
            {
                TextRenderer.Write(" ");
                TypeColorRenderer.WriteMarker(type.ColorRgb);
                TextRenderer.Write(TextRenderer.FitToWidth(type.Name, 6));
            }
            TextRenderer.WriteLine();
        }
    }

    private static readonly string SelectionCommands =
        $"{Label(InGameState.UndoCommand)}: 마지막 선택 되돌리기 / {Label(InGameState.LeaveCommand)}: 방에서 나가기";

    // 안내 줄의 항목 이름(필터, 쪽 넘기기, 저장한 파티, 취소, 나가기 등)만 이 색으로 칠한다.
    private const string LabelColor = "#5FD7FF";
    private const string PageLabelColor = "#3DFF6E";    // 쪽 넘기기: 형광 초록
    private const string PartyLabelColor = "#4D8CFF";   // 저장한 파티: 파랑
    private static string Label(string text) => TypeColorRenderer.Colorize(text, LabelColor);
    private static string Colorize(string text, string color) => TypeColorRenderer.Colorize(text, color);

    // 기술 분류 색: 물리(공격으로 계산) 주황, 특수(특공으로 계산) 파랑, 변화 회색
    private static string CategoryColor(string? category) => category switch
    {
        "물리" => "#FF9F5A",
        "특수" => "#6FA8FF",
        _ => "#A0A0A0"
    };

    // 기술 선택 화면에서 지금 기술을 고르는 포켓몬 이름 색
    private const string SelectedPokemonColor = "#FFD43B";

    private static void DrawMoveCatalog(PokemonCatalogEntry pokemon, MoveListView list, IReadOnlyList<int> selectedMoves)
    {
        const string nameHeader = "기술 이름";
        int nameWidth = list.Entries.Select(move => TextRenderer.DisplayWidth(move.Name))
            .Prepend(TextRenderer.DisplayWidth(nameHeader)).Max();
        TypeColorRenderer.WriteColored(DisplayName(pokemon), SelectedPokemonColor);
        // 조사는 마지막 한글(폼 이름이 있으면 폼 이름)에 맞춘다.
        string scope = list.Search == null ? $"모두 {list.Total}개" : $"'{list.Search}' {list.Total}개 / 모두 {list.LearnableCount}개";
        TextRenderer.WriteLine($"{TextRenderer.Josa(pokemon.FormName ?? pokemon.Name, "이", "가")} 배울 수 있는 기술 목록" +
            $"  {list.Page + 1}/{list.PageCount}쪽 ({scope})");
        TextRenderer.WriteLine($"번호 타입    {TextRenderer.FitToWidth(nameHeader, nameWidth)} 위력 명중률   PP  분류");
        foreach (MoveView move in list.Entries)
        {
            // 이미 고른 기술은 이름을 노랗게 칠하고 끝에 표시한다.
            bool chosen = selectedMoves.Contains(move.MoveId);
            string name = TextRenderer.FitToWidth(move.Name, nameWidth);
            TextRenderer.Write($"{move.MoveId,3}. ");
            TypeColorRenderer.WriteMarker(move.Type.ColorRgb);
            TextRenderer.Write(TextRenderer.FitToWidth(move.Type.Name, 6));
            TextRenderer.WriteLine($" {(chosen ? TypeColorRenderer.Colorize(name, SelectedPokemonColor) : name)} " +
                $"{move.Power?.ToString() ?? "-",4} {move.Accuracy?.ToString() ?? "-",6} {move.MaxPp?.ToString() ?? "-",4}" +
                $"  {TypeColorRenderer.Colorize(TextRenderer.FitToWidth(move.Category ?? "-", 4), CategoryColor(move.Category))}" +
                (chosen ? "  ← 선택함" : ""));
        }
    }

    private static void DrawBattle(BattleView battle, string? notification, IReadOnlyList<string> battleLog,
        IReadOnlyList<bool?> logSides, string prompt, BattlePanelRenderer.Command command, int opponentFainted, int? timerSeconds)
    {
        var layout = BattleLayout.For(Console.BufferWidth, Console.BufferHeight);
        DrawBattleScreen(layout, battle.FieldEffects, notification, battleLog, logSides, prompt, timerSeconds,
            BattlePanelRenderer.CommandWindow(battle.Team, battle.Active, battle.MegaForms, command, layout.CommandWidth),
            () => DrawInfoBoxes(battle, layout, opponentFainted));
    }

    public static void DrawDoubleBattle(DoubleBattleView battle, string? notification, IReadOnlyList<string> battleLog,
        IReadOnlyList<bool?> logSides, string prompt, BattlePanelRenderer.Command command, int? timerSeconds)
    {
        var layout = BattleLayout.For(Console.BufferWidth, Console.BufferHeight, isDouble: true);
        DrawBattleScreen(layout, battle.FieldEffects, notification, battleLog, logSides, prompt, timerSeconds,
            BattlePanelRenderer.CommandWindow(battle.Team, battle.MyActive, battle.MegaForms, command, layout.CommandWidth),
            () => DrawDoubleInfoBoxes(battle, layout));
    }

    private static void DrawBattleScreen(BattleLayout layout, string[] fieldEffects, string? notification,
        IReadOnlyList<string> battleLog, IReadOnlyList<bool?> logSides, string prompt, int? timerSeconds,
        string[] command, Action drawInfoBoxes)
    {
        int width = layout.Width, height = layout.Height;
        timerColumn = null;
        if (battleLayout != layout)
        {
            TextRenderer.Clear();
            spriteBuffer.Reset();
            battleLayout = layout;
        }
        // 아래쪽(기록·명령 창, 안내, 입력 줄)에는 그림이 오지 않으므로 줄 전체를 지우고 다시 그린다.
        // 위쪽은 정보 상자 자리만 다시 그린다. 상자는 늘 같은 크기라 이전 내용을 덮어쓴다.
        var clearBottom = new System.Text.StringBuilder("\x1b[0m");
        for (int row = layout.BottomY; row < height; row++)
            clearBottom.Append($"\x1b[{row + 1};1H\x1b[2K");
        Console.Write(clearBottom.ToString());
        // 맨 윗줄: 창이 작으면 늘려 달라는 안내, 아니면 날씨·필드·공간 효과와 남은 턴
        string top = GetSizeHint(layout) ?? string.Join("  ", fieldEffects ?? []);
        TextRenderer.At(2, 0, TextRenderer.FitToWidth(top, width - 4));
        drawInfoBoxes();
        BattlePanelRenderer.Draw(BattlePanelRenderer.LogWindow(battleLog, logSides, layout.LogWidth), layout.LogX, layout.BottomY);
        BattlePanelRenderer.Draw(command, layout.CommandX, layout.BottomY);
        if (notification != null)
            TextRenderer.At(2, layout.NoticeY, TextRenderer.FitToWidth(notification, width - 4));
        // 입력 커서가 안내 문구 바로 뒤에 오도록 마지막에 출력한다. 남은 시간은 그 줄 맨 앞에 둔다.
        TextRenderer.At(2, layout.PromptY, (timerSeconds is int seconds ? FormatTimer(seconds) : "") + prompt);
        if (timerSeconds != null)
            timerColumn = 2;
    }

    // ---------- 전체 기록 보기 ('기록' 명령) ----------
    // 제목 2줄, 안내 1줄, 빈 줄 1줄, 입력 줄 1줄, 빈 마지막 줄 1줄을 뺀 만큼씩 한 쪽에 보인다.
    private static int HistoryPageSize() => Math.Max(5, Console.WindowHeight - 6);
    public static int HistoryPageCount(int lines) => Math.Max(1, (lines + HistoryPageSize() - 1) / HistoryPageSize());

    public static void DrawHistory(string[] lines, int page, int? timerSeconds)
    {
        TextRenderer.Clear();
        battleLayout = null;      // 돌아가면 전투 화면 전체를 다시 그린다.
        spriteBuffer.Reset();
        int size = HistoryPageSize(), pageCount = HistoryPageCount(lines.Length);
        page = Math.Clamp(page, 0, pageCount - 1);
        TextRenderer.WriteLine($"[전투 기록]  {page + 1}/{pageCount}쪽 · 모두 {lines.Count(line => !line.StartsWith("──"))}줄");
        TextRenderer.WriteLine();
        foreach (string line in lines.Skip(page * size).Take(size))
            TextRenderer.WriteLine(line.StartsWith("──") ? TypeColorRenderer.Colorize(line, "#F4C542") : "  " + line);
        TextRenderer.WriteLine();
        TextRenderer.WriteLine($"{InGameState.PreviousPageCommand}: 앞쪽 기록 · {InGameState.NextPageCommand}: 뒤쪽 기록 · Enter: 전투 화면으로 돌아가기");
        TextRenderer.Write((timerSeconds is int seconds ? FormatTimer(seconds) : "") + "> ");
        timerColumn = timerSeconds == null ? null : 0;
    }

    // 정보 상자 두 개만 다시 그린다. HP 막대가 줄어드는 연출 중에 매 프레임 부른다.
    // 창 크기가 바뀌었으면 곧 전체를 다시 그리므로 여기서는 그리지 않는다.
    public static void DrawInfoBoxes(BattleView battle, int opponentFainted)
    {
        var layout = BattleLayout.For(Console.BufferWidth, Console.BufferHeight);
        UpdateInfoBoxes(layout, () => DrawInfoBoxes(battle, layout, opponentFainted));
    }

    public static void DrawDoubleInfoBoxes(DoubleBattleView battle)
    {
        var layout = BattleLayout.For(Console.BufferWidth, Console.BufferHeight, isDouble: true);
        UpdateInfoBoxes(layout, () => DrawDoubleInfoBoxes(battle, layout));
    }

    private static void UpdateInfoBoxes(BattleLayout layout, Action draw)
    {
        if (battleLayout != layout) return;
        // 입력 중인 글자가 흐트러지지 않게 커서를 저장했다가 되돌린다.
        Console.Write("\u001b7");
        draw();
        Console.Write("\u001b8");
    }

    private static void DrawDoubleInfoBoxes(DoubleBattleView battle, BattleLayout layout)
    {
        int offset = layout.PanelWidth + 1;
        Draw(BattlePosition.Player, "나", layout.PlayerBoxX, layout.PlayerBoxY);
        Draw(BattlePosition.Ally, "팀원", layout.PlayerBoxX + offset, layout.PlayerBoxY);
        Draw(BattlePosition.OpponentLeft, "상대 왼쪽", layout.OpponentBoxX, layout.OpponentBoxY);
        Draw(BattlePosition.OpponentRight, "상대 오른쪽", layout.OpponentBoxX + offset, layout.OpponentBoxY);
        TextRenderer.At(layout.PlayerBoxX, layout.PlayerBoxY + BattleLayout.BoxHeight,
            BattlePanelRenderer.SideEffects(battle.SideEffects, layout.PanelGroupWidth));
        TextRenderer.At(layout.OpponentBoxX, layout.OpponentBoxY + BattleLayout.BoxHeight,
            BattlePanelRenderer.SideEffects(battle.OpponentSideEffects, layout.PanelGroupWidth));

        void Draw(BattlePosition position, string title, int x, int y)
        {
            DoubleSlotView slot = battle.At(position);
            BattlePanelRenderer.Draw(BattlePanelRenderer.InfoBox(slot.Pokemon, title, !position.IsFriendly(),
                slot.TeamSize - slot.Fainted, slot.TeamSize, layout.PanelWidth), x, y);
        }
    }

    private static void DrawInfoBoxes(BattleView battle, BattleLayout layout, int opponentFainted)
    {
        int teamSize = battle.Team.Length;
        int alive = battle.Team.Count(member => member.Pokemon.CurrentHp > 0);
        BattlePanelRenderer.Draw(BattlePanelRenderer.InfoBox(battle.Opponent, "상대", percent: true,
            teamSize - opponentFainted, teamSize), layout.OpponentBoxX, layout.OpponentBoxY);
        BattlePanelRenderer.Draw(BattlePanelRenderer.InfoBox(battle.Team[battle.Active].Pokemon, "나", percent: false,
            alive, teamSize), layout.PlayerBoxX, layout.PlayerBoxY);
        TextRenderer.At(layout.OpponentBoxX, layout.OpponentBoxY + BattleLayout.BoxHeight,
            BattlePanelRenderer.SideEffects(battle.OpponentSideEffects));
        TextRenderer.At(layout.PlayerBoxX, layout.PlayerBoxY + BattleLayout.BoxHeight,
            BattlePanelRenderer.SideEffects(battle.SideEffects));
    }

    // 두 정보 상자와 양쪽 그림이 겹치거나, 그림이 너무 작아지는 창이면 늘려 달라고 안내한다.
    private static string? GetSizeHint(BattleLayout layout)
    {
        int width = layout.Width, height = layout.Height;
        bool narrow = width < (layout.IsDouble ? 80 : BattleLayout.MinWidth);
        bool shortHeight = height < (layout.IsDouble ? 24 : BattleLayout.MinHeight);
        if (!narrow && !shortHeight) return null;
        string direction = narrow && shortHeight ? "가로·세로로" : narrow ? "가로로" : "세로로";
        // 좁은 창에서는 뒤가 잘리므로 해야 할 일을 앞에 둔다.
        return $"창을 {direction} 늘려 주세요. 지금 {width}×{height}에서는 전투 정보가 겹치거나 잘립니다.";
    }

    private sealed record Sprite(string[] Lines, int X, int Y, int FeetY, bool Alive, int MinX, int MaxX)
    {
        public (int X, int Y) Center(int offset) => (X + (MinX + MaxX + 1) / 2, Y + offset + Lines.Length / 2);
    }

    private static readonly Dictionary<BattlePosition, ((int Id, int Species, int Rows, int Columns, bool FitWidth) Key,
        string[] Lines, int MinX, int MaxX)> spriteCache = new();

    internal static int GetSpriteRows(PokemonView pokemon, bool onPlayer, bool isDouble = false)
    {
        var layout = BattleLayout.For(Console.BufferWidth, Console.BufferHeight, isDouble);
        return Math.Max(1, PokemonRenderer.Load(pokemon, onPlayer ? layout.PlayerMaxRows : layout.OpponentMaxRows,
            layout.SpriteColumns, flip: onPlayer, fitWidth: isDouble).Length);
    }

    private static Sprite CreateSprite(PokemonView pokemon, BattlePosition position, BattleLayout layout)
    {
        bool friendly = position.IsFriendly();
        var key = (Id: pokemon.Appearance?.PokemonId ?? pokemon.PokemonId, Species: pokemon.Appearance?.SpeciesId ?? pokemon.SpeciesId,
            Rows: friendly ? layout.PlayerMaxRows : layout.OpponentMaxRows, Columns: layout.SpriteColumns, FitWidth: layout.IsDouble);
        if (!spriteCache.TryGetValue(position, out var cached) || cached.Key != key)
        {
            string[] lines = PokemonRenderer.Load(pokemon, key.Rows, key.Columns, flip: friendly, fitWidth: key.FitWidth);
            var (minX, maxX) = PokemonRenderer.GetHorizontalBounds(lines);
            spriteCache[position] = cached = (key, lines, minX, maxX);
        }
        int feet = friendly ? layout.PlayerFeetY : layout.OpponentFeetY;
        int x = position switch
        {
            BattlePosition.Player => BattleLayout.SpriteLeft,
            BattlePosition.Ally => BattleLayout.SpriteLeft + layout.SpriteColumns + 1,
            BattlePosition.OpponentLeft when layout.IsDouble => layout.Width / 2 + 2,
            BattlePosition.OpponentRight => layout.Width / 2 + 3 + layout.SpriteColumns,
            _ => layout.Width - Math.Max(BattleLayout.BoxWidth, cached.MaxX + 1) - 2
        };
        return new Sprite(cached.Lines, x, feet - cached.Lines.Length, feet, pokemon.CurrentHp > 0, cached.MinX, cached.MaxX);
    }

    public static void DrawBattleFrame(BattleView battle, BattleAnimationFrame frame, long now) =>
        DrawBattleFrame(false, battle.Weather, battle.Terrain, frame, now, position => position switch
        {
            BattlePosition.Player => battle.Team[battle.Active].Pokemon,
            BattlePosition.OpponentLeft => battle.Opponent,
            _ => null
        });

    public static void DrawDoubleBattleFrame(DoubleBattleView battle, BattleAnimationFrame frame, long now) =>
        DrawBattleFrame(true, battle.Weather, battle.Terrain, frame, now, position => battle.At(position).Pokemon);

    private static void DrawBattleFrame(bool isDouble, string? weather, string? terrain, BattleAnimationFrame frame, long now,
        Func<BattlePosition, PokemonView?> pokemonAt)
    {
        var layout = BattleLayout.For(Console.BufferWidth, Console.BufferHeight, isDouble);
        if (isDouble && battleLayout != layout) return;
        ComposeBattleFrame(spriteBuffer, layout, weather, terrain, frame, now, pokemonAt);
        spriteBuffer.Flush(layout.Width, layout.Height);
    }

    internal static void ComposeBattleFrame(BattleSpriteBuffer buffer, BattleLayout layout, string? weather, string? terrain,
        BattleAnimationFrame frame, long now, Func<BattlePosition, PokemonView?> pokemonAt)
    {
        int width = layout.Width, top = layout.EffectTop, bottom = layout.EffectBottom;
        var sprites = new Dictionary<BattlePosition, Sprite>();
        buffer.BeginFrame(layout.Masks);
        BattleWeatherRenderer.Draw(weather, now, width - 1, top, bottom, buffer);
        BattleTerrainRenderer.Draw(terrain, now, width - 1, top, bottom, buffer);
        foreach (BattlePosition position in BattlePositions.SummonOrder)
        {
            if (pokemonAt(position) is not { } pokemon) continue;
            Sprite sprite = CreateSprite(pokemon, position, layout);
            sprites.Add(position, sprite);
            bool hidden = position == frame.FlashTarget ||
                (frame.Summon is { } entry && (entry.Hidden & position) != 0) ||
                (position == frame.OverlayTarget && frame.MegaEvolution is { HidePokemon: true });
            int dx = 0;
            if (frame.Withdraw is { } exit && (exit.Positions & position) != 0)
            {
                int distance = position.IsFriendly() ? -sprite.X - sprite.MaxX - 1
                    : Math.Max(0, width - 1 - sprite.X - sprite.MinX);
                dx = (int)Math.Round(distance * exit.Progress);
            }
            buffer.AddImage(sprite.Lines, sprite.X + dx, sprite.Y + Idle(sprite), hidden,
                (int)Math.Round(frame.FaintProgress(position) * sprite.Lines.Length));
        }

        if (frame.Summon is { } summon && width >= 3 && sprites.TryGetValue(summon.ThrowTarget, out Sprite? arriving))
        {
            bool friendly = summon.ThrowTarget.IsFriendly();
            int ballRows = Math.Max(1, Math.Min(12, Math.Min(arriving.Lines.Length / 2, (width - 2) / 8)));
            var ball = GetSummonBallPosition(friendly, summon.ThrowProgress, arriving.Center(0).X,
                width, top, arriving.FeetY, ballRows);
            AttackImageRenderer.DrawPokeball(ball.X, ball.Y, flip: !friendly, width, top, arriving.FeetY, ballRows, buffer);
        }
        if (frame.Attack is { } attack && sprites.TryGetValue(attack.Target, out Sprite? target))
        {
            Sprite source = sprites.GetValueOrDefault(attack.Source) ?? target;
            AttackImageRenderer.DrawAttackFrame(attack, source.Center(Idle(source)), target.Center(Idle(target)),
                width, top, bottom, buffer, groundY: layout.IsDouble ? target.FeetY - 1 : null);
        }
        if (sprites.TryGetValue(frame.OverlayTarget, out Sprite? overlay))
        {
            var center = overlay.Center(Idle(overlay));
            bool flip = !frame.OverlayTarget.IsFriendly();
            if (frame.MegaEvolution is { ImageIndex: > 0 } mega)
                foreach (var cell in AttackImageRenderer.GetMegaEvolutionCells(mega.ImageIndex, center.X, center.Y, flip,
                    width, top, bottom, maxColumns: layout.IsDouble ? layout.SpriteColumns : null))
                    buffer.SetPixel(cell.X, cell.Y, cell.Ansi, cell.Character);
            int y = overlay.Y + Idle(overlay);
            if (frame.StatusEffect is { } status)
                AttackImageRenderer.Draw(status.TypeId, center.X, center.Y, flip, width, y, y + overlay.Lines.Length, buffer);
            if (frame.HealingImage is int healing)
                AttackImageRenderer.DrawHeal(healing, center.X, center.Y, width, y, y + overlay.Lines.Length, buffer);
        }

        int Idle(Sprite sprite) => sprite.Alive ? frame.IdleOffset : 0;
    }

    // 내 볼은 왼쪽 바깥에서 오른쪽으로, 상대 볼은 대칭 방향으로 날아와 포켓몬의 발치에 도착한다.
    internal static (int X, int Y) GetSummonBallPosition(bool onPlayer, double progress,
        int targetX, int width, int top, int bottom, int ballRows)
    {
        double t = Math.Clamp(progress, 0, 1);
        int startX = onPlayer ? -ballRows : width - 1 + ballRows;
        int minY = top + ballRows / 2;
        int endY = Math.Max(minY, bottom - (ballRows + 1) / 2);
        double space = endY - minY;
        double startY = minY + space * 0.35;
        double y = startY + (endY - startY) * t - 4 * space * 0.6 * t * (1 - t);
        return ((int)Math.Round(startX + (targetX - startX) * t), (int)Math.Round(y));
    }

    // 결과 화면의 한 판 요약. Mine은 내 팀 3마리의 마지막 모습, Opponents는 전투에서 본 상대 포켓몬이다.
    public sealed record ResultSummary(int Turns, TimeSpan Duration, PokemonView[] Mine, PokemonView[] Opponents, int TeamSize);

    private const string FaintedColor = "#8A939B";

    // 내 포켓몬은 HP 수치, 상대 포켓몬은 비율(전투 화면과 같은 기준)로 보이고 HP 막대와 같은 색을 쓴다.
    private static string SummaryHp(PokemonView pokemon, bool exact)
    {
        if (pokemon.CurrentHp <= 0) return TypeColorRenderer.Colorize("쓰러짐", FaintedColor);
        string color = (long)pokemon.CurrentHp * 5 <= pokemon.MaxHp ? "#FF5A5A"
            : (long)pokemon.CurrentHp * 2 <= pokemon.MaxHp ? "#FF9F43" : "#4CD964";
        return TypeColorRenderer.Colorize(exact ? $"{pokemon.CurrentHp}/{pokemon.MaxHp}" : $"{BattlePanelRenderer.HpPercent(pokemon)}%", color);
    }

    private static string[] FormatSummary(ResultSummary summary)
    {
        int knockedOut = summary.Opponents.Count(pokemon => pokemon.CurrentHp <= 0);
        int fainted = summary.Mine.Count(pokemon => pokemon.CurrentHp <= 0);
        int minutes = (int)summary.Duration.TotalMinutes, seconds = summary.Duration.Seconds;
        string time = minutes > 0 ? $"{minutes}분 {seconds}초" : $"{seconds}초";
        int unseen = Math.Max(0, summary.TeamSize - summary.Opponents.Length);
        string[] opponents = summary.Opponents.Select(pokemon => $"{pokemon.Name} {SummaryHp(pokemon, exact: false)}")
            .Concat(unseen > 0 ? [$"보지 못한 포켓몬 {unseen}마리"] : []).ToArray();
        var opponentLines = opponents.DefaultIfEmpty("").Chunk(3).Select((group, index) =>
            (index == 0 ? "상대 포켓몬  " : "             ") + string.Join(" · ", group));
        return [
            $"한 판 요약   {summary.Turns}턴 · {time} · 쓰러뜨린 포켓몬 {knockedOut}마리 · 쓰러진 포켓몬 {fainted}마리",
            "내 포켓몬    " + string.Join(" · ", summary.Mine.Select(pokemon => $"{pokemon.Name} {SummaryHp(pokemon, exact: true)}")),
            .. opponentLines
        ];
    }

    public static void DrawDoubleResult(string result, string? notification, ResultSummary summary)
    {
        TextRenderer.Clear();
        battleLayout = null;
        spriteBuffer.Reset();
        timerColumn = null;
        DrawResult(result, notification, summary, result == "WIN" ? "1. 진행하기  2. 나가기" : "1. 재도전  2. 나가기");
    }

    private static void DrawResult(string result, string? notification, ResultSummary? summary, string? commands = null)
    {
        int width = Console.BufferWidth, height = Console.BufferHeight;
        // 요약이 있으면 그 줄 수만큼 그림 영역을 줄여 메뉴와 안내가 창 아래로 밀리지 않게 한다.
        string[] summaryLines = summary == null ? [] : FormatSummary(summary);
        int reserved = summaryLines.Length == 0 ? 0 : summaryLines.Length + 1;
        var cells = AttackImageRenderer.GetResultCells(result, width, 1, Math.Max(2, height - 6 - reserved)).ToArray();
        int menuY = 3;
        if (cells.Length > 0)
        {
            var buffer = new BattleSpriteBuffer();
            foreach (var cell in cells)
                buffer.SetPixel(cell.X, cell.Y, cell.Ansi, cell.Character);
            TextRenderer.Write(buffer.BuildUpdate(width, height));
            menuY = cells.Max(cell => cell.Y) + 2;
        }
        else
        {
            // 무승부나 리소스가 없는 경우에도 결과와 재도전 메뉴를 표시한다.
            TextRenderer.At(2, 1, result == "DRAW" ? "DRAW" : result == "WIN" ? "Victory!" : "Loss...");
        }
        Console.SetCursorPosition(0, Math.Min(menuY, Math.Max(0, height - 4 - reserved)));
        TextRenderer.WriteLine();
        foreach (string line in summaryLines)
            TextRenderer.WriteLine("  " + line);
        if (summaryLines.Length > 0)
            TextRenderer.WriteLine();
        TextRenderer.WriteLine("  " + (commands ?? $"1. 재도전  2. 나가기      ({InGameState.SaveCommand} 1~3: 이번 팀을 파티 칸에 저장)"));
        if (notification != null)
            TextRenderer.WriteLine("\n  " + notification);
    }

}
