# 2:2 AI 대전 1단계 (방과 더블배틀 뼈대) 구현 계획

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans (영인이 고른 방식: 직접 실행, 단계마다 빌드, 끝에서 전체 테스트·검토 1회). Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 두 플레이어가 2:2 AI 방에 들어가 각자 3마리로 AI 6마리와 더블배틀을 끝까지 할 수 있게 한다(AI는 아직 무작위).

**Architecture:** 엔진(`Battle/`)에 자리별 대상 정하기·범위 기술 0.75배·빈 자리·플레이어별 교체 후보를 넣되 1:1 결과는 그대로 둔다(녹화 비교). 2:2 진행은 `Server/scripts/Double/`의 `RoomManager` 부분 클래스와 AI 클래스, 화면은 `Client/scripts/Double/`.

**Tech Stack:** C# .NET 10, Python 3 테스트(`tests/run_all.py --replay`).

**Spec:** [docs/design/2026-11-26-double-ai-battle.md](2026-11-26-double-ai-battle.md)

## Global Constraints

- 1:1의 프로토콜·로그 문구·메시지 순서를 바꾸지 않는다. `python tests/run_all.py --replay` → `전체: 통과`(녹화 13/13 같음)가 끝에서 성립해야 한다.
- 엔진에서 대상 후보가 하나뿐이면 무작위를 부르지 않는다(1:1의 시드 순서가 바뀌므로).
- 커밋 작성자는 YoungIn-12만, Claude 표기 없음. 커밋은 단계마다.
- 새 NuGet 패키지 없음. 테스트 포트 5078·5079 사용 금지. 주석·문서는 한국어.
- 작업 위치: `D:\영인\02_학교\Pokemon`(KYI(v2) 브랜치). 저장소 폴더 안에 작업용 복사본(worktree)을 만들지 않는다.

## Review Focus

1. **한 자리만 남은 편:** 우리 편 한 사람의 3마리가 모두 쓰러지면 그 자리는 비고, 남은 사람·AI는 계속 진행해야 한다(빈 자리를 기다리며 멈추지 않음). → Task 3 테스트 `test_partner_out`.
2. **고른 대상이 이미 쓰러짐:** 같은 턴에 먼저 쓰러진 상대를 노린 기술은 다른 상대에게 간다. → Task 3 `test_retarget`.
3. **AI 교체와 플레이어 교체가 겹침:** 같은 턴 끝에 AI 자리와 플레이어 자리가 함께 쓰러지면, AI는 바로 내보내고 플레이어만 고른 뒤 다음 턴으로 간다. → Task 3 `test_simultaneous_faint`.
4. **팀원 퇴장:** 2:2 전투 중 한 명이 나가면 남은 사람에게 `BATTLE_END LOSE LEFT`. → Task 3 `test_partner_leaves`.
5. **잘못된 대상:** 비어 있는 자리나 범위 밖 번호를 `TARGET`으로 보내면 ERROR, 1:1 방에서 `TARGET`은 무시. → Task 3 `test_invalid_target`.

---

### Task 1: 로비와 방 목록에 2:2 AI 방

**Files:**
- Modify: `Shared/GameMessages.cs` (`RoomSummary`에 `string Mode = "1v1"`)
- Modify: `Server/scripts/Lobby/GameRoom.cs` (`RoomMode Mode`), `Server/scripts/Lobby/RoomManager.cs` (`CreateRoom`, `SendRoomList`), `Server/scripts/States/LobbyState.cs` (명령 `2`)
- Modify: `Client/scripts/States/LobbyState.cs` (메뉴 4개, 방 목록에 종류 표시)
- Create: `tests/suites/double_lobby_test.py` (포트 5096)

**Interfaces:**
- Produces: `enum RoomMode { Single, DoubleAi }` (`Lobby/GameRoom.cs`), `GameRoom.Mode` (생성자 인자, 기본 `Single`)
- Produces: `RoomManager.CreateRoom(ClientSession session, RoomMode mode = RoomMode.Single)`
- Produces: `RoomSummary.Mode` = `"1v1"` | `"2v2ai"`
- 클라이언트 메뉴: `[로비] 1. 방 만들기 (1:1) 2. 2:2 AI 방 만들기 3. 방 목록 4. 종료` — `1`→서버 `1`, `2`→서버 `2`, `3`→방 목록, `4`→종료. 방 목록 줄: `{번호}. {이름의 방}  {1:1|2:2 AI}  {n}/2  {상태}`

- [ ] **Step 1:** `double_lobby_test.py`: 방장이 `2`를 보내 `CREATED`, 참가자가 `ROOM_LIST`에서 그 방의 `Mode == "2v2ai"` 확인, 입장(`JOINED`), 둘 다 준비 → 양쪽 `GAME_STARTED`·`POKEMON_CATALOG`. 1:1 방(`1`)은 `Mode == "1v1"`.
- [ ] **Step 2:** 실행 → FAIL(`2`가 ERROR).
- [ ] **Step 3:** 구현. 서버 로비 `2` → `CreateRoom(session, RoomMode.DoubleAi)`.
- [ ] **Step 4:** 빌드, 이 묶음 통과. 커밋 `"로비에 2:2 AI 방 만들기와 방 목록의 대전 종류"`

### Task 2: 엔진 — 자리 여러 개, 대상, 범위 기술, 빈 자리

**Files:**
- Modify: `Server/scripts/Battle/BattleSide.cs`, `BattleSlot.cs`, `Battle.cs`, `Battle.Status.cs`(ExecuteMove, Faint), `Battle.Switch.cs`(HasBench, ForceSwitch), 그 밖에 `DefaultTarget`을 기술 대상으로 쓰는 곳

**Interfaces:**
- Produces: `BattleSide(BattlePlayer[] players, BattlePokemon[] team, int slotsPerPlayer = 1)` — 플레이어마다 `slotsPerPlayer`개의 자리, k번째 자리의 첫 출전은 `player.TeamIndices[k]`.
- Produces: `BattleSlot.ChosenTarget` (`BattleSlot?`, 턴 끝에 초기화), `BattleSlot.Vacant` (`bool`: 쓰러졌고 내보낼 포켓몬이 없어 빈 자리)
- Produces: `Battle.ActiveSlots` (`IEnumerable<BattleSlot>`, `Vacant`가 아닌 자리), `Battle.IsDouble` (방장 편 자리가 2개 이상)
- Produces: `Battle.BenchOf(BattleSlot slot)` → `IEnumerable<int>`: 그 자리 주인의 `TeamIndices` 중 살아 있고 같은 편 어느 자리에도 나와 있지 않은 번호(순서 유지)
- Produces: `Battle.ResolveTargets(BattleSlot user, PokemonMoveInfo move)` → `IReadOnlyList<BattleSlot>`, `MoveMeta.Target`에 따라:
  - `selected-pokemon`·`selected-pokemon-me-first`: `ChosenTarget`이 살아 있으면 그것, 아니면 살아 있는 첫 상대 자리
  - `all-opponents`: 살아 있는 상대 자리 모두 / `all-other-pokemon`: 살아 있는 상대 자리 + 살아 있는 아군 자리
  - `random-opponent`: 살아 있는 상대 중 무작위(하나뿐이면 무작위 호출 없음)
  - `ally`: 살아 있는 아군 자리 / `user-or-ally`: `ChosenTarget`(없으면 자기 자신)
  - 그 밖(`user`, `users-field`, `entire-field`, `specific-move` 등): 살아 있는 첫 상대 자리 하나(지금처럼 효과 안에서 처리)
- Changes: `ExecuteMove(BattleSlot attacker, bool movesLast)` — 대상을 받지 않고 기술이 정해진 뒤 `ResolveTargets`로 정한다. 처음의 "상대가 쓰러졌으면 쓰지 않음"은 "상대 편 자리가 모두 쓰러졌으면"으로. 대상별 처리(숨은 상대·방어·매직코트·변화·공격 데미지)를 대상마다 반복하고, 대상이 둘 이상이면 데미지 0.75배(`CalculateDamage`의 기본 데미지 바로 뒤). 범위 기술은 첫 대상 줄에만 "X의 Y!"를 쓰고 이후 대상은 대상 이름으로 시작한다.
- Changes: 따라가때리기는 `pursuer.ChosenTarget = 교체하려는 자리` 후 `ExecuteMove(pursuer, false)`.
- Changes: `Faint`·`HasBench`·`ForceSwitch`는 `BenchOf`를 쓴다. `BeginTurn`에서 쓰러졌고 `MustSwitch`가 아닌 자리를 `Vacant`로 표시하고, `AllChosen`·행동 순서·턴 끝 처리는 `ActiveSlots`를 돈다.

- [ ] **Step 1:** 위 변경을 1:1 결과가 같도록 구현한다. 1:1에서는 편마다 자리 하나, `TeamIndices`가 팀 전체라 `BenchOf`가 예전 후보 순서와 같고, 대상은 항상 상대 하나다.
- [ ] **Step 2:** 빌드 경고 0, `replay.py check` → 13/13 같음. 커밋 `"엔진: 자리별 대상·범위 기술·빈 자리·플레이어별 교체 후보"`

### Task 3: 2:2 진행과 단순 AI (서버)

**Files:**
- Create: `Server/scripts/Double/RoomManager.Double.cs`, `Server/scripts/Double/AiBrain.cs`, `Server/scripts/Double/AiTeamBuilder.cs`, `Server/scripts/Battle/Battle.DoubleViews.cs`
- Modify: `Shared/GameMessages.cs`, `Server/scripts/States/InGameState.cs`(USE_MOVE `TARGET`), `Lobby/RoomManager.cs`(팀 선택 끝·나가기를 모드별로), `Single/RoomManager.Timer.cs`(2:2 시간 초과)
- Create: `tests/suites/double_battle_test.py` (포트 5097, `--seed`)

**Interfaces:**
- Produces (Shared):

```csharp
public sealed record MoveView(..., bool BlockedByGravity = false, string? Target = null);   // Target: MoveMeta.target
public sealed record DoubleSlotView(PokemonView? Pokemon, string Owner);   // Owner: 닉네임 또는 "AI". 빈 자리는 Pokemon이 null
// Team: 내 3마리, MyActive: Team에서 지금 나와 있는 번호(없으면 null), MySlot: 0 방장 자리 / 1 참가자 자리
// Allies[0]·[1] = 방장·참가자 자리, Opponents[0]·[1] = 상대 왼쪽·오른쪽
public sealed record DoubleBattleView(TeamMemberView[] Team, int MySlot, int? MyActive,
    DoubleSlotView[] Allies, DoubleSlotView[] Opponents, string[] FieldEffects,
    bool CanMegaEvolve = false, string? Weather = null, string? Terrain = null, MegaFormView[]? MegaForms = null,
    string[]? SideEffects = null, string[]? OpponentSideEffects = null);
```

- Produces: 메시지 `DOUBLE_STATE {DoubleBattleView}`(2:2에서 `BATTLE_STATE` 대신, 메가진화 순간은 `DOUBLE_MEGA SELF|OPPONENT {...}`), 안내 `OUT`(내 자리가 빔).
- Produces: 명령 `USE_MOVE <1~4> [TARGET <1~3>] [MEGA [폼 ID]]` — 1·2 = 상대 왼쪽·오른쪽, 3 = 아군. 1:1 방에서는 `TARGET`을 무시한다.
- Produces: `RoomManager.StartDoubleBattle(GameRoom room, PokemonSelection[] hostTeam, PokemonSelection[] guestTeam)` — 우리 편 = 플레이어 둘(`[0,1,2]`, `[3,4,5]`), AI 편 = `BattlePlayer(null, [0..5])` 하나에 `slotsPerPlayer: 2`.
- Produces: `AiTeamBuilder.Build(GameData data, Random random)` → `BattlePokemon[6]` (1단계: 고를 수 있는 폼 중 서로 다른 종 6마리, 배우는 기술 중 무작위 최대 4개). `AiBrain.ChooseAction(Battle battle, BattleSlot slot)` → `(int MoveSlot, BattleSlot? Target)`, `AiBrain.ChooseReplacement(Battle battle, BattleSlot slot)` → `int` (1단계: 쓸 수 있는 기술·살아 있는 상대 중 무작위, 교체는 `BenchOf` 첫 번호).
- AI는 매 턴 `BeginTurn` 직후, 교체가 필요할 때는 안내를 보내기 전에 바로 고른다. 모두 `battle.Random`을 쓴다.
- 결과: 우리 편이 이기면 두 사람 모두 `BATTLE_END WIN`, 지면 `BATTLE_END LOSE`. 항복은 우리 편 전체 패배(`BATTLE_END LOSE SURRENDER`), 팀원 퇴장은 남은 사람에게 `BATTLE_END LOSE LEFT`, 팀 선택 시간 초과는 둘 다 `BATTLE_END LOSE TIMEOUT`. 재도전(`REMATCH`)은 1:1처럼 둘 다 신청하면 팀 선택부터(3단계에서 연승으로 바뀜).

- [ ] **Step 1:** `double_battle_test.py` (시드 고정):
  - `test_start`: 첫 `DOUBLE_STATE`의 `Allies` 2개·`Opponents` 2개, `MySlot` 방장 0·참가자 1, 양쪽 `CHOOSE_ACTION`
  - `test_target`: `USE_MOVE n TARGET 2`의 데미지 로그가 상대 오른쪽 포켓몬 이름으로 나옴
  - `test_spread`: 지진(`all-other-pokemon`)이 상대 둘과 아군을 맞히고 이름 줄이 한 번
  - `test_retarget`, `test_simultaneous_faint`, `test_partner_out`, `test_partner_leaves`, `test_invalid_target` (Review Focus 1~5)
  - `test_full_battle`: 양쪽이 끝까지 `USE_MOVE 1`/교체로 진행해 `BATTLE_END`
- [ ] **Step 2:** 실행 → FAIL.
- [ ] **Step 3:** 구현.
- [ ] **Step 4:** 빌드, 이 묶음 통과, `replay.py check` 13/13. 커밋 `"2:2 진행과 단순 AI"`

### Task 4: 2:2 화면 (클라이언트)

**Files:**
- Modify: `Client/scripts/States/InGameState.cs` (`partial`로, `DOUBLE_STATE`·`DOUBLE_MEGA`·`OUT` 받기)
- Create: `Client/scripts/Double/InGameState.Double.cs` (2:2 입력: 기술 → 필요하면 대상 → 메가), `Client/scripts/Double/DoubleBattleRenderer.cs` (그림 4개, 정보 상자 4개)

**Interfaces:**
- 대상 메뉴: 기술의 `Target`이 `selected-pokemon`·`selected-pokemon-me-first`이고 고를 수 있는 대상이 둘 이상이면 `대상: 1. 상대 왼쪽(이름) 2. 상대 오른쪽(이름) 3. 아군(이름)`(빈 자리·자기 자신 제외). `user-or-ally`는 `1. 나 2. 아군`.
- 화면: 맨 윗줄 필드 효과, 상대 두 마리 그림(오른쪽 위), 우리 두 마리 그림(왼쪽 아래), 그림 폭은 화면의 1/4, 정보 상자(이름·HP·상태·주인)는 그림 아래. 내 자리는 표시(예: `▶`). 공격·교체 연출은 2:2에서 하지 않는다(소리는 그대로).
- 교체 메뉴: 내 3마리 중 살아 있고 나와 있지 않은 포켓몬만.

- [ ] **Step 1:** 구현, `dotnet build Client` 경고 0(기존 Fmod 경고 제외).
- [ ] **Step 2:** 커밋 `"2:2 전투 화면과 대상 고르기"`. 실제 화면 확인은 영인이 클라이언트 둘로 한다(콘솔 화면이라 자동 확인 불가).

### Task 5: 문서와 전체 확인

**Files:**
- Modify: `README.md` (명령 표에 2:2 방 만들기·`TARGET`, 메시지 표에 `DOUBLE_STATE`·`OUT`, `RoomSummary.Mode`, 2:2 절)

- [ ] **Step 1:** README 수정.
- [ ] **Step 2:** `python tests/run_all.py --replay` → `전체: 통과`. 커밋 `"2:2 AI 대전 1단계 문서"`
- [ ] **Step 3:** 최종 검토(새 검토자 1회) 후 고칠 것 반영.
