using System.Globalization;
using System.Text.Json;
using Pokemon.Protocol;

namespace Client;

sealed class InGameState : ClientState
{
    private const int TeamSize = 3;
    private static readonly string TeamSelectBgm = Path.Combine("resources", "sounds", "Team Select Music.mp3");
    private static readonly string BattleBgm = Path.Combine("resources", "sounds", "Battle Music.mp3");
    private static readonly string CriticalHealthBgm = Path.Combine("resources", "sounds", "Critical Health Music.mp3");
    private static readonly string VictoryBgm = Path.Combine("resources", "sounds", "Victory.mp3");

    public override string? BgmPath => result switch
    {
        "WIN" => VictoryBgm,
        null => battle == null ? TeamSelectBgm : BattleBgm,
        _ => null
    };
    public override string? BgmOverridePath
    {
        get
        {
            if (battle == null || result != null || withdrawingPlayer) return null;
            PokemonView player = battle.Team[battle.Active].Pokemon;
            return player.CurrentHp > 0 && (long)player.CurrentHp * 5 <= player.MaxHp ? CriticalHealthBgm : null;
        }
    }

    // 전투 중 입력 단계
    // MoveSwitch: 유턴·볼트체인지·막말내뱉기·배턴터치를 쓴 뒤 턴 도중에 교체할 포켓몬을 고른다(CHOOSE_SWITCH_MIDTURN).
    private enum BattleMenu { Waiting, Main, Fight, MegaEvolution, Switch, ForcedSwitch, MoveSwitch, Surrender }

    protected override string Menu => "\n[게임 중]";
    private PokemonCatalogResponse? catalog;
    private int? generationFilter;
    private TypeView? typeFilter;
    private bool megaOnlyFilter;
    private string? searchFilter;   // 이름에 이 글자가 들어간 포켓몬만 보인다. 예: "피카"
    private int pokemonPage;        // 포켓몬 목록에서 보고 있는 쪽(0부터)
    private string? moveSearch;     // 이름에 이 글자가 들어가거나 타입 이름이 같은 기술만 보인다. 예: "펀치", "불꽃"
    private int movePage;           // 기술 목록에서 보고 있는 쪽(0부터)
    private Dictionary<int, MoveView>? movesById;
    private Dictionary<int, MoveView> MovesById => movesById ??= catalog!.Moves.ToDictionary(move => move.MoveId);
    private PokemonNumbers? numbers;
    private PokemonNumbers Numbers => numbers ??= new PokemonNumbers(catalog!.Pokemon);
    // 포켓몬 3마리를 먼저 모두 고른 뒤, 고른 순서대로 각 포켓몬의 기술을 최대 4개 고른다.
    private readonly List<PokemonCatalogEntry> pickedPokemon = new();
    private readonly List<PokemonSelection> team = new();   // 기술까지 고른 포켓몬
    private readonly List<int> selectedMoves = new();       // 지금 기술을 고르는 포켓몬의 기술

    // 지금 기술을 고르는 포켓몬. 포켓몬을 아직 다 고르지 않았거나 기술 선택이 끝났으면 null
    private PokemonCatalogEntry? MoveTarget =>
        pickedPokemon.Count == TeamSize && team.Count < TeamSize ? pickedPokemon[team.Count] : null;
    private bool submitted;
    // 팀 미리보기(TEAM_PREVIEW)를 받은 뒤 선봉을 고르는 중. chosenLead: 고른 팀 번호(1~3)
    private TeamPreview? preview;
    private int? chosenLead;
    private const int LeadTimeLimitSeconds = 30;   // 서버 RoomManager.LeadTimeLimitSeconds와 같다.

    private BattleView? battle;
    private bool withdrawingPlayer;
    private MegaFormView? selectedMegaForm;
    private BattleMenu menu = BattleMenu.Waiting;
    private BattleMenu menuBeforeWaiting = BattleMenu.Main;  // 서버가 선택을 거절하면 돌아갈 단계
    private BattleMenu menuBeforeSurrender = BattleMenu.Main; // 항복 확인에서 뒤로 가면 돌아갈 단계
    private string? result;                                   // "WIN", "LOSE" 또는 "DRAW"
    private readonly List<string> battleLog = new();
    // 결과 화면의 한 판 요약에 쓴다. 턴 수는 행동 선택 안내(CHOOSE_ACTION·LOCKED)를 받은 횟수다.
    private int turnCount;
    private long? battleStartedAt, battleEndedAt;
    private readonly List<PokemonView> seenOpponents = new();   // 본 상대 포켓몬의 마지막 모습(종마다 하나, 메가진화하면 메가 폼)
    private readonly BattleAnimationManager animations;

    // 선택 제한시간 (서버 RoomManager.Timer.cs와 같은 값). 서버는 남은 시간을 보내지 않으므로
    // 안내(포켓몬 목록, CHOOSE_ACTION 등)를 받은 순간부터 직접 센다. 시간 초과 판정은 서버가 한다.
    private const int TeamTimeLimitSeconds = 300, ActionTimeLimitSeconds = 60;
    private long? deadline;         // Environment.TickCount64 기준 마감 시각(ms). null이면 제한시간 없음
    private int? shownSeconds;      // 화면에 마지막으로 그린 남은 초

    private int? RemainingSeconds => deadline is long end && result == null
        ? (int)Math.Max(0, (end - Environment.TickCount64 + 999) / 1000) : null;

    private void StartTimer(int seconds, long? startedAt = null) =>
        deadline = (startedAt ?? Environment.TickCount64) + seconds * 1000L;

    // 재도전하면 서버가 포켓몬 목록을 다시 보내지 않으므로 이전 상태의 목록을 넘겨받는다.
    public InGameState(PokemonCatalogResponse? catalog = null)
    {
        this.catalog = catalog;
        animations = new BattleAnimationManager(SoundManager.Instance);
        if (catalog != null)
            StartTimer(TeamTimeLimitSeconds);   // 재도전: 포켓몬 선택 제한시간이 다시 시작된다.
    }

    public override void ShowMenu()
    {
        if (showingHistory && (battle == null || result != null))
            showingHistory = false;
        if (showingHistory)
        {
            shownSeconds = RemainingSeconds;
            var (lines, page, seconds) = (HistoryLines().ToArray(), historyPage, shownSeconds);
            ConsoleRenderThreads.Information(() => InGameRenderer.DrawHistory(lines, page, seconds));
            return;
        }
        if (battle != null && result == null && animations.HoldInformation) return;
        shownSeconds = RemainingSeconds;
        // 출력 스레드에는 이후 입력·서버 메시지로 바뀌지 않는 시점의 값만 전달한다.
        PokemonCatalogEntry? target = MoveTarget;
        InGameRenderer.PokemonListView? pokemonList = null;
        if (catalog != null && battle == null && result == null && !submitted && target == null)
        {
            // 창 높이에 맞춰 한 쪽만 보낸다. 창이 커져 쪽 수가 줄었으면 마지막 쪽으로 맞춘다.
            PokemonCatalogEntry[] choices = catalog.Pokemon.Where(MatchesPokemonFilters).ToArray();
            int size = InGameRenderer.PokemonPageSize();
            int pageCount = Math.Max(1, (choices.Length + size - 1) / size);
            pokemonPage = Math.Clamp(pokemonPage, 0, pageCount - 1);
            pokemonList = new(choices.Skip(pokemonPage * size).Take(size).ToArray(), choices.Length,
                pokemonPage, pageCount, generationFilter, typeFilter?.Name, megaOnlyFilter, searchFilter, Numbers);
        }
        InGameRenderer.MoveListView? moveList = null;
        if (catalog != null && battle == null && result == null && !submitted && target != null)
        {
            // 포켓몬 목록과 같이 창 높이에 맞춰 한 쪽만 보낸다.
            MoveView[] choices = MoveChoices(target);
            int size = InGameRenderer.MovePageSize();
            int pageCount = Math.Max(1, (choices.Length + size - 1) / size);
            movePage = Math.Clamp(movePage, 0, pageCount - 1);
            moveList = new(choices.Skip(movePage * size).Take(size).ToArray(), choices.Length,
                movePage, pageCount, moveSearch, target.LearnableMoveIds.Distinct().Count());
        }
        InGameRenderer.ResultSummary? summary = result != null && battle != null && battleStartedAt is long started
            ? new(turnCount, TimeSpan.FromMilliseconds((battleEndedAt ?? Environment.TickCount64) - started),
                battle.Team.Select(member => member.Pokemon).ToArray(), seenOpponents.ToArray(), TeamSize)
            : null;
        // 명령 창: 연출 중이면 안내만, 아니면 지금 입력 단계의 메뉴
        BattlePanelRenderer.Command? command = battle == null ? null : new(menu.ToString(),
            menu is BattleMenu.Switch or BattleMenu.ForcedSwitch or BattleMenu.MoveSwitch ? GetSwitchCandidates() : null,
            ShowBack: menu == BattleMenu.Switch, SelectedMegaForm: selectedMegaForm, Busy: BusyText(),
            MoveEffectiveness: battle.Team[battle.Active].Moves.Select(MoveEffectiveness).ToArray());
        var view = (Catalog: catalog, Names: pickedPokemon.Select(InGameRenderer.DisplayName).ToArray(),
            PokemonList: pokemonList, MoveList: moveList,
            Target: target, Moves: selectedMoves.ToArray(), Submitted: submitted, Battle: DisplayBattle(),
            Notice: ColoredNotification, Log: battleLog.ToArray(), LogSides: logSides.ToArray(), Prompt: GetPrompt(),
            Command: command, OpponentFainted: OpponentFainted, Preview: PreviewScreen(), Parties: PartyLine(),
            Result: result, Summary: summary, Seconds: shownSeconds);
        ConsoleRenderThreads.Information(() => InGameRenderer.Draw(
            view.Catalog, view.PokemonList, view.MoveList, view.Names, view.Target, view.Moves, view.Submitted, view.Battle, view.Notice,
            view.Log, view.LogSides, view.Prompt, view.Command, view.OpponentFainted, view.Preview, view.Parties, view.Result, view.Summary, view.Seconds));
        if (battle != null && result == null && !showingHistory)
            QueueBattleFrame(battle, Environment.TickCount64);
    }

    private int OpponentFainted => seenOpponents.Count(pokemon => pokemon.CurrentHp <= 0);

    // ---------- 기술 창의 상성 표시 ----------
    // 포켓몬 목록과 함께 받은 상성표로 지금 상대의 타입에 쓸 때의 배율을 계산한다. 변화기는 표시하지 않는다.
    // 특성·도구가 없으므로 타입만 본다. 프리즈드라이·중력 등 기술별 예외는 반영하지 않는 참고용 표시다.
    private Dictionary<(int Attack, int Defense), double>? typeChart;
    private double? MoveEffectiveness(MoveView move)
    {
        if (battle == null || catalog?.TypeChart == null) return null;
        string? category = MovesById.GetValueOrDefault(move.MoveId)?.Category;
        if (category is null or "변화") return null;
        typeChart ??= catalog.TypeChart.ToDictionary(matchup => (matchup.Attack, matchup.Defense), matchup => matchup.Multiplier);
        return battle.Opponent.Types.Aggregate(1.0,
            (product, type) => product * typeChart.GetValueOrDefault((move.Type.TypeId, type.TypeId), 1.0));
    }

    // ---------- HP 막대 줄어드는 연출 ----------
    // HP가 바뀌면 막대가 한 번에 떨어지지 않고 HpTweenMilliseconds 동안 줄어든다(늘어날 때도 같다).
    // 같은 포켓몬일 때만 이어서 줄이고, 교체로 포켓몬이 바뀌면 바로 새 HP를 보인다.
    private const int HpTweenMilliseconds = 600;
    private sealed class HpTween
    {
        public int Key = int.MinValue;
        public double From, To;
        public long Start;
        public int Value(long now)
        {
            double t = Math.Clamp((now - Start) / (double)HpTweenMilliseconds, 0, 1);
            double eased = 1 - (1 - t) * (1 - t);
            return (int)Math.Round(From + (To - From) * eased);
        }
        public bool Running(long now) => now - Start < HpTweenMilliseconds && From != To;
        public void SetTarget(int key, int hp, long now)
        {
            if (key != Key) { Key = key; From = To = hp; Start = now; return; }
            if (hp == (int)To) return;
            From = Value(now); To = hp; Start = now;
        }
    }
    private readonly HpTween playerHp = new(), opponentHp = new();
    private (int Player, int Opponent)? drawnHp;

    // 화면에 그릴 전투 정보. HP만 연출 중인 값으로 바꾼다(실제 판정·연출은 battle을 쓴다).
    private BattleView? DisplayBattle()
    {
        if (battle == null) return null;
        long now = Environment.TickCount64;
        TeamMemberView[] team = battle.Team.ToArray();
        TeamMemberView active = team[battle.Active];
        team[battle.Active] = active with { Pokemon = active.Pokemon with { CurrentHp = playerHp.Value(now) } };
        return battle with { Team = team, Opponent = battle.Opponent with { CurrentHp = opponentHp.Value(now) } };
    }

    private string? BusyText() => animations.IsSwitching ? "포켓몬을 교체하는 중입니다..."
        : animations.IsSummoning ? "포켓몬을 소환하는 중입니다..."
        : animations.IsMegaEvolving ? "포켓몬이 메가진화하는 중입니다..." : null;

    public override void UpdateTimer()
    {
        if (animations.IsBusy) return;
        if (RemainingSeconds is int seconds && seconds != shownSeconds)
        {
            shownSeconds = seconds;
            ConsoleRenderThreads.Information(() => InGameRenderer.UpdateTimer(seconds));
        }
    }

    private string GetPrompt() => BusyText() ?? menu switch
    {
        BattleMenu.Main => "행동을 선택하세요: ",
        BattleMenu.Fight => "공격할 기술의 번호를 선택하세요(0 : 취소): ",
        BattleMenu.MegaEvolution => "메가진화할 폼을 선택하세요(0 : 뒤로): ",
        BattleMenu.Switch => "교체할 포켓몬의 번호를 선택하세요(0 : 취소): ",
        BattleMenu.ForcedSwitch => "포켓몬이 쓰러졌습니다. 내보낼 포켓몬 번호: ",
        BattleMenu.MoveSwitch => "기술 효과로 교체합니다. 내보낼 포켓몬 번호: ",
        BattleMenu.Surrender => "항복하면 패배합니다. 1. 항복 0. 뒤로: ",
        _ => "상대방의 행동을 기다리고 있습니다. (3. 항복)"
    };

    // 교체할 수 있는 팀 번호(0부터): 출전 중이 아니고 쓰러지지 않은 포켓몬
    private List<int> GetSwitchCandidates() => battle == null ? new() : Enumerable.Range(0, battle.Team.Length)
        .Where(index => index != battle.Active && battle.Team[index].Pokemon.CurrentHp > 0).ToList();

    public override ClientState HandleServerMessage(string message)
    {
        long receivedAt = Environment.TickCount64;
        // 뒤따르는 HP·교체·승패를 먼저 표시하면 공격 연출이 중간에 사라지므로 순서대로 보관한다.
        // 결과 화면 안내(상대 퇴장·재도전 신청)도 BATTLE_END보다 먼저 적용되면 BATTLE_END가 지우므로 같은 줄에 세운다.
        if (battle != null &&
            (message.StartsWith("BATTLE_") ||
             message is "CHOOSE_ACTION" or "CHOOSE_SWITCH" or "CHOOSE_SWITCH_MIDTURN" or "WAIT_SWITCH" or "LOCKED"
                 or "PLAYER_LEFT" or "PLAYER_REMATCH"))
        {
            bool startsAnimation = message.StartsWith("BATTLE_EFFECT ") || message.StartsWith("BATTLE_STATUS ") ||
                message.StartsWith("BATTLE_STAT ") || message.StartsWith("BATTLE_BUFF ") || message.StartsWith("BATTLE_HEAL ") ||
                message.StartsWith("BATTLE_MEGA ");
            animations.ExecuteOrQueue(() => ApplyServerMessage(message, receivedAt), startsAnimation);
            return this;
        }
        return ApplyServerMessage(message, receivedAt);
    }

    private ClientState ApplyServerMessage(string message, long receivedAt)
    {
        // 2:2 AI 대전: 첫 화면 정보를 받으면 2:2 전투 화면으로 바뀐다 (Client/scripts/Double).
        if (message.StartsWith("DOUBLE_STATE ") && catalog != null)
            return ChangeState(new DoubleBattleState(catalog, message[13..]));
        if (message.StartsWith("POKEMON_CATALOG "))
        {
            catalog = CatalogCodec.Decode(message[16..]);   // Base64 → Brotli 압축 풀기 → JSON
            Notification = null;
            StartTimer(TeamTimeLimitSeconds);
            return this;
        }
        if (message.StartsWith("BATTLE_STATE "))
        {
            var nextBattle = JsonSerializer.Deserialize<BattleView>(message[13..])
                ?? throw new InvalidDataException("전투 화면 정보를 해석할 수 없습니다.");
            if (battle == null)
            {
                Notification = "양쪽 플레이어가 선봉을 정했습니다. 전투 시작!";
                preview = null;
                battleStartedAt = receivedAt;
                deadline = null;    // 포켓몬 선택 제한시간 끝. 행동 선택 제한시간은 CHOOSE_ACTION부터 센다.
                animations.StartSummon();
            }
            else
            {
                PokemonView previousPlayer = battle.Team[battle.Active].Pokemon;
                PokemonView nextPlayer = nextBattle.Team[nextBattle.Active].Pokemon;
                bool playerChanged = battle.Active != nextBattle.Active || previousPlayer.SpeciesId != nextPlayer.SpeciesId;
                bool opponentChanged = battle.Opponent.SpeciesId != nextBattle.Opponent.SpeciesId;
                if (playerChanged || opponentChanged)
                {
                    // 퇴장 중에는 위기 음악을 끄고, 새 포켓몬이 등장할 때 그 HP로 다시 판정한다.
                    withdrawingPlayer = playerChanged;
                    animations.PlaySwitch(playerChanged, opponentChanged, () => ApplyBattleSnapshot(nextBattle),
                        recallPlayer: previousPlayer.CurrentHp > 0, recallOpponent: battle.Opponent.CurrentHp > 0);
                    return this;
                }
            }
            ApplyBattleSnapshot(nextBattle);
            return this;
        }
        if (message.StartsWith("BATTLE_MEGA ") && battle != null)
        {
            string[] parts = message.Split(' ', 3);
            if (parts.Length == 3 && parts[1] is "SELF" or "OPPONENT")
            {
                var evolvedBattle = JsonSerializer.Deserialize<BattleView>(parts[2])
                    ?? throw new InvalidDataException("메가진화 결과를 해석할 수 없습니다.");
                animations.PlayMegaEvolution(parts[1] == "SELF", () => ApplyBattleSnapshot(evolvedBattle));
            }
            return this;
        }
        if (message.StartsWith("BATTLE_EFFECT "))
        {
            string[] effect = message.Split(' ', 6);
            if (effect.Length >= 5 && int.TryParse(effect[1], out int typeId))
            {
                double effectiveness = effect.Length == 6 && double.TryParse(effect[5],
                    NumberStyles.Float, CultureInfo.InvariantCulture, out double multiplier) ? multiplier : 1;
                animations.PlayAttack(typeId, effect[4] == "SELF", effectiveness);
            }
            return this;
        }
        if (message.StartsWith("BATTLE_STATUS "))
        {
            string[] effect = message.Split(' ');
            if (effect.Length == 3 && effect[2] is "SELF" or "OPPONENT")
                animations.PlayStatus(effect[1], effect[2] == "SELF");
            return this;
        }
        if (message.StartsWith("BATTLE_STAT "))
        {
            string[] effect = message.Split(' ');
            if (effect.Length == 4 && int.TryParse(effect[1], out int typeId) && typeId is >= 1 and <= 18 &&
                effect[2] is "UP" or "DOWN" && effect[3] is "SELF" or "OPPONENT")
                animations.PlayStat(typeId, effect[3] == "SELF", effect[2] == "UP");
            return this;
        }
        if (message.StartsWith("BATTLE_BUFF "))
        {
            string[] effect = message.Split(' ');
            if (effect.Length == 3 && int.TryParse(effect[1], out int typeId) && typeId is >= 1 and <= 18 &&
                effect[2] is "SELF" or "OPPONENT")
                animations.PlayStat(typeId, effect[2] == "SELF", raised: true);
            return this;
        }
        if (message is "BATTLE_HEAL SELF" or "BATTLE_HEAL OPPONENT")
        {
            animations.PlayHealing(message == "BATTLE_HEAL SELF");
            return this;
        }
        if (message.StartsWith("BATTLE_LOG "))
        {
            AddLog(message[11..]);
            return this;
        }
        if (message is "CHOOSE_ACTION" or "CHOOSE_SWITCH" or "CHOOSE_SWITCH_MIDTURN" or "WAIT_SWITCH" or "LOCKED")
        {
            selectedMegaForm = null;
            if (message is "CHOOSE_ACTION" or "LOCKED")
                turnCount++;
            menu = message switch
            {
                "CHOOSE_ACTION" => BattleMenu.Main,
                "CHOOSE_SWITCH" => BattleMenu.ForcedSwitch,
                "CHOOSE_SWITCH_MIDTURN" => BattleMenu.MoveSwitch,
                _ => BattleMenu.Waiting
            };
            if (message == "LOCKED")
                Notification = "이번 턴은 행동이 정해져 있어서 고를 수 없습니다.";   // 난동, 2턴 기술의 공격 턴, 반동으로 쉬는 턴
            // 내가 고르는 중이 아니면(WAIT_SWITCH, LOCKED) 상대가 고르는 데 남은 시간이다.
            StartTimer(ActionTimeLimitSeconds, receivedAt);
            return this;
        }
        if (message.StartsWith("BATTLE_END "))
        {
            // BATTLE_END <WIN|LOSE|DRAW> [SURRENDER|LEFT|TIMEOUT]: 항복·퇴장·시간 초과로 끝났으면 이유가 붙는다.
            string[] parts = message.Split(' ');
            result = parts[1];
            battleEndedAt = receivedAt;
            menu = BattleMenu.Waiting;
            Notification = parts.Length < 3 ? null : (parts[1], parts[2]) switch
            {
                ("LOSE", "SURRENDER") => "항복했습니다.",
                (_, "SURRENDER") => "상대방이 항복했습니다.",
                ("LOSE", "TIMEOUT") => "제한시간 안에 선택하지 않아 패배했습니다.",
                ("WIN", "TIMEOUT") => "상대방이 제한시간 안에 선택하지 않아 승리했습니다.",
                ("DRAW", "TIMEOUT") => "양쪽 모두 제한시간 안에 선택하지 않아 무승부입니다.",
                (_, "LEFT") => "상대방이 나가서 항복으로 처리되었습니다. 재도전은 할 수 없습니다.",
                _ => null
            };
            return this;
        }
        switch (message)
        {
            case "REMATCH_REQUESTED":
                Notification = "재도전을 신청했습니다. 상대방을 기다립니다.";
                return this;
            case "PLAYER_REMATCH":
                Notification = "상대방이 재도전을 신청했습니다. 1. 재도전을 고르면 시작합니다.";
                return this;
            case "REMATCH_STARTED":
                Notification = "재도전! 포켓몬과 기술을 다시 선택하세요.";
                return ChangeState(new InGameState(catalog));
            case "LEFT":
                Notification = "방에서 나왔습니다.";
                return ChangeState(new LobbyState());
            case "PLAYER_LEFT":
                Notification = result != null
                    ? "상대방이 나갔습니다. 재도전은 할 수 없습니다."
                    : "상대방이 나갔습니다.";
                return this;
        }
        if (message.StartsWith("TEAM_PREVIEW "))
        {
            preview = JsonSerializer.Deserialize<TeamPreview>(message[13..]);
            chosenLead = null;
            StartTimer(preview?.Seconds ?? LeadTimeLimitSeconds, receivedAt);
            SetServerMessage("상대 팀이 공개되었습니다. 선봉을 고르세요.", NoticeTone.Success);
            return this;
        }
        if (message == "LEAD_ACCEPTED")
        {
            SetServerMessage("선봉을 정했습니다. 상대방의 선택을 기다립니다.", NoticeTone.Success);
            return this;
        }
        if (message == "SELECTION_ACCEPTED")
        {
            SetServerMessage("선택 완료! 상대방 선택을 기다립니다.", NoticeTone.Success);
            return this;
        }
        if (message == "ROOM_CLOSED")
        {
            Notification = "방장이 나가서 방이 닫혔습니다.";
            return ChangeState(new LobbyState());
        }
        if (message.StartsWith("RETURN_TO_ROOM "))
        {
            string[] parts = message.Split(' ', 3);
            if (parts.Length == 3 && int.TryParse(parts[1], out int roomId))
                return ChangeState(new InRoomState(roomId, parts[2], isHost: true));   // 남은 내가 방장
        }
        if (message.StartsWith("ERROR ") && submitted && battle == null)
        {
            submitted = false;
            pickedPokemon.Clear();
            team.Clear();
            selectedMoves.Clear();
        }
        if (message.StartsWith("ERROR ") && battle != null && menu == BattleMenu.Waiting && result == null)
            menu = menuBeforeWaiting;
        return base.HandleServerMessage(message);
    }

    public override void OnFrame()
    {
        if (battle == null || result != null) return;
        long now = Environment.TickCount64;
        // HP 막대가 줄어드는 중이면 정보 상자만 다시 그린다.
        if (!showingHistory && (playerHp.Running(now) || opponentHp.Running(now) || drawnHp != (playerHp.Value(now), opponentHp.Value(now))))
        {
            var hp = (playerHp.Value(now), opponentHp.Value(now));
            if (drawnHp != hp)
            {
                drawnHp = hp;
                BattleView shown = DisplayBattle()!;
                int fainted = OpponentFainted;
                ConsoleRenderThreads.Information(() => InGameRenderer.DrawInfoBoxes(shown, fainted));
            }
        }
        if (!animations.IsFrameDue(now, backgroundAnimationActive: battle.Weather != null || battle.Terrain != null)) return;
        if (animations.Update(now)) ShowMenu();
        if (result == null && !showingHistory) QueueBattleFrame(battle, now);
    }

    private void QueueBattleFrame(BattleView view, long now)
    {
        BattleAnimationFrame frame = animations.CaptureFrame(now,
            playerAlive: view.Team[view.Active].Pokemon.CurrentHp > 0,
            opponentAlive: view.Opponent.CurrentHp > 0);
        ConsoleRenderThreads.Sprites(() => InGameRenderer.DrawBattleFrame(view, frame, now));
    }

    private void ApplyHealthEffects(BattleView next)
    {
        if (battle == null) return;

        PokemonView player = next.Team[next.Active].Pokemon;
        PokemonView previousPlayer = battle.Team[next.Active].Pokemon;
        bool playerFainted = previousPlayer.CurrentHp > 0 && player.CurrentHp == 0;
        bool opponentFainted = battle.Opponent.PokemonId == next.Opponent.PokemonId &&
            battle.Opponent.CurrentHp > 0 && next.Opponent.CurrentHp == 0;
        if (battle.Active != next.Active || (previousPlayer.CurrentHp == 0 && player.CurrentHp > 0))
            animations.ResetFaint(onPlayer: true);
        if (battle.Opponent.PokemonId != next.Opponent.PokemonId ||
            (battle.Opponent.CurrentHp == 0 && next.Opponent.CurrentHp > 0))
            animations.ResetFaint(onPlayer: false);
        if (playerFainted || opponentFainted)
        {
            // 교체 메뉴가 열려 있었더라도 사라지는 연출과 다음 안내를 마칠 때까지 대기한다.
            menu = BattleMenu.Waiting;
            animations.PlayFaint(playerFainted ? InGameRenderer.GetSpriteRows(player, onPlayer: true) : null,
                opponentFainted ? InGameRenderer.GetSpriteRows(next.Opponent, onPlayer: false) : null);
        }

    }

    private void ApplyBattleSnapshot(BattleView next)
    {
        ApplyHealthEffects(next);
        battle = next;
        long now = Environment.TickCount64;
        playerHp.SetTarget(next.Active, next.Team[next.Active].Pokemon.CurrentHp, now);
        opponentHp.SetTarget(next.Opponent.SpeciesId, next.Opponent.CurrentHp, now);
        int seen = seenOpponents.FindIndex(pokemon => pokemon.SpeciesId == next.Opponent.SpeciesId);
        if (seen >= 0) seenOpponents[seen] = next.Opponent;
        else seenOpponents.Add(next.Opponent);
        withdrawingPlayer = false;
    }

    public override async Task<bool> HandleCommand(
        string input, StreamWriter writer, CancellationToken cancellationToken)
    {
        if (animations.IsBusy && result == null) return true;
        Notification = null;

        if (result != null)
            await HandleResultInput(input, writer);
        else if (battle == null && input == LeaveCommand)
            await writer.WriteLineAsync("LEAVE");   // 팀 선택 중(팀을 낸 뒤 포함)에도 방에서 나갈 수 있다.
        else if (RemainingSeconds == 0)
            Notification = "제한시간이 지났습니다. 서버의 판정을 기다립니다.";
        else if (battle != null)
            await HandleBattleInput(input, writer);
        else if (catalog == null)
            Notification = "서버에서 포켓몬 목록을 받는 중입니다.";
        else if (submitted && SlotOf(input, SaveCommand) is string saveSlot)
            SaveParty(saveSlot);
        else if (submitted && preview != null)
            await HandleLeadInput(input, writer);
        else if (submitted)
            Notification = $"상대방의 선택을 기다리는 중입니다. 나가려면 {LeaveCommand}를 입력하세요.";
        else if (SlotOf(input, PartyCommand) is string partySlot)
            await LoadPartyAsync(partySlot, writer);
        else if (input == UndoCommand)
            UndoSelection();
        else if (MoveTarget is not PokemonCatalogEntry target)
            HandlePokemonSelection(input, catalog.Pokemon);
        else
            await HandleMoveSelection(input, target, writer);
        return true;
    }

    // 지금 포켓몬이 배울 수 있는 기술 중 검색에 맞는 것. 목록 순서는 기술 번호 순서다.
    private MoveView[] MoveChoices(PokemonCatalogEntry target) => target.LearnableMoveIds.Distinct()
        .Select(id => MovesById[id]).Where(MatchesMoveSearch).ToArray();

    private bool MatchesMoveSearch(MoveView move) => moveSearch == null ||
        move.Name.Contains(moveSearch, StringComparison.OrdinalIgnoreCase) || move.Type.Name == moveSearch;

    // 기술 고르기: 쪽 넘기기, 검색, 번호 또는 정확한 이름. 이름 일부만 입력하면 그 글자로 목록을 좁힌다.
    private async Task HandleMoveSelection(string input, PokemonCatalogEntry target, StreamWriter writer)
    {
        input = input.Trim();
        if (input is NextPageCommand or PreviousPageCommand)
        {
            TurnMovePage(input == NextPageCommand ? 1 : -1, target);
            return;
        }
        string[] parts = input.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.FirstOrDefault() == "검색")
        {
            string value = parts.Length > 1 ? parts[1].Trim() : "";
            if (value == "")
                Notification = "찾을 기술 이름이나 타입을 함께 입력하세요. 예: 검색 펀치 (끄기: 검색 0)";
            else if (value is "0" or "전체")
            {
                moveSearch = null;
                movePage = 0;
            }
            else
                SearchMoves(value, target);
            return;
        }

        if (!int.TryParse(input, out int id))
        {
            MoveView? named = target.LearnableMoveIds.Distinct().Select(moveId => MovesById[moveId])
                .FirstOrDefault(move => string.Equals(move.Name, input, StringComparison.OrdinalIgnoreCase));
            if (named == null)
            {
                SearchMoves(input, target);
                return;
            }
            id = named.MoveId;
        }

        if (id == 0)
        {
            int[] moveIds = target.LearnableMoveIds.Distinct().ToArray();
            bool chooseAll = moveIds.Length < PokemonSelection.MaxMoves;
            if (!chooseAll)
                Random.Shared.Shuffle(moveIds);
            selectedMoves.Clear();
            selectedMoves.AddRange(moveIds.Take(PokemonSelection.RequiredMoveCount(moveIds.Length)));
            Notification = $"{InGameRenderer.DisplayName(target)}의 {(chooseAll ? "선택한 기술" : "무작위 기술")}: " +
                string.Join(" / ", selectedMoves.Select(moveId => MovesById[moveId].Name));
            await CompleteMoveSelectionAsync(target, writer);
        }
        else if (!target.LearnableMoveIds.Contains(id))
            Notification = "선택한 포켓몬이 배울 수 있는 기술 번호를 입력하세요.";
        else if (selectedMoves.Contains(id))
            Notification = "이미 선택한 기술입니다. 다른 기술을 선택하세요.";
        else
        {
            // 같은 검색 결과에서 여러 개를 고를 수 있게 검색은 그대로 둔다.
            selectedMoves.Add(id);
            if (selectedMoves.Count == PokemonSelection.RequiredMoveCount(target.LearnableMoveIds.Length))
                await CompleteMoveSelectionAsync(target, writer);
        }
    }

    private void SearchMoves(string text, PokemonCatalogEntry target)
    {
        string? previous = moveSearch;
        moveSearch = text;
        int count = MoveChoices(target).Length;
        if (count == 0)
        {
            moveSearch = previous;
            Notification = $"이름에 '{text}'{TextRenderer.Josa(text, "이", "가")} 들어가거나 타입이 '{text}'인 기술이 없습니다.";
            return;
        }
        movePage = 0;
        Notification = $"'{text}' 검색 결과 {count}개. 번호나 이름을 입력하세요. (검색 해제: 검색 0)";
    }

    private void TurnMovePage(int delta, PokemonCatalogEntry target)
    {
        int size = InGameRenderer.MovePageSize();
        int pageCount = Math.Max(1, (MoveChoices(target).Length + size - 1) / size);
        int next = Math.Clamp(movePage + delta, 0, pageCount - 1);
        if (next == movePage)
            Notification = delta > 0 ? "마지막 쪽입니다." : "첫 쪽입니다.";
        movePage = next;
    }

    // 기술을 고르는 포켓몬이 바뀌면 기술 목록을 첫 쪽, 검색 없음으로 돌린다.
    private void ResetMoveList()
    {
        moveSearch = null;
        movePage = 0;
    }

    // 팀 미리보기에서 선봉 고르기. 한 번 고르면 바꿀 수 없다.
    private async Task HandleLeadInput(string input, StreamWriter writer)
    {
        if (chosenLead != null)
            Notification = "선봉을 이미 골랐습니다. 상대방의 선택을 기다립니다.";
        else if (!int.TryParse(input, out int lead) || lead is < 1 or > TeamSize)
            Notification = $"선봉으로 내보낼 포켓몬 번호(1~{TeamSize})를 입력하세요.";
        else
        {
            chosenLead = lead;
            await writer.WriteLineAsync($"LEAD {lead}");
        }
    }

    // 팀 미리보기 화면에 보일 것. 상성 참고표는 특성·도구 없이 타입만 본다.
    //   Give[i][j]: 내 i번 포켓몬이 가진 공격 기술 중 상대 j번에게 가장 좋은 배율(공격 기술이 없으면 null)
    //   Take[i][j]: 상대 j번의 타입으로 된 기술을 내 i번이 받을 때 가장 큰 배율
    private InGameRenderer.PreviewView? PreviewScreen()
    {
        if (preview == null || catalog == null || battle != null || result != null) return null;
        PokemonCatalogEntry Entry(int id) => catalog.Pokemon.First(entry => entry.PokemonId == id);
        PokemonCatalogEntry[] mine = preview.Mine.Select(Entry).ToArray(), opponent = preview.Opponent.Select(Entry).ToArray();
        MoveView[][] mineMoves = mine.Select(entry => team.FirstOrDefault(member => member.PokemonId == entry.PokemonId)?.MoveIds
            .Select(id => MovesById[id]).ToArray() ?? []).ToArray();
        typeChart ??= (catalog.TypeChart ?? []).ToDictionary(m => (m.Attack, m.Defense), m => m.Multiplier);
        double Multiplier(int attack, IEnumerable<TypeView> defense) =>
            defense.Aggregate(1.0, (product, type) => product * typeChart.GetValueOrDefault((attack, type.TypeId), 1.0));
        double?[][] give = mineMoves.Select(moves => opponent.Select(target =>
        {
            var damaging = moves.Where(move => move.Category is "물리" or "특수").ToArray();
            return damaging.Length == 0 ? (double?)null : damaging.Max(move => Multiplier(move.Type.TypeId, target.Types));
        }).ToArray()).ToArray();
        double[][] take = mine.Select(me => opponent.Select(target =>
            target.Types.Max(type => Multiplier(type.TypeId, me.Types))).ToArray()).ToArray();
        return new(mine, mineMoves.Select(moves => moves.Select(move => move.Name).ToArray()).ToArray(), opponent, give, take, chosenLead);
    }

    // 팀 선택 화면의 명령. 포켓몬·기술 번호와 겹치지 않게 글자로 입력한다.
    public const string UndoCommand = "취소", LeaveCommand = "나가기";

    // 마지막 선택 하나를 되돌린다. 기술 → 이전 포켓몬의 기술 전체 → 고른 포켓몬 순서로 거슬러 올라간다.
    // 팀을 서버에 낸 뒤에는 되돌릴 수 없다.
    private void UndoSelection()
    {
        if (selectedMoves.Count > 0)
        {
            int moveId = selectedMoves[^1];
            selectedMoves.RemoveAt(selectedMoves.Count - 1);
            Notification = $"{catalog!.Moves.First(move => move.MoveId == moveId).Name} 선택을 취소했습니다.";
        }
        else if (team.Count > 0)
        {
            // 기술 선택을 마친 포켓몬으로 돌아가면 그 포켓몬의 기술을 처음부터 다시 고른다.
            team.RemoveAt(team.Count - 1);
            ResetMoveList();
            Notification = $"{InGameRenderer.DisplayName(pickedPokemon[team.Count])}의 기술을 다시 고릅니다.";
        }
        else if (pickedPokemon.Count > 0)
        {
            PokemonCatalogEntry removed = pickedPokemon[^1];
            pickedPokemon.RemoveAt(pickedPokemon.Count - 1);
            ResetMoveList();
            Notification = $"{InGameRenderer.DisplayName(removed)}{TextRenderer.Josa(removed.FormName ?? removed.Name, "을", "를")} 팀에서 뺐습니다.";
        }
        else
            Notification = "되돌릴 선택이 없습니다.";
    }

    private bool MatchesPokemonFilters(PokemonCatalogEntry pokemon) =>
        (generationFilter == null || pokemon.Generation == generationFilter) &&
        (typeFilter == null || pokemon.Types.Any(type => type.TypeId == typeFilter.TypeId)) &&
        (!megaOnlyFilter || pokemon.CanMegaEvolve) &&
        (searchFilter == null || InGameRenderer.DisplayName(pokemon).Contains(searchFilter, StringComparison.OrdinalIgnoreCase));

    private static bool IsPokemonFilter(string? word) => word is "세대" or "타입" or "메가진화" or "검색";

    // 포켓몬 목록 쪽 넘기기 명령
    public const string NextPageCommand = "다음", PreviousPageCommand = "이전";

    private void HandlePokemonSelection(string input, PokemonCatalogEntry[] pokemon)
    {
        input = input.Trim();
        if (input is NextPageCommand or PreviousPageCommand)
        {
            TurnPage(input == NextPageCommand ? 1 : -1, pokemon);
            return;
        }
        string[] parts = input.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (IsPokemonFilter(parts.FirstOrDefault()))
        {
            ApplyPokemonFilters(parts, pokemon);
            return;
        }

        // 화면 번호(25, 720-1)·폼 번호(10086)·이름이 정확히 맞으면 필터와 관계없이 고른다.
        PokemonCatalogEntry? choice;
        if (Numbers.Find(input) is PokemonCatalogEntry numbered)
            choice = numbered;
        else if (int.TryParse(input, out int id))
            choice = pokemon.FirstOrDefault(p => p.PokemonId == id);
        else
        {
            // 같은 이름이 여러 폼에 있으면 지금 보이는 목록에서 먼저 찾는다.
            PokemonCatalogEntry[] matches = FindByName(pokemon.Where(MatchesPokemonFilters), input);
            if (matches.Length == 0)
                matches = FindByName(pokemon, input);
            if (matches.Length > 1)
            {
                Notification = "같은 이름의 포켓몬이 여러 마리 있습니다. 목록의 번호나 폼을 포함한 이름을 입력하세요.";
                return;
            }
            choice = matches.FirstOrDefault();
            if (choice == null)
            {
                SearchPokemon(input, pokemon);   // 이름 일부를 입력했으면 그 글자가 들어간 포켓몬만 보여 준다.
                return;
            }
        }

        if (choice == null)
            Notification = "목록에 있는 포켓몬 번호나 이름을 입력하세요.";
        else if (pickedPokemon.Any(p => p.SpeciesId == choice.SpeciesId))
            Notification = "이미 팀에 있는 포켓몬입니다. 같은 포켓몬은 폼이 달라도 한 마리만 넣을 수 있습니다.";
        else if (choice.LearnableMoveIds.Length == 0)
            Notification = "배울 수 있는 기술이 있는 포켓몬을 선택하세요.";
        else
        {
            pickedPokemon.Add(choice);
            // 다음 포켓몬은 다른 이름으로 찾을 것이므로 검색만 풀고 첫 쪽부터 보여 준다. 세대·타입 필터는 남긴다.
            searchFilter = null;
            pokemonPage = 0;
        }
    }

    private static PokemonCatalogEntry[] FindByName(IEnumerable<PokemonCatalogEntry> pokemon, string name)
    {
        var matches = pokemon.Where(p => string.Equals(InGameRenderer.DisplayName(p), name, StringComparison.OrdinalIgnoreCase)).ToArray();
        return matches.Length > 0 ? matches
            : pokemon.Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    private void SearchPokemon(string text, PokemonCatalogEntry[] pokemon)
    {
        string? previous = searchFilter;
        searchFilter = text;
        int count = pokemon.Count(MatchesPokemonFilters);
        if (count == 0)
        {
            searchFilter = previous;
            bool filtered = generationFilter != null || typeFilter != null || megaOnlyFilter;
            Notification = $"이름에 '{text}'{TextRenderer.Josa(text, "이", "가")} 들어간 포켓몬이 없습니다." +
                (filtered ? " 세대·타입·메가진화 필터를 풀고 다시 찾아 보세요." : "");
            return;
        }
        pokemonPage = 0;
        Notification = $"'{text}' 검색 결과 {count}마리. 번호를 입력하세요. (검색 해제: 검색 0)";
    }

    private void TurnPage(int delta, PokemonCatalogEntry[] pokemon)
    {
        int size = InGameRenderer.PokemonPageSize();
        int pageCount = Math.Max(1, (pokemon.Count(MatchesPokemonFilters) + size - 1) / size);
        int next = Math.Clamp(pokemonPage + delta, 0, pageCount - 1);
        if (next == pokemonPage)
            Notification = delta > 0 ? "마지막 쪽입니다." : "첫 쪽입니다.";
        pokemonPage = next;
    }

    private void ApplyPokemonFilters(string[] parts, PokemonCatalogEntry[] pokemon)
    {
        // 입력한 조건을 모두 확인한 뒤 함께 적용한다.
        int? nextGenerationFilter = generationFilter;
        TypeView? nextTypeFilter = typeFilter;
        bool nextMegaOnlyFilter = megaOnlyFilter;
        string? nextSearchFilter = searchFilter;
        var seen = new HashSet<string>();
        for (int i = 0; i < parts.Length;)
        {
            string filter = parts[i++];
            if (!IsPokemonFilter(filter) || !seen.Add(filter))
            {
                Notification = "필터는 한 번씩 입력하세요. 예: 세대 3 타입 물 메가진화 검색 리자";
                return;
            }

            string value = i < parts.Length && !IsPokemonFilter(parts[i]) ? parts[i++] : "";
            bool clear = value is "0" or "전체";
            if (filter == "세대")
            {
                if (clear)
                    nextGenerationFilter = null;
                else
                {
                    int[] generations = pokemon.Select(p => p.Generation).Where(g => g > 0).Distinct().Order().ToArray();
                    if (!int.TryParse(value, out int generation) || !generations.Contains(generation))
                    {
                        Notification = generations.Length > 0
                            ? $"세대 번호를 입력하세요 ({string.Join(", ", generations)}). 해제하려면 세대 0을 입력하세요."
                            : "서버에서 세대 정보를 받지 못했습니다.";
                        return;
                    }
                    nextGenerationFilter = generation;
                }
            }
            else if (filter == "타입")
            {
                if (clear)
                    nextTypeFilter = null;
                else
                {
                    var types = pokemon.SelectMany(p => p.Types).DistinctBy(type => type.TypeId).OrderBy(type => type.TypeId).ToArray();
                    nextTypeFilter = Array.Find(types, type => type.Name == value);
                    if (nextTypeFilter == null)
                    {
                        Notification = "타입 이름을 입력하세요. " + string.Join(", ", types.Select(type => type.Name));
                        return;
                    }
                }
            }
            else if (filter == "검색")
            {
                if (value == "")
                {
                    Notification = "찾을 이름을 함께 입력하세요. 예: 검색 리자 (해제: 검색 0)";
                    return;
                }
                nextSearchFilter = clear ? null : value;
            }
            else if (clear || value is "" or "1")
                nextMegaOnlyFilter = !clear;
            else
            {
                Notification = "메가진화만 보려면 메가진화, 해제하려면 메가진화 0을 입력하세요.";
                return;
            }
        }
        generationFilter = nextGenerationFilter;
        typeFilter = nextTypeFilter;
        megaOnlyFilter = nextMegaOnlyFilter;
        searchFilter = nextSearchFilter;
        pokemonPage = 0;
    }

    private async Task CompleteMoveSelectionAsync(PokemonCatalogEntry pokemon, StreamWriter writer)
    {
        team.Add(new PokemonSelection(pokemon.PokemonId, selectedMoves.ToArray()));
        selectedMoves.Clear();
        ResetMoveList();
        if (team.Count == TeamSize)
            await SubmitTeamAsync(writer);
    }

    private async Task SubmitTeamAsync(StreamWriter writer)
    {
        await writer.WriteLineAsync("SELECT_TEAM " + JsonSerializer.Serialize(team));
        submitted = true;
        // 마지막으로 낸 팀은 '최근' 칸에 저절로 저장한다. 저장에 실패해도 게임은 계속한다.
        if (PartyStore.Save(PartyStore.RecentSlot, team) == null)
            parties = PartyStore.Load();
    }

    // ---------- 파티 저장 ----------
    // 팀 선택 화면에서 '파티 1'(또는 '파티 최근')로 저장한 팀을 불러와 바로 낸다.
    // 팀을 낸 뒤(기다림·미리보기·결과 화면)에는 '저장 1'~'저장 3'으로 이번 팀을 저장한다.
    public const string PartyCommand = "파티", SaveCommand = "저장";
    private Dictionary<string, PokemonSelection[]> parties = PartyStore.Load();

    // "파티 1" → "1", "파티" → "", 다른 명령이면 null
    private static string? SlotOf(string input, string command)
    {
        string[] parts = input.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 0 && parts[0] == command ? (parts.Length > 1 ? parts[1].Trim() : "") : null;
    }

    // 팀 선택 화면에 보일 저장한 파티 한 줄. 예: 1 리자몽·후파·피카츄 │ 2 비어 있음 │ ...
    private string PartyLine() => string.Join(" │ ", PartyStore.Slots.Select(slot => $"{slot} " +
        (parties.TryGetValue(slot, out var saved)
            ? string.Join("·", saved.Select(member => catalog?.Pokemon.FirstOrDefault(entry => entry.PokemonId == member.PokemonId)?.Name ?? "?"))
            : "비어 있음")));

    private async Task LoadPartyAsync(string slot, StreamWriter writer)
    {
        if (slot == "")
        {
            Notification = $"불러올 파티 칸을 함께 입력하세요. 예: {PartyCommand} 1, {PartyCommand} {PartyStore.RecentSlot}";
            return;
        }
        if (!parties.TryGetValue(slot, out var saved))
        {
            Notification = $"파티 {slot} 칸이 비어 있습니다.";
            return;
        }
        // 서버가 다시 검증하지만, 지금 고를 수 없는 포켓몬·기술이 들어 있으면 미리 알려 준다.
        var entries = saved.Select(member => catalog!.Pokemon.FirstOrDefault(entry => entry.PokemonId == member.PokemonId)).ToArray();
        bool valid = saved.Length == TeamSize && entries.All(entry => entry != null) &&
            entries.Select(entry => entry!.SpeciesId).Distinct().Count() == TeamSize &&
            saved.Zip(entries).All(pair => pair.First.MoveIds.Distinct().Count() == pair.First.MoveIds.Length &&
                pair.First.MoveIds.Length == PokemonSelection.RequiredMoveCount(pair.Second!.LearnableMoveIds.Length) &&
                pair.First.MoveIds.All(pair.Second.LearnableMoveIds.Contains));
        if (!valid)
        {
            Notification = $"파티 {slot}에 지금 고를 수 없는 포켓몬이나 기술이 있어 불러오지 못했습니다.";
            return;
        }
        pickedPokemon.Clear();
        pickedPokemon.AddRange(entries!);
        team.Clear();
        team.AddRange(saved);
        selectedMoves.Clear();
        ResetMoveList();
        await SubmitTeamAsync(writer);
    }

    private void SaveParty(string slot)
    {
        if (slot is not ("1" or "2" or "3"))
            Notification = $"저장할 칸 번호(1~3)를 함께 입력하세요. 예: {SaveCommand} 1";
        else if (team.Count != TeamSize)
            Notification = "저장할 팀이 없습니다.";
        else if (PartyStore.Save(slot, team) is string error)
            Notification = error;
        else
        {
            parties = PartyStore.Load();
            SetServerMessage($"이 팀을 파티 {slot}에 저장했습니다. 다음 팀 선택에서 '{PartyCommand} {slot}'로 불러옵니다.", NoticeTone.Success);
        }
    }

    private async Task HandleBattleInput(string input, StreamWriter writer)
    {
        if (showingHistory)
        {
            HandleHistoryInput(input);
            return;
        }
        if (input == HistoryCommand)
        {
            // 가장 최근 쪽부터 보여 준다.
            showingHistory = true;
            historyPage = InGameRenderer.HistoryPageCount(HistoryLines().Count) - 1;
            return;
        }
        int.TryParse(input, out int number);
        MegaFormView[] megaForms = battle!.MegaForms ?? [];
        switch (menu)
        {
            case BattleMenu.Main:
                if (number == 1)
                    menu = BattleMenu.Fight;
                else if (number == 2 && GetSwitchCandidates().Count == 0)
                    Notification = "교체할 수 있는 포켓몬이 없습니다.";
                else if (number == 2)
                    menu = BattleMenu.Switch;
                else if (number == 3)
                    AskSurrender();
                else
                    Notification = "1. 싸운다 2. 교체 3. 항복 중에서 선택하세요.";
                break;

            case BattleMenu.Surrender:
                if (number == 1)
                {
                    await writer.WriteLineAsync("SURRENDER");
                    menuBeforeWaiting = menuBeforeSurrender;
                    menu = BattleMenu.Waiting;
                }
                else if (input == "0")
                    menu = menuBeforeSurrender;
                else
                    Notification = "1. 항복 0. 뒤로 중에서 선택하세요.";
                break;

            case BattleMenu.Fight:
                int moveCount = battle.Team[battle.Active].Moves.Length;
                if (input == "0")
                {
                    selectedMegaForm = null;
                    menu = BattleMenu.Main;
                }
                else if (number == 5 && megaForms.Length == 1)
                    selectedMegaForm = megaForms[0];
                else if (number == 5 && megaForms.Length > 1)
                    menu = BattleMenu.MegaEvolution;
                else if (number < 1 || number > moveCount)
                    Notification = $"기술 번호 1~{moveCount}를 입력하세요.";
                else
                {
                    string mega = selectedMegaForm is { } form && megaForms.Contains(form) ? $" MEGA {form.PokemonId}" : "";
                    await writer.WriteLineAsync($"USE_MOVE {number}{mega}");
                    WaitForOpponent();
                }
                break;

            case BattleMenu.MegaEvolution:
                if (input == "0")
                    menu = BattleMenu.Fight;
                else if (number < 1 || number > megaForms.Length)
                    Notification = "목록에 있는 메가진화 폼 번호를 입력하세요.";
                else
                {
                    selectedMegaForm = megaForms[number - 1];
                    menu = BattleMenu.Fight;
                }
                break;

            case BattleMenu.Switch:
            case BattleMenu.ForcedSwitch:
            case BattleMenu.MoveSwitch:
                List<int> candidates = GetSwitchCandidates();
                if (input == "0" && menu == BattleMenu.Switch)
                    menu = BattleMenu.Main;
                else if (number < 1 || number > candidates.Count)
                    Notification = "목록에 있는 포켓몬 번호를 입력하세요.";
                else
                {
                    // 서버에는 팀 번호(1~3)를 보낸다.
                    await writer.WriteLineAsync($"SWITCH {candidates[number - 1] + 1}");
                    WaitForOpponent();
                }
                break;

            default:
                // 상대가 행동을 고르지 않고 기다리게 해도 항복하고 나갈 수 있다.
                if (number == 3)
                    AskSurrender();
                else
                    Notification = "상대방의 행동을 기다리는 중입니다.";
                break;
        }
    }

    private void AskSurrender()
    {
        menuBeforeSurrender = menu;
        menu = BattleMenu.Surrender;
    }

    // 결과 화면: 1. 재도전 2. 나가기
    private async Task HandleResultInput(string input, StreamWriter writer)
    {
        if (SlotOf(input, SaveCommand) is string slot)
        {
            SaveParty(slot);
            return;
        }
        switch (input)
        {
            case "1":
                await writer.WriteLineAsync("REMATCH");
                break;
            case "2":
                await writer.WriteLineAsync("LEAVE");
                break;
            default:
                Notification = $"1. 재도전 2. 나가기 중에서 선택하세요. ({SaveCommand} 1~3: 이번 팀 저장)";
                break;
        }
    }

    private void WaitForOpponent()
    {
        menuBeforeWaiting = menu is BattleMenu.Fight or BattleMenu.ForcedSwitch or BattleMenu.MoveSwitch ? menu : BattleMenu.Main;
        menu = BattleMenu.Waiting;
    }

    // 화면에는 최근 기록 몇 줄만 표시한다.
    // 기록은 전투가 끝날 때까지 모두 남긴다. 기록 창은 최근 몇 줄만, '기록' 명령은 전체를 턴별로 보여 준다.
    // 우리 편·상대 편 색은 줄이 들어온 순간의 우리 포켓몬 이름으로 나눈다.
    private void AddLog(string line)
    {
        if (battle != null)
            ourNames.UnionWith(battle.Team.Select(member => member.Pokemon.Name));
        battleLog.Add(line);
        logTurns.Add(turnCount);
        logSides.Add(BattleLogColor.SideOf(line, ourNames));
    }

    // ---------- 전체 기록 보기 ----------
    public const string HistoryCommand = "기록";
    private readonly List<int> logTurns = new();   // battleLog 각 줄이 나온 턴 (0이면 첫 턴 전)
    private readonly List<bool?> logSides = new(); // battleLog 각 줄이 우리 편(true)·상대 편(false)·그 밖(null) 이야기인지
    private readonly HashSet<string> ourNames = new();   // 지금까지 우리 편으로 나온 포켓몬 이름 (메가진화 전 이름도 남긴다)
    private bool showingHistory;
    private int historyPage;

    // 턴이 바뀌는 곳에 구분선을 넣은 전체 기록
    private List<string> HistoryLines()
    {
        var lines = new List<string>();
        int shownTurn = -1;
        for (int index = 0; index < battleLog.Count; index++)
        {
            if (logTurns[index] != shownTurn)
            {
                shownTurn = logTurns[index];
                lines.Add(shownTurn == 0 ? "── 전투 시작 ──" : $"── {shownTurn}턴 ──");
            }
            lines.Add(BattleLogColor.Paint(battleLog[index], logSides[index]));
        }
        return lines;
    }

    private void HandleHistoryInput(string input)
    {
        int pageCount = InGameRenderer.HistoryPageCount(HistoryLines().Count);
        if (input == PreviousPageCommand)
            historyPage = Math.Max(0, historyPage - 1);
        else if (input == NextPageCommand)
            historyPage = Math.Min(pageCount - 1, historyPage + 1);
        else
            showingHistory = false;   // 그 밖의 입력(Enter 포함)은 전투 화면으로 돌아간다.
    }
}
