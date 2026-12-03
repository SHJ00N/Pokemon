using Pokemon.Protocol;

// 2:2 AI 대전 진행: 우리 편(플레이어 둘, 자리 하나씩)과 AI 편(트레이너 하나, 자리 둘). 규칙 계산은 Battle이 한다.
// AI는 입력을 기다리지 않고 그 자리에서 고른다(AiBrain).
partial class RoomManager
{
    private bool IsDoubleRoom(ClientSession session) =>
        session.RoomId is int roomId && rooms.TryGetValue(roomId, out GameRoom? room) && room.Mode == RoomMode.DoubleAi;

    // 두 사람의 팀 선택이 끝나면 AI 팀을 만들어 전투를 시작한다.
    private void StartDoubleBattle(GameRoom room, PokemonSelection[] hostTeam, PokemonSelection[] guestTeam)
    {
        room.TeamDeadline = null;
        BattlePokemon[] ours = [.. hostTeam.Select(CreatePokemon), .. guestTeam.Select(CreatePokemon)];
        BattlePlayer[] players =
        [
            new BattlePlayer(room.Host, Enumerable.Range(0, hostTeam.Length).ToArray()),
            new BattlePlayer(room.Guest!, Enumerable.Range(hostTeam.Length, guestTeam.Length).ToArray())
        ];
        BattlePokemon[] aiTeam = AiTeamBuilder.Build(data, room.Random, fixedAiTeam);
        Console.WriteLine($"방 {room.Id} AI 팀: {string.Join(", ", aiTeam.Select(p =>
            $"{p.Info.Name}#{p.Info.Id}({string.Join("/", p.Moves.Select(slot => $"{slot.Move.Name}#{slot.Move.Id}"))})"))}");
        var ai = new BattleSide([new BattlePlayer(null, Enumerable.Range(0, aiTeam.Length).ToArray())], aiTeam, slotsPerPlayer: 2);
        Battle battle = room.Battle = new Battle(data, room.Random, new BattleSide(players, ours), ai) { ExactLog = exactLog };
        battle.SendBattleState();
        ProceedDouble(room, TurnProgress.NextTurn);
    }

    // roomsLock 안에서 호출한다. 이 플레이어가 맡은 자리가 있는 2:2 전투를 찾는다.
    private bool TryGetDoubleBattle(ClientSession session, out GameRoom room, out Battle battle, out BattleSlot me)
    {
        room = null!;
        battle = null!;
        me = null!;
        if (session.State is not InGameState || session.RoomId is not int roomId ||
            !rooms.TryGetValue(roomId, out GameRoom? found) || found.Battle is not { } current ||
            current.HostSide.Slots.FirstOrDefault(slot => slot.Owner.Session == session) is not { } slot)
            return false;
        (room, battle, me) = (found, current, slot);
        return true;
    }

    // target: 1·2 상대 왼쪽·오른쪽, 3 아군. 하나를 노리는 기술이 아니면 무시된다.
    private void UseMoveDouble(ClientSession session, int moveSlot, bool megaEvolve, int? megaFormId, int? target)
    {
        if (!TryGetDoubleBattle(session, out GameRoom room, out Battle battle, out BattleSlot me) || room.BattleOver ||
            me.Vacant || me.HasChosen || battle.AllSlots.Any(slot => slot.MustSwitch || slot.SwitchingMidTurn))
        {
            session.QueueMessage("ERROR 지금은 행동을 선택할 수 없습니다.");
            return;
        }
        if (!TryChooseMegaForm(session, battle, me, megaEvolve, megaFormId, out PokemonInfo? megaForm) ||
            !TryChooseMove(session, battle, me, moveSlot))
            return;

        BattleSlot? chosenTarget = null;
        if (target is int number)
        {
            BattleSlot[] foes = battle.OpposingSide(me.Side).Slots;
            chosenTarget = number == 3 ? me.Side.Slots.FirstOrDefault(slot => slot != me)
                : number - 1 < foes.Length ? foes[number - 1] : null;
            if (chosenTarget == null || chosenTarget.Vacant || chosenTarget.Current.Hp == 0)
            {
                session.QueueMessage("ERROR 고를 수 없는 대상입니다.");
                return;
            }
        }

        me.ChosenMove = moveSlot;
        me.ChosenTarget = chosenTarget;
        me.ChosenMegaForm = megaForm;
        if (battle.AllChosen)
            ProceedDouble(room, battle.ResolveTurn());
    }

    // teamSlot: 내 포켓몬 번호 (1~3)
    private void SwitchDouble(ClientSession session, int teamSlot)
    {
        if (!TryGetDoubleBattle(session, out GameRoom room, out Battle battle, out BattleSlot me) || room.BattleOver || me.Vacant)
        {
            session.QueueMessage("ERROR 지금은 교체할 수 없습니다.");
            return;
        }
        int[] mine = me.Owner.TeamIndices.ToArray();
        if (teamSlot > mine.Length || !battle.BenchOf(me).Contains(mine[teamSlot - 1]))
        {
            session.QueueMessage("ERROR 교체할 수 없는 포켓몬입니다.");
            return;
        }
        int index = mine[teamSlot - 1];

        // 유턴·배턴터치 등으로 턴 도중에 교체하는 중이면 교체하고 남은 턴을 이어서 처리한다.
        if (me.SwitchingMidTurn)
        {
            ProceedDouble(room, battle.CompleteMidTurnSwitch(me, index));
            return;
        }
        if (battle.AllSlots.Any(slot => slot.SwitchingMidTurn))
        {
            session.QueueMessage("ERROR 지금은 교체할 수 없습니다.");
            return;
        }
        // 쓰러진 포켓몬 대신 내보내는 교체는 턴을 쓰지 않는다.
        if (me.MustSwitch)
        {
            battle.SendInReplacement(me, index);
            ProceedDouble(room, battle.CheckEnd());
            return;
        }
        if (battle.AllSlots.Any(slot => slot.MustSwitch) || me.HasChosen)
        {
            session.QueueMessage("ERROR 지금은 교체할 수 없습니다.");
            return;
        }
        if (SwitchBlockedBy(battle, me) is string reason)
        {
            session.QueueMessage("ERROR " + reason);
            return;
        }

        me.ChosenSwitch = index;
        if (battle.AllChosen)
            ProceedDouble(room, battle.ResolveTurn());
    }

    // 이긴 뒤 진행하기: 둘 다 고르면 처음에 고른 포켓몬·기술로 다시 만들어(HP·PP·상태이상·랭크·메가진화가 처음 상태)
    // 새 AI 팀과 다음 전투를 시작한다. NEXT_BATTLE <몇 번째 전투>
    public void ContinueDouble(ClientSession session)
    {
        lock (roomsLock)
        {
            if (session.RoomId is not int roomId || !rooms.TryGetValue(roomId, out GameRoom? room) ||
                room.Mode != RoomMode.DoubleAi || !room.BattleOver || !room.LastBattleWon ||
                room.Guest == null || room.HostTeam is not { } hostTeam || room.GuestTeam is not { } guestTeam)
            {
                session.QueueMessage("ERROR 지금은 다음 전투로 넘어갈 수 없습니다.");
                return;
            }
            bool isHost = room.Host.Id == session.Id;
            if (isHost ? room.HostContinue : room.GuestContinue)
            {
                session.QueueMessage("ERROR 이미 진행하기를 골랐습니다.");
                return;
            }
            if (isHost) room.HostContinue = true;
            else room.GuestContinue = true;
            if (!room.HostContinue || !room.GuestContinue)
            {
                session.QueueMessage("CONTINUE_REQUESTED");
                (isHost ? room.Guest : room.Host).QueueMessage("PLAYER_CONTINUE");
                return;
            }

            room.HostContinue = room.GuestContinue = room.LastBattleWon = room.BattleOver = false;
            room.Host.QueueMessage($"NEXT_BATTLE {room.Streak + 1}");
            room.Guest.QueueMessage($"NEXT_BATTLE {room.Streak + 1}");
            Console.WriteLine($"방 {room.Id} 2:2 다음 전투 ({room.Streak + 1}번째)");
            StartDoubleBattle(room, hostTeam, guestTeam);
        }
    }

    public void SendRanking(ClientSession session)
    {
        lock (roomsLock)
            session.QueueMessage("RANKING " + System.Text.Json.JsonSerializer.Serialize(ranking.Top(10)));
    }

    // 한 사람이 항복하면 우리 편 전체가 진다.
    private void SurrenderDouble(ClientSession session)
    {
        if (!TryGetDoubleBattle(session, out GameRoom room, out Battle battle, out BattleSlot me) || room.BattleOver)
        {
            session.QueueMessage("ERROR 지금은 항복할 수 없습니다.");
            return;
        }
        room.BattleOver = true;
        battle.Send(me.Side, "BATTLE_END LOSE SURRENDER");
        Console.WriteLine($"방 {room.Id} 2:2 전투 종료 (항복: {session.Nickname})");
    }

    // 엔진이 플레이어 입력을 기다릴 때까지 진행시킨다. AI가 할 일(쓰러진 자리 채우기, 턴 도중 교체, 기술 고르기)은 바로 한다.
    private void ProceedDouble(GameRoom room, TurnProgress progress)
    {
        Battle battle = room.Battle!;
        while (true)
        {
            switch (progress)
            {
                case TurnProgress.Over:
                    room.BattleOver = true;
                    room.LastBattleWon = battle.Outcome == BattleOutcome.HostWins;
                    if (room.LastBattleWon)
                    {
                        // 1승 = 1점. 이길 때마다 두 사람의 최고 연승을 바로 기록해 둔다(도중에 나가도 남도록).
                        room.Streak++;
                        ranking.Record(room.Host.Nickname, room.Streak);
                        if (room.Guest != null)
                            ranking.Record(room.Guest.Nickname, room.Streak);
                    }
                    battle.Send(battle.HostSide, battle.Outcome switch
                    {
                        BattleOutcome.HostWins => "BATTLE_END WIN", BattleOutcome.GuestWins => "BATTLE_END LOSE", _ => "BATTLE_END DRAW"
                    });
                    battle.Send(battle.HostSide, $"STREAK {room.Streak}");
                    Console.WriteLine($"방 {room.Id} 2:2 전투 종료 (연승 {room.Streak})");
                    return;

                case TurnProgress.AwaitingMidTurnSwitch:
                    BattleSlot switching = battle.AllSlots.First(slot => slot.SwitchingMidTurn);
                    if (IsAi(switching))
                    {
                        progress = battle.CompleteMidTurnSwitch(switching, AiBrain.ChooseReplacement(battle, switching));
                        continue;
                    }
                    SendDoublePrompts(battle);
                    room.ActionDeadline = Deadline(actionTimeLimitSeconds);
                    return;

                default:
                    // AI 자리가 쓰러졌으면 바로 다음 포켓몬을 내보낸다(설치기로 또 쓰러지면 다시).
                    if (battle.ActiveSlots.FirstOrDefault(slot => IsAi(slot) && slot.MustSwitch) is { } fallen)
                    {
                        battle.SendInReplacement(fallen, AiBrain.ChooseReplacement(battle, fallen));
                        progress = battle.CheckEnd();
                        continue;
                    }
                    int vacant = battle.AllSlots.Count(slot => slot.Vacant);
                    battle.BeginTurn();
                    if (battle.AllSlots.Count(slot => slot.Vacant) != vacant)
                        battle.SendBattleState();   // 새로 빈 자리를 화면에 알린다.
                    if (!battle.ActiveSlots.Any(slot => slot.MustSwitch))
                        foreach (BattleSlot slot in battle.ActiveSlots.Where(slot => IsAi(slot) && !slot.HasChosen))
                            ChooseForAi(battle, slot);
                    SendDoublePrompts(battle);
                    room.ActionDeadline = Deadline(actionTimeLimitSeconds);
                    if (!battle.AllChosen)
                        return;
                    progress = battle.ResolveTurn();
                    break;
            }
        }
    }

    private static bool IsAi(BattleSlot slot) => slot.Owner.Session == null;

    private static void ChooseForAi(Battle battle, BattleSlot slot)
    {
        (slot.ChosenMove, slot.ChosenTarget, slot.Struggling) = AiBrain.ChooseAction(battle, slot);
    }

    // 플레이어마다 자기 자리 기준으로 안내한다. OUT: 내 포켓몬이 모두 쓰러져 팀원 혼자 싸우는 중
    private static void SendDoublePrompts(Battle battle)
    {
        foreach (BattleSlot slot in battle.AllSlots.Where(slot => !IsAi(slot)))
        {
            battle.Send(slot.Owner, slot.Vacant ? "OUT"
                : slot.SwitchingMidTurn ? "CHOOSE_SWITCH_MIDTURN"
                : battle.AllSlots.Any(other => other.SwitchingMidTurn) ? "WAIT_SWITCH"
                : slot.MustSwitch ? "CHOOSE_SWITCH"
                : battle.AllSlots.Any(other => other.MustSwitch) ? "WAIT_SWITCH"
                : slot.HasChosen ? "LOCKED" : "CHOOSE_ACTION");
        }
    }

    // 시간이 지나면 늦은 플레이어 대신 고른다: 교체를 기다리는 중이면 내보낼 수 있는 첫 포켓몬, 아니면 무작위 기술
    private void DoubleActionTimeout(GameRoom room)
    {
        Battle battle = room.Battle!;
        room.ActionDeadline = null;
        bool midTurn = battle.AllSlots.Any(slot => slot.SwitchingMidTurn);
        bool forcedSwitch = !midTurn && battle.AllSlots.Any(slot => slot.MustSwitch);
        BattleSlot[] late = battle.ActiveSlots.Where(slot => !IsAi(slot) &&
            (midTurn ? slot.SwitchingMidTurn : forcedSwitch ? slot.MustSwitch : !slot.HasChosen)).ToArray();
        if (late.Length == 0)
            return;
        foreach (BattleSlot slot in late)
        {
            if (midTurn || forcedSwitch)
            {
                battle.Log(slot, "시간 초과로 교체할 포켓몬을 자동 선택했다!", "상대가 시간 초과로 교체할 포켓몬을 자동 선택했다!");
                int replacement = battle.BenchOf(slot).First();
                if (midTurn)
                {
                    ProceedDouble(room, battle.CompleteMidTurnSwitch(slot, replacement));
                    return;
                }
                battle.SendInReplacement(slot, replacement);
            }
            else
            {
                ChooseForAi(battle, slot);
                string name = slot.Struggling ? data.MovesById[Battle.StruggleMoveId].Name : slot.Current.Moves[slot.ChosenMove!.Value - 1].Move.Name;
                string selected = Battle.WithJosa(name, "을", "를");
                battle.Log(slot, $"시간 초과로 {selected} 자동 선택했다!", $"상대가 시간 초과로 {selected} 자동 선택했다!");
            }
        }
        if (forcedSwitch)
            ProceedDouble(room, battle.CheckEnd());
        else if (battle.AllChosen)
            ProceedDouble(room, battle.ResolveTurn());
    }
}
