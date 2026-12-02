using System.Globalization;
using System.Text.Json;
using Pokemon.Protocol;

namespace Client;

// 2:2 AI 대전 화면과 입력. 포켓몬 선택은 1:1과 같은 InGameState에서 하고, 첫 DOUBLE_STATE를 받으면 이 상태로 바뀐다.
sealed class DoubleBattleState : ClientState
{
    private static readonly string BattleBgm = Path.Combine("resources", "sounds", "Battle Music.mp3");
    private static readonly string CriticalHealthBgm = Path.Combine("resources", "sounds", "Critical Health Music.mp3");
    private static readonly string VictoryBgm = Path.Combine("resources", "sounds", "Victory.mp3");
    private const int ActionTimeLimitSeconds = 60;   // 서버 RoomManager.Timer.cs와 같은 값

    // Target: 기술을 고른 뒤 대상 고르기, Out: 내 포켓몬이 모두 쓰러져 팀원을 지켜보는 중
    private enum DoubleMenu { Waiting, Main, Fight, Target, MegaEvolution, Switch, ForcedSwitch, MoveSwitch, Surrender, Out }

    private readonly PokemonCatalogResponse catalog;   // 진 뒤 재도전할 때 포켓몬 선택 화면에 다시 넘긴다
    private DoubleBattleView view;
    private readonly List<string> log = new();
    private readonly List<bool?> logSides = new();       // log 각 줄이 우리 편(true)·상대 편(false)·그 밖(null) 이야기인지
    private readonly List<int> logTurns = new();
    private readonly HashSet<string> ourNames = new();   // 지금까지 우리 편(나와 팀원)으로 나온 포켓몬 이름
    private readonly BattleAnimationManager animations = new(SoundManager.Instance);
    private readonly Dictionary<BattlePosition, HpTween> hp = BattlePositions.SummonOrder.ToDictionary(p => p, _ => new HpTween());
    private readonly Dictionary<int, PokemonView> seenOpponents = new();
    private readonly Dictionary<(int, int), double> typeChart;
    private readonly HashSet<int> damagingMoves;
    private DoubleMenu menu = DoubleMenu.Waiting;
    private DoubleMenu menuBeforeWaiting = DoubleMenu.Main;   // 서버가 선택을 거절하면 돌아갈 단계
    private DoubleMenu menuBeforeSurrender = DoubleMenu.Main;
    private int pendingMove;                     // 대상을 고르는 중인 기술 번호(1부터)
    private MegaFormView? selectedMegaForm;
    private string? result;                      // "WIN", "LOSE", "DRAW"
    private string endNotice = "";               // 결과 안내 (STREAK를 받으면 연승을 덧붙인다)
    private int streak;                          // 이번 도전에서 이긴 판 수 (1승 = 1점)
    private long? deadline;
    private int? shownSeconds;
    private long battleStartedAt, battleEndedAt;
    private int turn;
    private bool startingNextBattle, withdrawingPlayer, showingHistory;
    private int historyPage;
    private (int Width, int Height) windowSize;
    private (int Player, int Ally, int OpponentLeft, int OpponentRight)? drawnHp;

    public DoubleBattleState(PokemonCatalogResponse catalog, string firstStateJson)
    {
        this.catalog = catalog;
        view = Parse(firstStateJson);
        typeChart = (catalog.TypeChart ?? []).ToDictionary(match => (match.Attack, match.Defense), match => match.Multiplier);
        damagingMoves = catalog.Moves.Where(move => move.Category is not (null or "변화")).Select(move => move.MoveId).ToHashSet();
        StartBattle(view);
        Notification = "2:2 AI 대전 시작! 팀원과 함께 AI를 쓰러뜨리세요.";
    }

    public override string? BgmPath => result switch { "WIN" => VictoryBgm, null => BattleBgm, _ => null };
    public override string? BgmOverridePath => result == null && !startingNextBattle && !withdrawingPlayer &&
        Active?.Pokemon is { CurrentHp: > 0 } pokemon && (long)pokemon.CurrentHp * 5 <= pokemon.MaxHp ? CriticalHealthBgm : null;
    protected override string Menu => "\n[2:2 AI 대전]";

    private static DoubleBattleView Parse(string json) => JsonSerializer.Deserialize<DoubleBattleView>(json)
        ?? throw new InvalidDataException("2:2 전투 화면 정보를 해석할 수 없습니다.");

    private TeamMemberView? Active => view.MyActive is int index ? view.Team[index] : null;

    private int? RemainingSeconds => deadline is long end && result == null
        ? (int)Math.Max(0, (end - Environment.TickCount64 + 999) / 1000) : null;

    public override void ShowMenu()
    {
        bool resized = windowSize != (Console.BufferWidth, Console.BufferHeight);
        if (startingNextBattle || (animations.HoldInformation && !resized && !showingHistory)) return;
        windowSize = (Console.BufferWidth, Console.BufferHeight);
        if (result is string ending)
        {
            var summary = new InGameRenderer.ResultSummary(turn, TimeSpan.FromMilliseconds(battleEndedAt - battleStartedAt),
                view.Team.Select(member => member.Pokemon).ToArray(), seenOpponents.Values.ToArray(), view.Opponents[0].TeamSize);
            string? notice = ColoredNotification;
            ConsoleRenderThreads.Information(() => InGameRenderer.DrawDoubleResult(ending, notice, summary));
            return;
        }

        shownSeconds = animations.IsBusy ? null : RemainingSeconds;
        if (showingHistory)
        {
            var history = (Lines: HistoryLines(), Page: historyPage, Seconds: shownSeconds);
            ConsoleRenderThreads.Information(() => InGameRenderer.DrawHistory(history.Lines, history.Page, history.Seconds));
            return;
        }

        long now = Environment.TickCount64;
        var snapshot = (View: DisplayView(now), Log: log.ToArray(), Sides: logSides.ToArray(), Command: Command(),
            Prompt: Prompt(), Notice: ColoredNotification, Seconds: shownSeconds);
        ConsoleRenderThreads.Information(() => InGameRenderer.DrawDoubleBattle(snapshot.View, snapshot.Notice,
            snapshot.Log, snapshot.Sides, snapshot.Prompt, snapshot.Command, snapshot.Seconds));
        QueueFrame(now);
    }

    public override void UpdateTimer()
    {
        if (animations.IsBusy || startingNextBattle) return;
        if (RemainingSeconds is int seconds && seconds != shownSeconds)
        {
            shownSeconds = seconds;
            ConsoleRenderThreads.Information(() => InGameRenderer.UpdateTimer(seconds));
        }
    }

    // 이기면 같은 팀으로 다음 전투(진행하기), 지거나 비기면 포켓몬부터 다시 고르는 재도전
    private string? BusyText() => animations.IsSwitching ? "포켓몬을 교체하는 중입니다..."
        : animations.IsSummoning ? "포켓몬을 소환하는 중입니다..."
        : animations.IsMegaEvolving ? "포켓몬이 메가진화하는 중입니다..." : null;

    private string Prompt() => BusyText() ?? menu switch
    {
        DoubleMenu.Main => "행동을 선택하세요: ",
        DoubleMenu.Fight => "기술 번호를 선택하세요(0 : 취소): ",
        DoubleMenu.Target => "대상을 선택하세요(0 : 뒤로): ",
        DoubleMenu.MegaEvolution => "메가진화할 폼을 선택하세요(0 : 뒤로): ",
        DoubleMenu.Switch => "교체할 포켓몬의 번호를 선택하세요(0 : 취소): ",
        DoubleMenu.ForcedSwitch => "포켓몬이 쓰러졌습니다. 내보낼 포켓몬 번호: ",
        DoubleMenu.MoveSwitch => "기술 효과로 교체합니다. 내보낼 포켓몬 번호: ",
        DoubleMenu.Surrender => "항복하면 우리 편이 패배합니다. 1. 항복 0. 뒤로: ",
        DoubleMenu.Out => "내 포켓몬이 모두 쓰러졌습니다. 팀원의 전투를 지켜봅니다. (3. 항복)",
        _ => "팀원과 상대의 행동을 기다리고 있습니다. (3. 항복)"
    };

    private BattlePanelRenderer.Command Command() => new(menu.ToString(),
        menu is DoubleMenu.Switch or DoubleMenu.ForcedSwitch or DoubleMenu.MoveSwitch ? SwitchCandidates() : null,
        ShowBack: menu == DoubleMenu.Switch, SelectedMegaForm: selectedMegaForm, Busy: BusyText(),
        Targets: menu == DoubleMenu.Target ? TargetChoices(Active?.Moves[pendingMove - 1])
            .Select(choice => $"{choice.Number} {choice.Label}").ToArray() : null, IsDouble: true, MoveTargets: view.MoveTargets);

    // 대상 번호: 1 상대 왼쪽, 2 상대 오른쪽, 3 아군. 쓰러졌거나 빈 자리는 뺀다.
    private List<(int Number, string Label)> TargetChoices(MoveView? move = null)
    {
        var choices = new List<(int, string)>();
        for (int index = 0; index < view.Opponents.Length; index++)
            if (view.Opponents[index].Pokemon is { CurrentHp: > 0 } foe)
                choices.Add((index + 1, $"{(index == 0 ? "상대 왼쪽" : "상대 오른쪽")} {foe.Name} {Matchup(foe)}"));
        DoubleSlotView ally = view.Allies[1 - view.MySlot];
        if (ally.Pokemon is { CurrentHp: > 0 } partner)
            choices.Add((3, $"아군 {partner.Name} {Matchup(partner)}"));
        return choices;

        string Matchup(PokemonView target) => move == null || !damagingMoves.Contains(move.MoveId) ? ""
            : BattlePanelRenderer.EffectivenessLabel(target.Types.Aggregate(1.0,
                (product, type) => product * typeChart.GetValueOrDefault((move.Type.TypeId, type.TypeId), 1.0)));
    }

    private bool NeedsTarget(int moveIndex) => moveIndex < view.MoveTargets.Length &&
        view.MoveTargets[moveIndex] is "selected-pokemon" or "selected-pokemon-me-first" && TargetChoices().Count > 1;

    // 내 3마리 중 교체할 수 있는 번호(0부터): 지금 나와 있지 않고 쓰러지지 않은 포켓몬
    private List<int> SwitchCandidates() => Enumerable.Range(0, view.Team.Length)
        .Where(index => index != view.MyActive && view.Team[index].Pokemon.CurrentHp > 0).ToList();

    public override ClientState HandleServerMessage(string message)
    {
        long receivedAt = Environment.TickCount64;
        bool startsAnimation = message.StartsWith("DOUBLE_EFFECT ") || message.StartsWith("DOUBLE_STATUS ") ||
            message.StartsWith("DOUBLE_STAT ") || message.StartsWith("DOUBLE_HEAL ") || message.StartsWith("DOUBLE_MEGA ");
        if (message.StartsWith("DOUBLE_") || message.StartsWith("BATTLE_") || message.StartsWith("STREAK ") ||
            message.StartsWith("NEXT_BATTLE ") || message is "CHOOSE_ACTION" or "CHOOSE_SWITCH" or "CHOOSE_SWITCH_MIDTURN" or
                "WAIT_SWITCH" or "LOCKED" or "OUT" or "PLAYER_LEFT" or "PLAYER_CONTINUE" or "PLAYER_REMATCH")
        {
            animations.ExecuteOrQueue(() => ApplyServerMessage(message, receivedAt), startsAnimation);
            return this;
        }
        return ApplyServerMessage(message, receivedAt);
    }

    private ClientState ApplyServerMessage(string message, long receivedAt)
    {
        if (message.StartsWith("DOUBLE_STATE "))
        {
            DoubleBattleView next = Parse(message[13..]);
            if (startingNextBattle) StartBattle(next);
            else ApplyState(next);
            return this;
        }
        if (message.StartsWith("DOUBLE_MEGA "))
        {
            string[] parts = message.Split(' ', 3);
            if (parts.Length == 3 && TryPosition(parts[1], out BattlePosition position))
            {
                DoubleBattleView evolved = Parse(parts[2]);
                animations.PlayMegaEvolution(position, () => ApplySnapshot(evolved));
            }
            return this;
        }
        if (message.StartsWith("DOUBLE_"))
        {
            ApplyEffect(message.Split(' '));
            return this;
        }
        if (message.StartsWith("BATTLE_LOG "))
        {
            // 우리 편·상대 편 색은 줄이 들어온 순간의 우리 편 포켓몬 이름으로 나눈다.
            ourNames.UnionWith(view.Team.Select(member => member.Pokemon.Name));
            ourNames.UnionWith(view.Allies.Where(slot => slot.Pokemon != null).Select(slot => slot.Pokemon!.Name));
            log.Add(message[11..]);
            logSides.Add(BattleLogColor.SideOf(message[11..], ourNames));
            logTurns.Add(turn);
            return this;
        }
        if (message.StartsWith("BATTLE_"))
        {
            if (message.StartsWith("BATTLE_END "))
                return EndBattle(message, receivedAt);
            return this;
        }
        if (message is "CHOOSE_ACTION" or "CHOOSE_SWITCH" or "CHOOSE_SWITCH_MIDTURN" or "WAIT_SWITCH" or "LOCKED" or "OUT")
        {
            selectedMegaForm = null;
            menu = message switch
            {
                "CHOOSE_ACTION" => DoubleMenu.Main,
                "CHOOSE_SWITCH" => DoubleMenu.ForcedSwitch,
                "CHOOSE_SWITCH_MIDTURN" => DoubleMenu.MoveSwitch,
                "OUT" => DoubleMenu.Out,
                _ => DoubleMenu.Waiting
            };
            if (message == "LOCKED")
                Notification = "이번 턴은 행동이 정해져 있어서 고를 수 없습니다.";
            deadline = receivedAt + ActionTimeLimitSeconds * 1000L;
            return this;
        }
        if (message.StartsWith("STREAK ") && int.TryParse(message[7..], out int wins))
        {
            streak = wins;
            Notification = result == "WIN"
                ? $"{endNotice} {streak}연승! (+1점) 1. 진행하기를 고르면 같은 팀으로 다음 전투를 합니다."
                : $"{endNotice} 이번 도전 기록: {streak}연승";
            return this;
        }
        if (message.StartsWith("NEXT_BATTLE "))
        {
            // 같은 팀, HP·PP 모두 회복. 새 AI 팀의 첫 DOUBLE_STATE가 곧 온다.
            startingNextBattle = true;
            Notification = $"{message[12..]}번째 전투! 같은 팀으로 새 AI와 싸웁니다. (HP·PP 회복, 현재 {streak}연승)";
            return this;
        }
        switch (message)
        {
            case "CONTINUE_REQUESTED":
                Notification = "진행하기를 골랐습니다. 팀원을 기다립니다.";
                return this;
            case "PLAYER_CONTINUE":
                Notification = "팀원이 진행하기를 골랐습니다. 1. 진행하기를 고르면 다음 전투가 시작됩니다.";
                return this;
            case "REMATCH_REQUESTED":
                Notification = "재도전을 신청했습니다. 팀원을 기다립니다.";
                return this;
            case "PLAYER_REMATCH":
                Notification = "팀원이 재도전을 신청했습니다. 1. 재도전을 고르면 시작합니다.";
                return this;
            case "REMATCH_STARTED":
                Notification = "재도전! 포켓몬과 기술을 다시 선택하세요. 새로운 AI와 싸웁니다.";
                return ChangeState(new InGameState(catalog));
            case "LEFT":
                Notification = "방에서 나왔습니다.";
                return ChangeState(new LobbyState());
            case "PLAYER_LEFT":
                Notification = "팀원이 나갔습니다. 더 진행할 수 없습니다.";
                return this;
        }
        if (message.StartsWith("ERROR ") && menu == DoubleMenu.Waiting && result == null)
            menu = menuBeforeWaiting;
        return base.HandleServerMessage(message);
    }

    private static bool TryPosition(string text, out BattlePosition position) =>
        Enum.TryParse(text, out position) && position is BattlePosition.Player or BattlePosition.Ally or
            BattlePosition.OpponentLeft or BattlePosition.OpponentRight;

    private void ApplyEffect(string[] parts)
    {
        switch (parts[0])
        {
            case "DOUBLE_EFFECT" when parts.Length == 5 && int.TryParse(parts[1], out int typeId) &&
                TryPosition(parts[2], out BattlePosition source) && TryPosition(parts[3], out BattlePosition target) &&
                double.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out double multiplier):
                animations.PlayAttack(typeId, source, target, multiplier);
                break;
            case "DOUBLE_STATUS" when parts.Length == 3 && TryPosition(parts[2], out BattlePosition statusTarget):
                animations.PlayStatus(parts[1], statusTarget);
                break;
            case "DOUBLE_STAT" when parts.Length == 4 && int.TryParse(parts[1], out int statType) &&
                TryPosition(parts[3], out BattlePosition statTarget):
                animations.PlayStat(statType, statTarget, parts[2] == "UP");
                break;
            case "DOUBLE_HEAL" when parts.Length == 2 && TryPosition(parts[1], out BattlePosition healTarget):
                animations.PlayHealing(healTarget);
                break;
            case "DOUBLE_TURN" when parts.Length == 2 && int.TryParse(parts[1], out int nextTurn):
                turn = nextTurn;
                break;
        }
    }

    private void StartBattle(DoubleBattleView next)
    {
        startingNextBattle = false;
        result = null;
        menu = DoubleMenu.Waiting;
        deadline = null;
        battleStartedAt = Environment.TickCount64;
        turn = next.Turn;
        log.Clear();
        logSides.Clear();
        logTurns.Clear();
        ourNames.Clear();
        seenOpponents.Clear();
        BattlePosition arrivals = BattlePosition.None;
        long now = Environment.TickCount64;
        foreach (BattlePosition position in BattlePositions.SummonOrder)
        {
            animations.ResetFaint(position);
            hp[position].SetTarget(-1, 0, now);
            if (next.At(position).Pokemon is { CurrentHp: > 0 }) arrivals |= position;
        }
        view = next;
        ApplySnapshot(next);
        animations.StartSummon(arrivals);
    }

    private void ApplyState(DoubleBattleView next)
    {
        BattlePosition arrivals = BattlePosition.None, recalls = BattlePosition.None;
        foreach (BattlePosition position in BattlePositions.SummonOrder)
        {
            DoubleSlotView previous = view.At(position), incoming = next.At(position);
            if (incoming.Pokemon is not { CurrentHp: > 0 } ||
                (previous.Pokemon != null && previous.TeamIndex == incoming.TeamIndex)) continue;
            arrivals |= position;
            if (previous.Pokemon is { CurrentHp: > 0 }) recalls |= position;
        }
        if (arrivals == BattlePosition.None)
        {
            ApplySnapshot(next);
            return;
        }
        withdrawingPlayer = (arrivals & BattlePosition.Player) != 0;
        animations.PlaySwitch(arrivals, recalls, () => ApplySnapshot(next));
    }

    private void ApplySnapshot(DoubleBattleView next)
    {
        var faints = new List<(BattlePosition Position, int Rows)>();
        long now = Environment.TickCount64;
        foreach (BattlePosition position in BattlePositions.SummonOrder)
        {
            DoubleSlotView previous = view.At(position), incoming = next.At(position);
            PokemonView? pokemon = incoming.Pokemon;
            bool samePokemon = previous.TeamIndex == incoming.TeamIndex && previous.Pokemon != null && pokemon != null;
            if (!samePokemon || (previous.Pokemon is { CurrentHp: 0 } && pokemon is { CurrentHp: > 0 }))
                animations.ResetFaint(position);
            if (samePokemon && previous.Pokemon is { CurrentHp: > 0 } && pokemon is { CurrentHp: 0 })
                faints.Add((position, InGameRenderer.GetSpriteRows(pokemon, position.IsFriendly(), isDouble: true)));

            hp[position].SetTarget(pokemon == null ? -1 : incoming.TeamIndex, pokemon?.CurrentHp ?? 0, now);
            if (!position.IsFriendly() && pokemon != null)
                seenOpponents[incoming.TeamIndex] = pokemon;
        }
        view = next;
        turn = next.Turn;
        withdrawingPlayer = false;
        if (faints.Count == 0) return;
        menu = DoubleMenu.Waiting;
        animations.PlayFaint(faints);
    }

    private DoubleBattleView DisplayView(long now)
    {
        DoubleSlotView DisplaySlot(BattlePosition position)
        {
            DoubleSlotView slot = view.At(position);
            return slot.Pokemon is { } pokemon ? slot with { Pokemon = pokemon with { CurrentHp = hp[position].Value(now) } } : slot;
        }

        DoubleSlotView player = DisplaySlot(BattlePosition.Player), ally = DisplaySlot(BattlePosition.Ally);
        return view with
        {
            Allies = view.MySlot == 0 ? [player, ally] : [ally, player],
            Opponents = [DisplaySlot(BattlePosition.OpponentLeft), DisplaySlot(BattlePosition.OpponentRight)]
        };
    }

    public override void OnFrame()
    {
        if (startingNextBattle) return;
        if (windowSize != (Console.BufferWidth, Console.BufferHeight)) ShowMenu();
        if (result != null) return;

        long now = Environment.TickCount64;
        var values = (hp[BattlePosition.Player].Value(now), hp[BattlePosition.Ally].Value(now),
            hp[BattlePosition.OpponentLeft].Value(now), hp[BattlePosition.OpponentRight].Value(now));
        if (!showingHistory && drawnHp != values)
        {
            drawnHp = values;
            DoubleBattleView shown = DisplayView(now);
            ConsoleRenderThreads.Information(() => InGameRenderer.DrawDoubleInfoBoxes(shown));
        }
        if (!animations.IsFrameDue(now, view.Weather != null || view.Terrain != null)) return;
        if (animations.Update(now)) ShowMenu();
        else if (!showingHistory) QueueFrame(now);
    }

    private void QueueFrame(long now)
    {
        DoubleBattleView snapshot = view;
        BattleAnimationFrame frame = animations.CaptureFrame(now);
        ConsoleRenderThreads.Sprites(() => InGameRenderer.DrawDoubleBattleFrame(snapshot, frame, now));
    }

    private string[] HistoryLines() => BattleLogColor.HistoryLines(log, logSides, logTurns).ToArray();

    // BATTLE_END <WIN|LOSE|DRAW> [SURRENDER|LEFT|TIMEOUT]
    private ClientState EndBattle(string message, long receivedAt)
    {
        string[] parts = message.Split(' ');
        result = parts[1];
        battleEndedAt = receivedAt;
        showingHistory = false;
        menu = DoubleMenu.Waiting;
        deadline = null;
        Notification = endNotice = (parts[1], parts.Length < 3 ? "" : parts[2]) switch
        {
            ("WIN", _) => "승리! AI를 모두 쓰러뜨렸습니다.",
            (_, "SURRENDER") => "우리 편이 항복했습니다.",
            (_, "LEFT") => "팀원이 나가서 패배했습니다. 재도전은 할 수 없습니다.",
            (_, "TIMEOUT") => "제한시간 안에 선택하지 않아 패배했습니다.",
            ("DRAW", _) => "무승부입니다.",
            _ => "패배했습니다. 우리 편 포켓몬이 모두 쓰러졌습니다."
        };
        return this;
    }

    public override async Task<bool> HandleCommand(string input, StreamWriter writer, CancellationToken cancellationToken)
    {
        if (startingNextBattle || (animations.IsBusy && result == null)) return true;
        if (showingHistory)
        {
            if (input == InGameState.PreviousPageCommand) historyPage = Math.Max(0, historyPage - 1);
            else if (input == InGameState.NextPageCommand)
                historyPage = Math.Min(InGameRenderer.HistoryPageCount(HistoryLines().Length) - 1, historyPage + 1);
            else showingHistory = false;
            return true;
        }
        if (input == InGameState.HistoryCommand && result == null)
        {
            showingHistory = true;
            historyPage = InGameRenderer.HistoryPageCount(HistoryLines().Length) - 1;
            return true;
        }
        Notification = null;
        if (result != null)
        {
            if (input == "1") await writer.WriteLineAsync(result == "WIN" ? "CONTINUE" : "REMATCH");
            else if (input == "2") await writer.WriteLineAsync("LEAVE");
            else Notification = result == "WIN" ? "1. 진행하기 2. 나가기 중에서 선택하세요." : "1. 재도전 2. 나가기 중에서 선택하세요.";
            return true;
        }
        int.TryParse(input, out int number);
        switch (menu)
        {
            case DoubleMenu.Main:
                if (input == "1") menu = DoubleMenu.Fight;
                else if (input == "2")
                {
                    if (SwitchCandidates().Count == 0) Notification = "교체할 수 있는 포켓몬이 없습니다.";
                    else menu = DoubleMenu.Switch;
                }
                else if (input == "3") AskSurrender();
                else Notification = "1, 2, 3 중에서 선택하세요.";
                break;

            case DoubleMenu.Fight:
                int moveCount = Active?.Moves.Length ?? 0;
                MegaFormView[] megaForms = view.MegaForms ?? [];
                if (input == "0")
                {
                    selectedMegaForm = null;
                    menu = DoubleMenu.Main;
                }
                else if (number == 5 && megaForms.Length == 1)
                    selectedMegaForm = megaForms[0];
                else if (number == 5 && megaForms.Length > 1)
                    menu = DoubleMenu.MegaEvolution;
                else if (number < 1 || number > moveCount)
                    Notification = $"기술 번호 1~{moveCount}를 입력하세요.";
                else if (NeedsTarget(number - 1))
                {
                    pendingMove = number;
                    menu = DoubleMenu.Target;
                }
                else
                    await SendMove(writer, number, target: null);
                break;

            case DoubleMenu.Target:
                if (input == "0")
                    menu = DoubleMenu.Fight;
                else if (TargetChoices().All(choice => choice.Number != number))
                    Notification = "목록에 있는 대상 번호를 입력하세요.";
                else
                    await SendMove(writer, pendingMove, number);
                break;

            case DoubleMenu.MegaEvolution:
                MegaFormView[] forms = view.MegaForms ?? [];
                if (input == "0") menu = DoubleMenu.Fight;
                else if (number < 1 || number > forms.Length) Notification = "목록에 있는 메가진화 폼 번호를 입력하세요.";
                else
                {
                    selectedMegaForm = forms[number - 1];
                    menu = DoubleMenu.Fight;
                }
                break;

            case DoubleMenu.Switch or DoubleMenu.ForcedSwitch or DoubleMenu.MoveSwitch:
                if (input == "0" && menu == DoubleMenu.Switch)
                    menu = DoubleMenu.Main;
                else if (!SwitchCandidates().Contains(number - 1))
                    Notification = "목록에 있는 포켓몬 번호를 입력하세요.";
                else
                {
                    await writer.WriteLineAsync($"SWITCH {number}");
                    WaitForOthers();
                }
                break;

            case DoubleMenu.Surrender:
                if (input == "1") await writer.WriteLineAsync("SURRENDER");
                else if (input == "0") menu = menuBeforeSurrender;
                else Notification = "1. 항복 0. 뒤로 중에서 선택하세요.";
                break;

            default:   // Waiting, Out
                if (input == "3") AskSurrender();
                break;
        }
        return true;
    }

    private async Task SendMove(StreamWriter writer, int move, int? target)
    {
        string targetPart = target is int number ? $" TARGET {number}" : "";
        string mega = selectedMegaForm is { } form && (view.MegaForms ?? []).Contains(form) ? $" MEGA {form.PokemonId}" : "";
        await writer.WriteLineAsync($"USE_MOVE {move}{targetPart}{mega}");
        WaitForOthers();
    }

    private void AskSurrender()
    {
        menuBeforeSurrender = menu;
        menu = DoubleMenu.Surrender;
    }

    private void WaitForOthers()
    {
        menuBeforeWaiting = menu is DoubleMenu.Target or DoubleMenu.MegaEvolution ? DoubleMenu.Fight : menu;
        menu = DoubleMenu.Waiting;
    }
}
