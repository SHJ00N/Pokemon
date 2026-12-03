using Pokemon.Protocol;

// 전투 하나의 상태와 규칙. 방·접속을 모르고, 메시지는 Send로 그 편을 보는 사람에게만 보낸다.
// 기술 효과는 Battle.*.cs에 나누어 둔다.
sealed partial class Battle
{
    private readonly GameData data;
    public BattleSide HostSide { get; }
    public BattleSide GuestSide { get; }
    public Random Random { get; }                   // 방의 무작위 (--seed면 고정)
    public BattleOutcome? Outcome { get; private set; }   // CheckEnd가 Over를 돌려준 뒤에만 값이 있다

    public int TrickRoomTurns { get; set; }  // 트릭룸 남은 턴: 스피드가 느린 쪽이 먼저 행동
    // 날씨·필드 (Battle.Field.cs). 남은 턴이 0이면 없다.
    public string? Weather { get; set; }        // rain, sun, sand, hail
    public int WeatherTurns { get; set; }
    public string? Terrain { get; set; }        // grassy, misty, electric
    public int TerrainTurns { get; set; }
    public int GravityTurns { get; set; }       // 중력
    public int WonderRoomTurns { get; set; }    // 원더룸: 방어와 특수방어가 바뀐다.
    public int MudSportTurns { get; set; }      // 흙놀이: 전기 기술 위력 1/3
    public int WaterSportTurns { get; set; }    // 물놀이: 불꽃 기술 위력 1/3
    public int FairyLockTurns { get; set; }     // 페어리록: 교체할 수 없다.
    public bool IonDeluge { get; set; }         // 플라스마샤워: 이번 턴에 노말 기술이 전기 타입이 된다.
    // 이번 턴에 아직 기술을 쓰지 않은 쪽 (행동 순서). 턴 도중 교체를 기다리는 동안 남아 있다가 이어서 처리한다.
    public List<BattleSlot> TurnQueue { get; } = new();
    public int TurnNumber { get; set; }         // 전투 시작부터 센 턴 번호
    public int LastMoveIdThisTurn { get; set; } // 이번 턴에 마지막으로 성공한 기술 (크로스플레임·크로스썬더)
    public PokemonMoveInfo? LastExecutedMove { get; set; }  // 전투에서 마지막으로 나온 기술 (흉내쟁이)
    public int EchoedVoiceTurn { get; set; }    // 에코보이스를 마지막으로 쓴 턴과 이어서 쓴 횟수 (1~5)
    public int EchoedVoiceCount { get; set; }

    // 테스트용(--exact-log): 기록의 데미지·회복을 받는 편과 관계없이 실제 양으로 적는다(남은 HP로 줄이지도 않는다).
    // 테스트가 공격한 쪽 기록에서 데미지 숫자를 읽어 계산하므로 필요하다. 화면에는 쓰지 않는다.
    public bool ExactLog { get; init; }

    public Battle(GameData data, Random random, BattleSide host, BattleSide guest)
    {
        this.data = data;
        Random = random;
        HostSide = host;
        GuestSide = guest;
    }

    // 이 편의 플레이어들에게 보낸다. AI(접속 없음)에게는 보내지 않는다. 모드(1:1·2:2)의 안내도 이 길로 보낸다.
    public void Send(BattleSide side, string message)
    {
        foreach (BattlePlayer player in side.Players)
            Send(player, message);
    }

    // 플레이어 한 명에게만 보낸다 (2:2의 자기 자리 기준 화면·안내)
    public void Send(BattlePlayer player, string message) => player.Session?.QueueMessage(message);

    // 새 턴을 시작한다. 난동 기술·2턴 기술의 공격 턴·반동으로 쉬는 턴인 포켓몬은 행동을 자동으로 정한다(LOCKED).
    public void BeginTurn()
    {
        // 쓰러졌는데 내보낼 포켓몬이 없는 자리는 이번 턴부터 빈 자리다. (1:1에서는 그 전에 전투가 끝난다)
        foreach (BattleSlot slot in AllSlots)
            if (slot.Current.Hp == 0 && !slot.MustSwitch)
                slot.Vacant = true;
        if (ActiveSlots.Any(slot => slot.MustSwitch))
            return;
        foreach (BattleSlot slot in ActiveSlots)
        {
            BattlePokemon pokemon = slot.Current;
            if ((pokemon.LockedSlot ?? pokemon.ChargingSlot ?? pokemon.RechargeSlot) is int moveSlot)
                slot.ChosenMove = moveSlot;
        }
    }

    public bool AllChosen => ActiveSlots.All(slot => slot.HasChosen);

    // 한쪽(또는 양쪽)의 포켓몬이 모두 쓰러졌으면 승패를 정한다.
    // 턴 끝 데미지 등으로 양쪽 마지막 포켓몬이 함께 쓰러지면 무승부다.
    public TurnProgress CheckEnd()
    {
        bool hostAlive = HostSide.Team.Any(pokemon => pokemon.Hp > 0);
        bool guestAlive = GuestSide.Team.Any(pokemon => pokemon.Hp > 0);
        if (hostAlive && guestAlive)
            return TurnProgress.NextTurn;
        Outcome = hostAlive ? BattleOutcome.HostWins : guestAlive ? BattleOutcome.GuestWins : BattleOutcome.Draw;
        return TurnProgress.Over;
    }

    private void ApplyChosenMegaEvolution(BattleSlot side)
    {
        if (side.ChosenMegaForm is not PokemonInfo form || !GetMegaForms(side).Contains(form))
            return;

        side.ChosenMegaForm = null;
        string name = side.Current.Info.Name;
        side.Current.MegaEvolve(form);
        side.Owner.HasMegaEvolved = true;   // 메가진화는 플레이어마다 한 번
        SendBattleState(megaEvolved: side);
        LogPokemon(side, $"{WithJosa(name, "이", "가")} {WithJosa(form.Name, "으로", "로")} 메가진화했다!");
    }

    public IReadOnlyList<PokemonInfo> GetMegaForms(BattleSlot side)
    {
        BattlePokemon pokemon = side.Current;
        // 레쿠쟈는 화룡점정을 알고 있어야 메가진화한다(6세대 ORAS).
        bool knowsRequiredMove = !data.MegaRequiredMoveByBaseId.TryGetValue(pokemon.Info.Id, out int requiredMove) ||
            pokemon.Moves.Any(slot => slot.Move.Id == requiredMove);
        return !side.Owner.HasMegaEvolved && pokemon.Hp > 0 && !pokemon.Transformed && knowsRequiredMove
            ? data.MegaFormsByBaseId.GetValueOrDefault(pokemon.Info.Id) ?? [] : [];
    }

    // 양쪽이 모두 행동을 고른 뒤(AllChosen) 한 턴을 처리한다. 교체 → 공격(우선도, 스피드 순) → 턴 끝 처리 순서다.
    public TurnProgress ResolveTurn()
    {
        BattleSlot[] slots = ActiveSlots.ToArray();
        TurnNumber++;
        if (IsDouble)
            Send(HostSide, $"DOUBLE_TURN {TurnNumber}");
        LastMoveIdThisTurn = 0;
        foreach (BattleSide team in new[] { HostSide, GuestSide })
        {
            team.FaintedLastTurn = team.FaintedThisTurn;
            team.FaintedThisTurn = false;
        }
        foreach (BattleSlot side in slots)
        {
            side.TurnActor = side.Current;
            side.Current.ClearTurnRecord();
        }

        // 따라가때리기: 상대가 교체하려고 하면 교체하기 전에 위력 2배로 공격한다. 쓰러지면 교체하지 않고 턴 끝에 다시 고른다.
        var pursued = new HashSet<BattleSlot>();
        foreach (BattleSlot side in slots)
        {
            BattleSlot pursuer = DefaultTarget(side);
            if (side.ChosenSwitch == null || pursuer.ChosenMove is not int slot || pursuer.Struggling ||
                pursuer.Current.Moves[slot - 1].Move.Id != PursuitMoveId || pursuer.Current.RechargeSlot != null)
                continue;
            side.Current.SwitchingOut = true;
            ApplyChosenMegaEvolution(pursuer);   // 메가진화를 골랐으면 따라가때리기보다 먼저 메가진화한다.
            pursuer.ChosenTarget = side;         // 교체하려는 포켓몬을 노린다.
            ExecuteMove(pursuer, movesLast: false);
            side.Current.SwitchingOut = false;
            pursued.Add(pursuer);
            SendBattleState();
            if (side.Current.Hp == 0)
                side.ChosenSwitch = null;
        }

        foreach (BattleSlot side in slots)
        {
            if (side.ChosenSwitch is not int index)
                continue;
            string previous = side.Current.Info.Name;
            ChangeActive(side, index);
            string next = side.Current.Info.Name;
            Log(side, $"돌아와, {previous}! 가라, {next}!",
                $"상대가 {WithJosa(previous, "을", "를")} 거두고 {WithJosa(next, "을", "를")} 내보냈다!");
            ApplyEntryHazards(side);
            SendBattleState();
        }

        // 우선도가 높은 기술 → 스피드가 빠른 포켓몬(트릭룸이면 느린 포켓몬) → 같으면 무작위
        List<BattleSlot> attackers = slots
            .Where(side => side.ChosenMove != null && !pursued.Contains(side))
            .OrderByDescending(side => side.Struggling ? 0 : side.Current.Moves[side.ChosenMove!.Value - 1].Move.Priority)
            .ThenByDescending(side => TrickRoomTurns > 0 ? -GetSpeed(side) : GetSpeed(side))
            .ThenBy(_ => Random.Next())
            .ToList();

        foreach (BattleSlot side in slots)
            side.TurnActor = side.Current;     // 교체해서 나온 포켓몬 (이번 턴의 기록은 교체할 때 지워졌다)
        // 힘껏펀치: 턴이 시작될 때 기합을 모은다. 기술을 쓰기 전에 공격을 맞으면 실패한다.
        foreach (BattleSlot side in attackers)
        {
            BattlePokemon pokemon = side.Current;
            if (!side.Struggling && pokemon.Moves[side.ChosenMove!.Value - 1].Move.Id == FocusPunchMoveId &&
                pokemon.RechargeSlot == null && !pokemon.SkyDropped)
                LogPokemon(side, $"{WithJosa(pokemon.Info.Name, "은", "는")} 기합을 모으기 시작했다!");
        }

        // 메가진화 (6세대): 교체가 끝난 뒤, 어느 기술보다도 먼저 빠른 포켓몬부터 메가진화한다.
        // 그래서 상대가 먼저 공격해도 메가진화한 모습으로 맞는다. 행동 순서는 위에서 메가진화 전 스피드로 이미 정했다.
        foreach (BattleSlot side in slots
                     .OrderByDescending(side => TrickRoomTurns > 0 ? -GetSpeed(side) : GetSpeed(side)).ToArray())
            ApplyChosenMegaEvolution(side);

        TurnQueue.Clear();
        TurnQueue.AddRange(attackers);
        return ContinueTurn();
    }

    // 남은 행동을 순서대로 처리하고 턴을 끝낸다. 유턴·배턴터치 등으로 턴 도중에 교체할 포켓몬을 골라야 하면
    // 그 자리에서 멈추고(AwaitingMidTurnSwitch), 고르면 CompleteMidTurnSwitch가 다시 부른다.
    private TurnProgress ContinueTurn()
    {
        while (TurnQueue.Count > 0)
        {
            BattleSlot side = TurnQueue[0];
            TurnQueue.RemoveAt(0);
            // 드래곤테일 등으로 강제 교체되어 나온 포켓몬은 이번 턴에 행동하지 않는다.
            if (!ReferenceEquals(side.Current, side.TurnActor))
                continue;
            ExecuteMove(side, movesLast: TurnQueue.Count == 0);
            // 각 공격의 HP·상태·능력치 결과를 다음 공격 효과보다 먼저 보낸다.
            SendBattleState();
            if (side.SwitchingMidTurn)
                return TurnProgress.AwaitingMidTurnSwitch;
        }

        EndOfTurn();

        foreach (BattleSlot slot in AllSlots)
        {
            slot.ChosenMove = null;
            slot.ChosenMegaForm = null;
            slot.ChosenSwitch = null;
            slot.ChosenTarget = null;
            slot.Struggling = false;
        }
        SendBattleState();
        return CheckEnd();
    }

    // 출전 포켓몬을 바꾼다. 나가는 포켓몬의 일시 상태와, 그 포켓몬 때문에 걸린 상대의 헤롱헤롱이 풀린다.
    private void ChangeActive(BattleSlot side, int index)
    {
        side.Current.OnSwitchOut();
        foreach (BattleSlot opponent in OpposingSide(side.Side).Slots)
            opponent.Current.Infatuated = false;
        side.Active = index;
        side.Current.OnSwitchIn();
    }

    // 6세대 데미지 공식 (특성, 아이템은 반영하지 않음). HP는 바꾸지 않는다.
    // hit: 연속기의 몇 번째 타격인지. 명중 판정은 첫 타에서만 하고, 트리플킥은 매번 판정하며 위력이 10·20·30으로 오른다.
    // user: 공격하는 포켓몬 (미래예지처럼 지금 나와 있지 않은 포켓몬의 공격일 때만 준다)
    // spread: 대상이 둘 이상인 범위 기술 (데미지 0.75배, 6세대 더블배틀)
    private (bool Supported, bool Hit, int Damage, double Effectiveness, bool Critical) CalculateDamage(
        BattleSlot attackerSide, BattleSlot defenderSide, PokemonMoveInfo move, int hit = 1, BattlePokemon? user = null,
        bool spread = false)
    {
        BattlePokemon attacker = user ?? attackerSide.Current, defender = defenderSide.Current;
        // 변화 기술은 데미지가 없다.
        if (move.Category == "변화")
            return (false, true, 0, 1, false);

        // 정해진 데미지를 주는 기술 (일격필살·지구던지기·카운터 등): 효과가 없는지만 본다.
        // 일격필살은 명중률 30으로 랭크에 영향을 받지 않는다(같은 레벨).
        if (FixedDamage(attacker, defender, move) is int fixedDamage)
        {
            bool ohko = OhkoMoveIds.Contains(move.Id);
            bool lockedOn = ReferenceEquals(attacker.LockOnTarget, defender);
            if (ohko ? !lockedOn && Random.Next(100) >= 30 : !AccuracyCheck(attacker, defender, move))
                return (true, false, 0, 1, false);
            return TypeMultiplier(move, defender) == 0
                ? (true, true, 0, 0, false)
                : (true, true, Math.Max(1, fixedDamage), 1, false);
        }

        if (BasePower(attackerSide, defenderSide, attacker, move, hit) is not int power)
            return (false, true, 0, 1, false);

        bool tripleKick = move.Id == TripleKickMoveId;
        if ((hit == 1 || tripleKick) &&
            !AccuracyCheck(attacker, defender, move, ignoreEvasion: IgnoreStageMoveIds.Contains(move.Id)))
            return (true, false, 0, 1, false);
        if (tripleKick)
            power *= hit;

        // 발버둥은 타입이 없어 상성 1배, 자속 보정도 없다.
        double effectiveness = move.Id == StruggleMoveId ? 1 : TypeMultiplier(move, defender);
        // 플라잉프레스: 격투와 비행 상성을 곱한다. 싱크로노이즈: 같은 타입이 없으면 효과가 없다.
        if (move.Id == FlyingPressMoveId)
            effectiveness *= TypeMultiplier(move with { TypeId = TypeIdOf("비행") }, defender);
        if (move.Id == SynchronoiseMoveId && !SharesType(attacker, defender))
            effectiveness = 0;
        // 프리폴은 비행 타입에게 데미지를 주지 않는다(6세대).
        if (effectiveness == 0 || (move.Id == SkyDropMoveId && HasType(defender, "비행")))
            return (true, true, 0, 0, false);
        // 공중·땅속·물속에 숨은 상대를 맞히면 위력 2배 (바람일으키기·회오리, 지진·매그니튜드, 파도타기·바다회오리)
        if (DoubleOnHiddenMoveIds.Contains(move.Id) && defender.Hidden is Air or Underground or Underwater)
            power *= 2;

        // 충전: 전기 기술 위력 2배, 한 번 쓰면 끝난다.
        if (attacker.ChargeTurns > 0 && HasTypeName(move.TypeId, "전기"))
        {
            power *= 2;
            attacker.ChargeTurns = 0;
        }
        bool physical = move.Category == "물리";
        bool critical = RollCritical(attacker, defenderSide, data.MoveMetaById.GetValueOrDefault(move.Id)?.CritRate ?? 0);
        // 속임수는 상대의 공격과 공격 랭크로, 사이코쇼크 등은 상대의 방어로 계산한다. 야금야금·성스러운칼은 상대 랭크를 무시한다.
        BattlePokemon attackSource = move.Id == FoulPlayMoveId ? defender : attacker;
        bool targetsDefense = physical || DefenseTargetMoveIds.Contains(move.Id);
        int attackStage = attackSource.GetStage(physical ? Stat.Attack : Stat.SpAttack);
        int defenseStage = IgnoreStageMoveIds.Contains(move.Id) ? 0 : defender.GetStage(targetsDefense ? Stat.Defense : Stat.SpDefense);
        // 급소에 맞으면 공격 쪽의 불리한 랭크와 방어 쪽의 유리한 랭크를 무시한다.
        if (critical)
        {
            attackStage = Math.Max(0, attackStage);
            defenseStage = Math.Min(0, defenseStage);
        }
        int attack = (int)((physical ? attackSource.Attack : attackSource.SpAttack) * StageMultiplier(attackStage));
        // 원더룸: 방어와 특수방어 실제 능력치가 바뀐다 (랭크는 그대로). 모래바람: 바위 타입 특수방어 1.5배
        bool useDefense = targetsDefense != WonderRoomTurns > 0;
        double defenseStat = useDefense ? defender.Defense : defender.SpDefense;
        if (!useDefense && Weather == Sand && HasType(defender, "바위"))
            defenseStat *= 1.5;
        int defense = Math.Max(1, (int)(defenseStat * StageMultiplier(defenseStage)));

        int damage = (2 * BattlePokemon.Level / 5 + 2) * power * attack / defense / 50 + 2;
        if (spread)
            damage = damage * 3 / 4;                          // 여러 대상을 맞히는 기술 0.75배
        damage = (int)(damage * FieldPowerModifier(attacker, defender, move));   // 날씨·필드·흙놀이·물놀이
        if (physical && attacker.Status == Burn && move.Id != FacadeMoveId)
            damage /= 2;                                      // 화상이면 물리 기술 데미지 절반 (객기는 그대로, 6세대)
        if (!critical && (physical ? defenderSide.Side.ReflectTurns : defenderSide.Side.LightScreenTurns) > 0)
            damage /= 2;                                      // 리플렉터·빛의장막 (급소면 무시)
        if (critical)
            damage = damage * 3 / 2;                          // 급소 1.5배 (6세대)
        damage = damage * Random.Next(85, 101) / 100;  // 난수 0.85~1.00
        if (attacker.Types.Contains(move.TypeId) && move.Id != StruggleMoveId)
            damage = damage * 3 / 2;                          // 자속 보정 1.5배
        damage = Math.Max(1, (int)(damage * effectiveness));  // 타입 상성

        return (true, true, damage, effectiveness, critical);
    }

    // multiHit: 연속기는 급소와 데미지를 타격마다 따로 알리므로 여기서는 상성만 적는다.
    // targetLabel: 2:2에서 누가 맞았는지 (예: "상대 갸라도스"). 1:1에서는 null
    private string DescribeMove(BattlePokemon attacker, BattleSlot defender, PokemonMoveInfo move,
        (bool Supported, bool Hit, int Damage, double Effectiveness, bool Critical) result, bool multiHit = false,
        string? targetLabel = null)
    {
        string text = $"{attacker.Info.Name}의 {move.Name}!";
        if (targetLabel != null) text += $" [{targetLabel}]";
        if (!result.Supported) return text + " (아직 구현되지 않은 기술이라 효과가 없었다)";
        if (move.Id == MagnitudeMoveId) text += $" 매그니튜드 {attacker.MagnitudeLevel}!";
        if (!result.Hit) return text + " 공격이 빗나갔다!";
        if (result.Effectiveness == 0) return text + " 효과가 없는 것 같다...";
        if (OhkoMoveIds.Contains(move.Id)) text += " 일격필살!";
        if (result.Critical && !multiHit) text += " 급소에 맞았다!";
        if (result.Effectiveness > 1) text += " 효과가 굉장했다!";
        else if (result.Effectiveness < 1) text += " 효과가 별로인 듯하다...";
        return multiHit ? text : text + " " + DamageNote(defender, result.Damage);
    }

    // 마지막 글자의 받침 유무에 따라 조사를 붙인다. 예: 마기라스를, 이상해씨를, 파이리가
    public static string WithJosa(string word, string afterFinal, string afterVowel)
    {
        char last = word[^1];
        bool hasFinal = last is >= '가' and <= '힣' && (last - '가') % 28 != 0;
        return word + (hasFinal ? afterFinal : afterVowel);
    }

    // 같은 사건을 행동한 편과 상대 편에게 각자의 시점으로 보낸다.
    // 문구 안의 데미지·회복 표시(DamageNote·HealNote)는 받는 편에 맞춰 채운다.
    public void Log(BattleSlot actor, string mine, string theirs)
    {
        BattleSide other = OpposingSide(actor.Side);
        Send(actor.Side, "BATTLE_LOG " + FillNotes(mine, actor.Side));
        Send(other, "BATTLE_LOG " + FillNotes(theirs, other));
    }

    // 기록의 데미지·회복 표시. 1:1에서는 그 포켓몬의 편에게는 실제 HP 변화량을, 상대에게는 최대 HP 대비 비율(%)을 보인다.
    // 상대 HP를 비율로만 보여 주는 1:1 정보 상자와 맞춘다. 2:2 화면은 모든 HP를 수치로 보이므로 늘 실제 양을 적는다.
    // 표시 자리에는 아래 표식을 넣고 Log에서 받는 편마다 바꾼다.
    // 표식: \u0001 편(H 방장 편, G 참가자 편) \u0002 최대 HP \u0002 형식 \u0002 머리말:양;머리말:양… \u0001
    private const char NoteStart = '\u0001', NoteSep = '\u0002';
    private static readonly System.Text.RegularExpressions.Regex NotePattern =
        new("\u0001([HG])\u0002(\\d+)\u0002(\\w+)\u0002([^\u0001]*)\u0001");

    // 기록을 남긴 뒤 HP를 깎는 곳에서 쓴다. 남은 HP보다 큰 데미지는 실제로 깎이는 만큼(남은 HP)으로 줄여 보인다.
    private string DamageNote(BattleSlot target, int damage) =>
        Note(target, "damage", [("", ExactLog ? damage : Math.Min(damage, target.Current.Hp))]);

    // 연속기처럼 이미 맞힌 뒤에 기록하는 곳에서 쓴다. 타격마다 실제로 준 데미지와 머리말(급소)을 받는다.
    private string DamageNote(BattleSlot target, IEnumerable<(string Prefix, int Amount)> hits) =>
        Note(target, "damage", hits);

    private string HealNote(BattleSlot target, int healed) => Note(target, "heal", [("", healed)]);

    private string Note(BattleSlot target, string kind, IEnumerable<(string Prefix, int Amount)> parts) =>
        $"{NoteStart}{SideTag(target.Side)}{NoteSep}{target.Current.MaxHp}{NoteSep}{kind}{NoteSep}" +
        string.Join(";", parts.Select(part => $"{part.Prefix}:{part.Amount}")) + NoteStart;

    private char SideTag(BattleSide side) => side == HostSide ? 'H' : 'G';

    private string FillNotes(string text, BattleSide viewer) => NotePattern.Replace(text, match =>
    {
        bool own = IsDouble || ExactLog || match.Groups[1].Value[0] == SideTag(viewer);
        int maxHp = Math.Max(1, int.Parse(match.Groups[2].Value));
        var amounts = match.Groups[4].Value.Split(';').Select(part =>
        {
            int colon = part.LastIndexOf(':');
            string prefix = part[..colon];
            int amount = int.Parse(part[(colon + 1)..]);
            // 비율은 반올림하되 조금이라도 변했으면 1% 이상으로 보인다.
            string value = own ? $"{amount}" : $"{(amount <= 0 ? 0 : Math.Max(1, (int)Math.Round(amount * 100.0 / maxHp)))}%";
            return prefix + value;
        });
        return match.Groups[3].Value == "heal"
            ? $"(+{string.Join(" + ", amounts)})"
            : $"({string.Join(" + ", amounts)} 데미지)";
    });

    // 양쪽 편의 모든 출전 자리 (방장 편 먼저)
    public IEnumerable<BattleSlot> AllSlots => HostSide.Slots.Concat(GuestSide.Slots);

    // 빈 자리가 아닌 자리 (행동을 고르고 행동 순서에 들어가는 자리)
    public IEnumerable<BattleSlot> ActiveSlots => AllSlots.Where(slot => !slot.Vacant);

    // 한 편에 자리가 둘 이상인 더블배틀인지 (2:2)
    public bool IsDouble => HostSide.Slots.Length > 1 || GuestSide.Slots.Length > 1;

    // 그 자리에 내보낼 수 있는 포켓몬: 주인이 맡은 포켓몬 중 살아 있고 같은 편 어느 자리에도 나와 있지 않은 팀 번호 (순서 유지)
    public IEnumerable<int> BenchOf(BattleSlot slot) => slot.Owner.TeamIndices.Where(index =>
        slot.Side.Team[index].Hp > 0 && slot.Side.Slots.All(other => other.Active != index));

    private static bool Alive(BattleSlot slot) => !slot.Vacant && slot.Current.Hp > 0;

    // 기술이 맞을 자리들 (DB MoveMeta.target). 하나를 노리는 기술은 고른 대상이 쓰러졌으면 다른 상대에게 간다.
    // 대상을 따로 정하지 않는 기술(자신·필드·편 효과 등)은 지금까지처럼 살아 있는 첫 상대를 대상으로 넘긴다.
    // 1:1에서는 언제나 상대 하나이고, 후보가 하나뿐이면 무작위를 부르지 않는다.
    public IReadOnlyList<BattleSlot> ResolveTargets(BattleSlot user, PokemonMoveInfo move)
    {
        List<BattleSlot> foes = OpposingSide(user.Side).Slots.Where(Alive).ToList();
        string target = data.MoveMetaById.GetValueOrDefault(move.Id)?.Target ?? "selected-pokemon";
        switch (target)
        {
            case "all-opponents":
                return foes;
            case "all-other-pokemon":
                return [.. foes, .. user.Side.Slots.Where(ally => ally != user && Alive(ally))];
            case "random-opponent":
                return foes.Count <= 1 ? foes : [foes[Random.Next(foes.Count)]];
            case "selected-pokemon" or "selected-pokemon-me-first"
                when user.ChosenTarget is { } chosen && chosen != user && Alive(chosen):
                return [chosen];
            default:
                return foes.Count > 0 ? [foes[0]] : [DefaultTarget(user)];
        }
    }

    public BattleSide OpposingSide(BattleSide side) => side == HostSide ? GuestSide : HostSide;

    // 대상을 고르지 않는 1:1에서 기술이 향하는 자리: 상대 편의 첫 자리
    public BattleSlot DefaultTarget(BattleSlot user) => OpposingSide(user.Side).Slots[0];
}
