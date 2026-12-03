# 클래스 다이어그램

Posix 팀 「Pokemon」(TCP 소켓 기반 콘솔 포켓몬 배틀)의 전체 클래스 다이어그램입니다. 2026-12-03 `main`(`9c407f9`, PR #17까지 병합) 기준이며, C# 소스에서 형식·멤버·관계를 뽑은 뒤 영역별로 나누고 설명을 붙였습니다. 형식은 서버 30개, 클라이언트 61개, 공유 18개(중첩 형식·열거형 포함, 모두 109개)입니다. FMOD 래퍼(`Client/scripts/Fmod/`)는 외부 라이브러리 바인딩이라 뺐습니다.

## 읽는 법

| 표시 | 뜻 |
|---|---|
| `A <\|-- B` (속이 빈 삼각형) | B가 A를 상속하거나 구현 |
| `A --> B : 이름` (실선 화살표) | A가 B를 필드·속성(이름)으로 가짐 |
| `A ..> B` (점선 화살표) | A가 메서드 안에서 B를 사용 |
| `A *-- B` (검은 마름모) | B가 A 안에 선언된 중첩 형식 |
| `<<static>>`, `<<record>>`, `<<struct>>`, `<<enumeration>>`, `<<interface>>` | 정적 클래스, 레코드, 구조체(record struct 포함), 열거형, 인터페이스 |
| `<<partial>>` | 여러 파일로 나뉜 partial 클래스. 상자 이름에 파일 수를 적음 |
| `<<external>>` | 다른 영역의 형식. 이름 뒤에 영역(서버·클라이언트·공유)을 적고, 자세한 멤버는 그 영역의 다이어그램에 나옴 |

멤버 앞의 `+`는 공개(public·internal), `-`는 비공개, `$`는 정적 메서드입니다. 멤버가 많은 클래스는 일부만 보이고 개수를 적었습니다.

## 전체 구조

서버 하나에 클라이언트 둘이 TCP로 접속합니다. 메시지는 UTF-8 텍스트 한 줄이고, 화면 정보는 공유 레코드를 JSON으로 실어 보냅니다. 서버에서 방·전투 상태를 바꾸는 곳은 `RoomManager`의 잠금(`roomsLock`) 하나, 클라이언트에서 게임 상태를 바꾸는 곳은 이벤트 루프 하나뿐입니다.

```mermaid
flowchart LR
  subgraph C["클라이언트 (플레이어마다 1개)"]
    CP["Program<br/>입력·수신·오디오·타이머 Task → Channel"] --> CS["ClientState 5종<br/>Nickname · Lobby · InRoom · InGame · DoubleBattle"]
    CS --> CR["Renderers<br/>InGameRenderer · BattlePanelRenderer · BattleLayout"]
    CS --> CA["BattleAnimationManager<br/>연출 순서"]
    CR --> CT["ConsoleRenderThreads<br/>그림 스레드 · 정보 스레드"]
    CA --> CT
  end
  subgraph P["공유 (Shared)"]
    PM["GameMessages<br/>BattleView · PokemonView · TeamPreview …"]
    PC["CatalogCodec<br/>Brotli + Base64"]
  end
  subgraph S["서버 (프로세스 1개)"]
    SP["Program<br/>Socket Bind · Listen · AcceptAsync"] --> SS["ClientSession<br/>수신 루프 · 송신 큐"]
    SS --> SST["ClientState 4종<br/>상태별 명령 해석"]
    SST --> RM["RoomManager<br/>Lobby · Single · Double · Timer"]
    RM --> GR["GameRoom"]
    GR --> B["Battle<br/>전투 엔진"]
    B --> BS["BattleSide · BattleSlot<br/>BattlePlayer · BattlePokemon"]
    RM --> GD["GameData<br/>SQLite 13개 표"]
  end
  CP <-->|"TCP 5050<br/>한 줄 = 메시지 1개"| SS
  CS -. JSON .- PM
  RM -. JSON .- PM
```

## 서버 ① 접속과 명령 처리

서버 `Program`은 `Socket`을 직접 만들어 `Bind`·`Listen` 한 뒤 `AcceptAsync`로 접속을 받고, 접속마다 `ClientSession`을 만들어 따로 처리합니다. `ClientSession`의 수신 루프는 받은 바이트를 줄바꿈까지 모아 명령 한 줄로 만들고(256바이트를 넘으면 연결을 끊음), 지금 단계의 상태 객체(`State`)에 넘깁니다. 상태 객체 4종(`NicknameState`·`LobbyState`·`InRoomState`·`InGameState`)은 같은 명령어라도 단계에 맞게 해석해 `RoomManager`의 메서드를 부릅니다. 보낼 메시지는 `QueueMessage`로 세션마다 있는 송신 큐(`Channel`)에 넣기만 하고, 세션의 송신 루프가 실제로 보냅니다. 그래서 `RoomManager`의 잠금 안에서는 소켓을 직접 건드리지 않고, 느린 연결 하나가 다른 방을 멈추지 않습니다.

파일: [Program.cs](../Server/Program.cs), [ClientSession.cs](../Server/scripts/ClientSession.cs), [ClientState.cs](../Server/scripts/ClientState.cs), [InGameState.cs](../Server/scripts/States/InGameState.cs), [InRoomState.cs](../Server/scripts/States/InRoomState.cs), [LobbyState.cs](../Server/scripts/States/LobbyState.cs), [NicknameState.cs](../Server/scripts/States/NicknameState.cs)

```mermaid
classDiagram
  direction LR
  class S_Program["Program"]
  S_Program : -ConcurrentDictionary~Guid, ClientSession~ Clients
  class S_ClientSession["ClientSession"]
  S_ClientSession : +Guid Id
  S_ClientSession : +string Address
  S_ClientSession : +string Nickname
  S_ClientSession : +int RoomId
  S_ClientSession : +bool IsReady
  S_ClientSession : +ClientState State
  S_ClientSession : +QueueMessage(message)
  class S_ClientState["ClientState"]
  <<abstract>> S_ClientState
  class S_InGameState["InGameState"]
  class S_InRoomState["InRoomState"]
  class S_LobbyState["LobbyState"]
  class S_NicknameState["NicknameState"]
  class S_BattlePlayer["BattlePlayer (서버)"]
  <<external>> S_BattlePlayer
  class S_GameData["GameData (서버)"]
  <<external>> S_GameData
  class S_GameRoom["GameRoom (서버)"]
  <<external>> S_GameRoom
  class S_RoomManager["RoomManager (서버)"]
  <<external>> S_RoomManager
  S_BattlePlayer --> S_ClientSession : Session
  S_ClientSession --> S_ClientState : State
  S_ClientSession ..> S_NicknameState
  S_ClientSession --> S_RoomManager : rooms
  S_ClientState ..> S_ClientSession
  S_ClientState <|-- S_InGameState
  S_ClientState <|-- S_InRoomState
  S_ClientState <|-- S_LobbyState
  S_ClientState <|-- S_NicknameState
  S_ClientState ..> S_RoomManager
  S_GameRoom --> S_ClientSession : Host
  S_InGameState ..> S_ClientSession
  S_InGameState ..> S_RoomManager
  S_InRoomState ..> S_ClientSession
  S_InRoomState ..> S_RoomManager
  S_LobbyState ..> S_ClientSession
  S_LobbyState ..> S_RoomManager
  S_NicknameState ..> S_ClientSession
  S_NicknameState ..> S_RoomManager
  S_Program --> S_ClientSession : Clients
  S_Program ..> S_GameData
  S_Program ..> S_RoomManager
  S_RoomManager ..> S_ClientSession
  S_RoomManager ..> S_InGameState
  S_RoomManager ..> S_InRoomState
  S_RoomManager ..> S_LobbyState
  S_RoomManager ..> S_NicknameState
```

## 서버 ② 로비·방과 대전 모드(1:1, 2:2 AI)

`RoomManager`는 `partial` 클래스로 네 파일에 나뉩니다. `Lobby/RoomManager.cs`는 닉네임, 방 목록·만들기·입장·준비·나가기, `Single/RoomManager.Single.cs`는 1:1 대전(팀 검증, 팀 미리보기·선봉, 행동 받기, 결과·재도전), `Single/RoomManager.Timer.cs`는 250ms마다 마감 시각 확인, `Double/RoomManager.Double.cs`는 2:2 AI 대전을 맡습니다. 방 하나는 `GameRoom`으로 방장·참여자 세션, 고른 팀과 선봉, 마감 시각, 방마다 고정할 수 있는 난수, 그리고 전투가 시작되면 `Battle`을 가집니다. 2:2 AI 대전의 AI 팀은 `AiTeamBuilder`가 만들고, AI 행동은 `AiBrain`이 고르며, 최고 연승은 `Ranking`이 `ranking.json`에 저장합니다. 모든 방·전투 상태는 `roomsLock` 하나 안에서만 바뀝니다.

파일: [AiBrain.cs](../Server/scripts/Double/AiBrain.cs), [AiTeamBuilder.cs](../Server/scripts/Double/AiTeamBuilder.cs), [Ranking.cs](../Server/scripts/Double/Ranking.cs), [RoomManager.Double.cs](../Server/scripts/Double/RoomManager.Double.cs), [GameRoom.cs](../Server/scripts/Lobby/GameRoom.cs), [RoomManager.cs](../Server/scripts/Lobby/RoomManager.cs), [RoomManager.Single.cs](../Server/scripts/Single/RoomManager.Single.cs), [RoomManager.Timer.cs](../Server/scripts/Single/RoomManager.Timer.cs)

```mermaid
classDiagram
  direction LR
  class S_AiBrain["AiBrain"]
  <<static>> S_AiBrain
  S_AiBrain : +ChooseAction(battle, slot)
  class S_AiTeamBuilder["AiTeamBuilder"]
  <<static>> S_AiTeamBuilder
  class S_Ranking["Ranking"]
  S_Ranking : -string path
  S_Ranking : -Dictionary~string, int~ best
  S_Ranking : +Record(nickname, streak)
  S_Ranking : +Top(count)
  class S_RoomManager["RoomManager (4개 파일)"]
  <<partial>> S_RoomManager
  S_RoomManager : +int CatalogJsonBytes
  S_RoomManager : +int CatalogMessageBytes
  S_RoomManager : +SetNickname(session, nickname)
  S_RoomManager : +Disconnect(session)
  S_RoomManager : +SendRoomList(session)
  S_RoomManager : +CreateRoom(session, mode)
  S_RoomManager : +JoinRoom(session, roomId)
  S_RoomManager : +SetReady(session)
  S_RoomManager : +SelectTeam(session, team)
  S_RoomManager : …(공개 메서드 13개)
  class S_GameRoom["GameRoom"]
  S_GameRoom : +int Id
  S_GameRoom : +RoomMode Mode
  S_GameRoom : +Random Random
  S_GameRoom : +ClientSession Host
  S_GameRoom : +ClientSession Guest
  S_GameRoom : +PokemonSelection[] HostTeam
  S_GameRoom : …(공개 필드·속성 20개)
  S_GameRoom : +ResetBattle()
  class S_RoomMode["RoomMode"]
  <<enumeration>> S_RoomMode
  class S_Battle["Battle (서버)"]
  <<external>> S_Battle
  class S_BattlePlayer["BattlePlayer (서버)"]
  <<external>> S_BattlePlayer
  class S_BattlePokemon["BattlePokemon (서버)"]
  <<external>> S_BattlePokemon
  class S_BattleSide["BattleSide (서버)"]
  <<external>> S_BattleSide
  class S_BattleSlot["BattleSlot (서버)"]
  <<external>> S_BattleSlot
  class S_ClientSession["ClientSession (서버)"]
  <<external>> S_ClientSession
  class S_ClientState["ClientState (서버)"]
  <<external>> S_ClientState
  class S_GameData["GameData (서버)"]
  <<external>> S_GameData
  class S_InGameState["InGameState (서버)"]
  <<external>> S_InGameState
  class S_InRoomState["InRoomState (서버)"]
  <<external>> S_InRoomState
  class S_LobbyState["LobbyState (서버)"]
  <<external>> S_LobbyState
  class S_NicknameState["NicknameState (서버)"]
  <<external>> S_NicknameState
  class S_Program["Program (서버)"]
  <<external>> S_Program
  class P_PokemonSelection["PokemonSelection (공유)"]
  <<external>> P_PokemonSelection
  S_AiBrain ..> S_Battle
  S_AiBrain ..> S_BattleSlot
  S_AiTeamBuilder ..> S_BattlePokemon
  S_AiTeamBuilder ..> S_GameData
  S_ClientSession --> S_RoomManager : rooms
  S_ClientState ..> S_RoomManager
  S_GameRoom --> S_Battle : Battle
  S_GameRoom --> S_ClientSession : Host
  S_GameRoom --> S_RoomMode : Mode
  S_GameRoom --> P_PokemonSelection : HostTeam
  S_InGameState ..> S_RoomManager
  S_InRoomState ..> S_RoomManager
  S_LobbyState ..> S_RoomManager
  S_NicknameState ..> S_RoomManager
  S_Program ..> S_RoomManager
  S_RoomManager --> S_Battle : battle
  S_RoomManager ..> S_BattlePlayer
  S_RoomManager ..> S_BattlePokemon
  S_RoomManager ..> S_BattleSide
  S_RoomManager ..> S_BattleSlot
  S_RoomManager ..> S_ClientSession
  S_RoomManager --> S_GameData : data
  S_RoomManager --> S_GameRoom : rooms
  S_RoomManager ..> S_InGameState
  S_RoomManager ..> S_InRoomState
  S_RoomManager ..> S_LobbyState
  S_RoomManager ..> S_NicknameState
  S_RoomManager --> S_Ranking : ranking
  S_RoomManager --> P_PokemonSelection : fixedAiTeam
```

## 서버 ③ 전투 엔진

`Battle`은 전투 하나의 상태(날씨·필드·트릭룸·턴 순서 등)와 규칙을 가진 엔진입니다. 방·접속을 모르고, 모드 쪽(`RoomManager`)이 검증한 행동을 받아 다음 입력이 필요할 때까지 진행한 뒤 `TurnProgress`(다음 턴 / 턴 도중 교체 / 끝)로 알려 줍니다. 기술 효과는 `partial` 파일 13개(`Battle.Attack`·`Status`·`Field`·`Switch`·`Heal`·`Protect`·`Stats`·`Power`·`Copy`·`Effect`·`Views`·`DoubleViews`)에 나뉩니다. 전투 하나는 편 둘(`BattleSide`)을 가지고, 편은 팀(`BattlePokemon`, 1:1은 3마리·2:2 AI 편은 6마리), 편 전체 효과(리플렉터·설치기 등), 출전 자리(`BattleSlot`, 1:1은 1개·2:2는 2개), 플레이어(`BattlePlayer`, 접속한 세션 또는 AI)를 가집니다. 포켓몬은 기술 슬롯(`BattleMoveSlot`, 기술과 남은 PP)을 가집니다. 이렇게 편·자리·플레이어를 나눠 1:1과 2:2가 같은 규칙 코드를 씁니다.

파일: [Battle.Attack.cs](../Server/scripts/Battle/Battle.Attack.cs), [Battle.Copy.cs](../Server/scripts/Battle/Battle.Copy.cs), [Battle.DoubleViews.cs](../Server/scripts/Battle/Battle.DoubleViews.cs), [Battle.Effect.cs](../Server/scripts/Battle/Battle.Effect.cs), [Battle.Field.cs](../Server/scripts/Battle/Battle.Field.cs), [Battle.Heal.cs](../Server/scripts/Battle/Battle.Heal.cs), [Battle.Power.cs](../Server/scripts/Battle/Battle.Power.cs), [Battle.Protect.cs](../Server/scripts/Battle/Battle.Protect.cs), [Battle.Stats.cs](../Server/scripts/Battle/Battle.Stats.cs), [Battle.Status.cs](../Server/scripts/Battle/Battle.Status.cs), [Battle.Switch.cs](../Server/scripts/Battle/Battle.Switch.cs), [Battle.Views.cs](../Server/scripts/Battle/Battle.Views.cs), [Battle.cs](../Server/scripts/Battle/Battle.cs), [BattleMoveSlot.cs](../Server/scripts/Battle/BattleMoveSlot.cs), [BattlePlayer.cs](../Server/scripts/Battle/BattlePlayer.cs), [BattlePokemon.cs](../Server/scripts/Battle/BattlePokemon.cs), [BattleSide.cs](../Server/scripts/Battle/BattleSide.cs), [BattleSlot.cs](../Server/scripts/Battle/BattleSlot.cs), [TurnProgress.cs](../Server/scripts/Battle/TurnProgress.cs)

```mermaid
classDiagram
  direction LR
  class S_Battle["Battle (13개 파일)"]
  <<partial>> S_Battle
  S_Battle : +BattleSide HostSide
  S_Battle : +BattleSide GuestSide
  S_Battle : +Random Random
  S_Battle : +BattleOutcome Outcome
  S_Battle : +int TrickRoomTurns
  S_Battle : +string Weather
  S_Battle : …(공개 필드·속성 25개)
  S_Battle : +MoveBlockedBy(slot, moveSlot)
  S_Battle : +MustStruggle(slot)
  S_Battle : +IsTrapped(slot)
  S_Battle : +CompleteMidTurnSwitch(side, index)
  S_Battle : +SendInReplacement(side, index)
  S_Battle : +SendBattleState(megaEvolved)
  S_Battle : +Send(side, message)
  S_Battle : …(공개 메서드 16개)
  class S_BattleMoveSlot["BattleMoveSlot"]
  S_BattleMoveSlot : +PokemonMoveInfo Move
  S_BattleMoveSlot : +int MaxPp
  S_BattleMoveSlot : +int Pp
  S_BattleMoveSlot : +SpendPp(amount)
  S_BattleMoveSlot : +RestorePp()
  class S_BattlePlayer["BattlePlayer"]
  S_BattlePlayer : +ClientSession Session
  S_BattlePlayer : +IReadOnlyList~int~ TeamIndices
  S_BattlePlayer : +bool HasMegaEvolved
  class S_BattlePokemon["BattlePokemon"]
  S_BattlePokemon : +PokemonInfo Info
  S_BattlePokemon : +BattleMoveSlot[] Moves
  S_BattlePokemon : +int MaxHp
  S_BattlePokemon : +int Hp
  S_BattlePokemon : +int Attack
  S_BattlePokemon : +int Defense
  S_BattlePokemon : …(공개 필드·속성 94개)
  S_BattlePokemon : +ClearTurnRecord()
  S_BattlePokemon : +MegaEvolve(form)
  S_BattlePokemon : +GetStage(stat)
  S_BattlePokemon : +TransformInto(target)
  S_BattlePokemon : +LearnTemporarily(slot, move)
  S_BattlePokemon : +LearnPermanently(slot, move)
  S_BattlePokemon : +OnSwitchOut()
  S_BattlePokemon : …(공개 메서드 8개)
  class S_Stat["Stat"]
  <<enumeration>> S_Stat
  class S_BattleSide["BattleSide"]
  S_BattleSide : +BattlePlayer[] Players
  S_BattleSide : +BattlePokemon[] Team
  S_BattleSide : +BattleSlot[] Slots
  S_BattleSide : +bool FaintedThisTurn
  S_BattleSide : +bool FaintedLastTurn
  S_BattleSide : +int ReflectTurns
  S_BattleSide : …(공개 필드·속성 19개)
  class S_BattleSlot["BattleSlot"]
  S_BattleSlot : +BattleSide Side
  S_BattleSlot : +int Index
  S_BattleSlot : +BattlePlayer Owner
  S_BattleSlot : +int Active
  S_BattleSlot : +BattlePokemon Current
  S_BattleSlot : +int ChosenMove
  S_BattleSlot : …(공개 필드·속성 22개)
  class S_BattleOutcome["BattleOutcome"]
  <<enumeration>> S_BattleOutcome
  class S_TurnProgress["TurnProgress"]
  <<enumeration>> S_TurnProgress
  class S_AiBrain["AiBrain (서버)"]
  <<external>> S_AiBrain
  class S_AiTeamBuilder["AiTeamBuilder (서버)"]
  <<external>> S_AiTeamBuilder
  class S_ClientSession["ClientSession (서버)"]
  <<external>> S_ClientSession
  class S_GameData["GameData (서버)"]
  <<external>> S_GameData
  class S_GameRoom["GameRoom (서버)"]
  <<external>> S_GameRoom
  class S_MoveStatChangeInfo["MoveStatChangeInfo (서버)"]
  <<external>> S_MoveStatChangeInfo
  class S_PokemonInfo["PokemonInfo (서버)"]
  <<external>> S_PokemonInfo
  class S_PokemonMoveInfo["PokemonMoveInfo (서버)"]
  <<external>> S_PokemonMoveInfo
  class S_RoomManager["RoomManager (서버)"]
  <<external>> S_RoomManager
  S_AiBrain ..> S_Battle
  S_AiBrain ..> S_BattleSlot
  S_AiTeamBuilder ..> S_BattlePokemon
  S_Battle ..> S_BattleMoveSlot
  S_Battle --> S_BattleOutcome : Outcome
  S_Battle ..> S_BattlePlayer
  S_Battle ..> S_BattlePokemon
  S_Battle --> S_BattleSide : HostSide
  S_Battle --> S_BattleSlot : TurnQueue
  S_Battle --> S_GameData : data
  S_Battle --> S_PokemonMoveInfo : LastExecutedMove
  S_Battle --> S_Stat : StatByIdentifier
  S_BattleMoveSlot --> S_PokemonMoveInfo : Move
  S_BattlePlayer --> S_ClientSession : Session
  S_BattlePokemon --> S_BattleMoveSlot : Moves
  S_BattlePokemon --> S_PokemonInfo : Info
  S_BattlePokemon --> S_PokemonMoveInfo : ChargingMove
  S_BattleSide --> S_BattlePlayer : Players
  S_BattleSide --> S_BattlePokemon : Team
  S_BattleSide --> S_BattleSlot : Slots
  S_BattleSlot --> S_BattlePlayer : Owner
  S_BattleSlot --> S_BattlePokemon : Current
  S_BattleSlot --> S_BattleSide : Side
  S_BattleSlot --> S_PokemonInfo : ChosenMegaForm
  S_BattleSlot --> S_PokemonMoveInfo : HealingWish
  S_GameRoom --> S_Battle : Battle
  S_MoveStatChangeInfo --> S_Stat
  S_RoomManager --> S_Battle : battle
  S_RoomManager ..> S_BattlePlayer
  S_RoomManager ..> S_BattlePokemon
  S_RoomManager ..> S_BattleSide
  S_RoomManager ..> S_BattleSlot
```

## 서버 ④ 게임 데이터(SQLite에서 읽은 표)

`GameData`는 서버가 시작할 때 SQLite DB(`Server/resources/db/Pokemon.db`, 13개 표)를 한 번 읽어 `FrozenDictionary`로 들고 있는 읽기 전용 데이터입니다. 포켓몬(`PokemonInfo`), 타입(`PokemonTypeInfo`), 기술(`PokemonMoveInfo`), 상태이상(`StatusConditionInfo`), 기술 부가 효과(`MoveStatusEffectInfo`·`MoveMetaInfo`·`MoveStatChangeInfo`), 타입 상성표, 습득 기술, 메가진화 폼을 담습니다. 전투 엔진과 `RoomManager`가 이 데이터로 규칙을 계산하고, 게임 시작 때 보내는 포켓몬 목록도 여기서 만듭니다.

파일: [GameData.cs](../Server/scripts/GameData.cs)

```mermaid
classDiagram
  direction LR
  class S_GameData["GameData"]
  S_GameData : +FrozenDictionary~int, PokemonInfo~ PokemonById
  S_GameData : +FrozenDictionary~int, IReadOnlyList~ MegaFormsByBaseId
  S_GameData : +FrozenDictionary~int, int~ MegaRequiredMoveByBaseId
  S_GameData : +FrozenDictionary~int, PokemonTypeInfo~ TypesById
  S_GameData : +FrozenDictionary~int, PokemonMoveInfo~ MovesById
  S_GameData : +FrozenDictionary~int, StatusConditionInfo~ StatusConditionsById
  S_GameData : …(공개 필드·속성 13개)
  S_GameData : +GetMultiplier(attackTypeId, defendTypeId)
  class S_MoveMetaInfo["MoveMetaInfo"]
  <<record>> S_MoveMetaInfo
  S_MoveMetaInfo : +int MoveId
  S_MoveMetaInfo : +string Category
  S_MoveMetaInfo : +string Target
  S_MoveMetaInfo : +string Ailment
  S_MoveMetaInfo : +int AilmentChance
  S_MoveMetaInfo : +int MinHits
  S_MoveMetaInfo : +int MaxHits
  S_MoveMetaInfo : +int MinTurns
  S_MoveMetaInfo : …
  class S_MoveStatChangeInfo["MoveStatChangeInfo"]
  <<record>> S_MoveStatChangeInfo
  S_MoveStatChangeInfo : +int MoveId
  S_MoveStatChangeInfo : +string Stat
  S_MoveStatChangeInfo : +int Change
  S_MoveStatChangeInfo : +int Chance
  S_MoveStatChangeInfo : +string Target
  class S_MoveStatusEffectInfo["MoveStatusEffectInfo"]
  <<record>> S_MoveStatusEffectInfo
  S_MoveStatusEffectInfo : +int MoveId
  S_MoveStatusEffectInfo : +int StatusId
  S_MoveStatusEffectInfo : +double Chance
  S_MoveStatusEffectInfo : +string Target
  S_MoveStatusEffectInfo : +string Timing
  S_MoveStatusEffectInfo : +int EffectGroup
  class S_PokemonInfo["PokemonInfo"]
  <<record>> S_PokemonInfo
  S_PokemonInfo : +int Id
  S_PokemonInfo : +int SpeciesId
  S_PokemonInfo : +string Name
  S_PokemonInfo : +string FormName
  S_PokemonInfo : +bool IsDefault
  S_PokemonInfo : +bool IsSelectable
  S_PokemonInfo : +int Type1Id
  S_PokemonInfo : +int Type2Id
  S_PokemonInfo : …
  class S_PokemonMoveInfo["PokemonMoveInfo"]
  <<record>> S_PokemonMoveInfo
  S_PokemonMoveInfo : +int Id
  S_PokemonMoveInfo : +string Name
  S_PokemonMoveInfo : +int TypeId
  S_PokemonMoveInfo : +string Category
  S_PokemonMoveInfo : +int Power
  S_PokemonMoveInfo : +int Accuracy
  S_PokemonMoveInfo : +int Pp
  S_PokemonMoveInfo : +int Priority
  S_PokemonMoveInfo : …
  class S_PokemonTypeInfo["PokemonTypeInfo"]
  <<record>> S_PokemonTypeInfo
  S_PokemonTypeInfo : +int Id
  S_PokemonTypeInfo : +string Name
  S_PokemonTypeInfo : +string ColorRgb
  class S_StatusConditionInfo["StatusConditionInfo"]
  <<record>> S_StatusConditionInfo
  S_StatusConditionInfo : +int Id
  S_StatusConditionInfo : +string Code
  S_StatusConditionInfo : +string Name
  class S_AiTeamBuilder["AiTeamBuilder (서버)"]
  <<external>> S_AiTeamBuilder
  class S_Battle["Battle (서버)"]
  <<external>> S_Battle
  class S_BattleMoveSlot["BattleMoveSlot (서버)"]
  <<external>> S_BattleMoveSlot
  class S_BattlePokemon["BattlePokemon (서버)"]
  <<external>> S_BattlePokemon
  class S_BattleSlot["BattleSlot (서버)"]
  <<external>> S_BattleSlot
  class S_Program["Program (서버)"]
  <<external>> S_Program
  class S_RoomManager["RoomManager (서버)"]
  <<external>> S_RoomManager
  class S_Stat["Stat (서버)"]
  <<external>> S_Stat
  S_AiTeamBuilder ..> S_GameData
  S_Battle --> S_GameData : data
  S_Battle --> S_PokemonMoveInfo : LastExecutedMove
  S_BattleMoveSlot --> S_PokemonMoveInfo : Move
  S_BattlePokemon --> S_PokemonInfo : Info
  S_BattlePokemon --> S_PokemonMoveInfo : ChargingMove
  S_BattleSlot --> S_PokemonInfo : ChosenMegaForm
  S_BattleSlot --> S_PokemonMoveInfo : HealingWish
  S_GameData --> S_MoveMetaInfo : MoveMetaById
  S_GameData --> S_MoveStatChangeInfo : MoveStatChangesByMoveId
  S_GameData --> S_MoveStatusEffectInfo : MoveStatusEffectsByMoveId
  S_GameData --> S_PokemonInfo : PokemonById
  S_GameData --> S_PokemonMoveInfo : MovesById
  S_GameData --> S_PokemonTypeInfo : TypesById
  S_GameData --> S_StatusConditionInfo : StatusConditionsById
  S_MoveStatChangeInfo --> S_Stat
  S_Program ..> S_GameData
  S_RoomManager --> S_GameData : data
```

## 클라이언트 ① 이벤트 루프와 화면 상태

클라이언트 `Program`은 서버에 접속한 뒤 입력·수신·오디오·타이머 Task 4개가 만든 이벤트(`ClientEvent`: `UserInput`·`ServerMessage`·`AudioUpdate`·`TimerTick`·`ConnectionClosed`)를 `Channel` 하나에 넣고, 이벤트 루프 하나가 차례로 꺼내 지금 화면 상태(`ClientState`)에 넘깁니다. 화면 상태는 `NicknameState` → `LobbyState` → `InRoomState` → `InGameState`(1:1) 또는 `DoubleBattleState`(2:2) 순서로 바뀌고, 서버 메시지를 받으면 다음 상태를 돌려줍니다. `InGameState`는 팀 선택(`PokemonNumbers`로 폼 번호 표기, `PartyStore`로 파티 저장), 팀 미리보기와 1:1 전투 입력, 연출 순서를 맡습니다. 게임 상태는 이 루프에서만 바뀌고, 출력 스레드에는 그 시점의 복사본을 넘깁니다.

파일: [Program.cs](../Client/Program.cs), [ClientEvent.cs](../Client/scripts/ClientEvent.cs), [ClientState.cs](../Client/scripts/ClientState.cs), [DoubleBattleState.cs](../Client/scripts/Double/DoubleBattleState.cs), [PartyStore.cs](../Client/scripts/PartyStore.cs), [PokemonNumbers.cs](../Client/scripts/PokemonNumbers.cs), [InGameState.cs](../Client/scripts/States/InGameState.cs), [InRoomState.cs](../Client/scripts/States/InRoomState.cs), [LobbyState.cs](../Client/scripts/States/LobbyState.cs), [NicknameState.cs](../Client/scripts/States/NicknameState.cs)

```mermaid
classDiagram
  direction LR
  class C_Program["Program"]
  class C_AudioUpdate["AudioUpdate"]
  <<record>> C_AudioUpdate
  class C_ClientEvent["ClientEvent"]
  <<record>> C_ClientEvent
  class C_ConnectionClosed["ConnectionClosed"]
  <<record>> C_ConnectionClosed
  C_ConnectionClosed : +string Error
  class C_ServerMessage["ServerMessage"]
  <<record>> C_ServerMessage
  C_ServerMessage : +string Text
  class C_TimerTick["TimerTick"]
  <<record>> C_TimerTick
  class C_UserInput["UserInput"]
  <<record>> C_UserInput
  C_UserInput : +string Text
  class C_ClientState["ClientState"]
  <<abstract>> C_ClientState
  C_ClientState : -string BgmPath
  C_ClientState : -string BgmOverridePath
  C_ClientState : -string Menu
  C_ClientState : -string notification
  class C_ClientState_NoticeTone["ClientState.NoticeTone"]
  <<enumeration>> C_ClientState_NoticeTone
  class C_DoubleBattleState["DoubleBattleState"]
  C_DoubleBattleState : -string BattleBgm
  C_DoubleBattleState : -string CriticalHealthBgm
  C_DoubleBattleState : -string VictoryBgm
  C_DoubleBattleState : -PokemonCatalogResponse catalog
  class C_DoubleBattleState_DoubleMenu["DoubleBattleState.DoubleMenu"]
  <<enumeration>> C_DoubleBattleState_DoubleMenu
  class C_PartyStore["PartyStore"]
  <<static>> C_PartyStore
  C_PartyStore : -string[] Slots
  class C_PokemonNumbers["PokemonNumbers"]
  C_PokemonNumbers : -Dictionary~int, string~ labels
  C_PokemonNumbers : -Dictionary~string, PokemonCatalogEntry~ byLabel
  C_PokemonNumbers : +Label(entry)
  C_PokemonNumbers : +Find(label)
  class C_InGameState["InGameState"]
  C_InGameState : -string TeamSelectBgm
  C_InGameState : -string BattleBgm
  C_InGameState : -string CriticalHealthBgm
  C_InGameState : -string VictoryBgm
  class C_InGameState_BattleMenu["InGameState.BattleMenu"]
  <<enumeration>> C_InGameState_BattleMenu
  class C_InRoomState["InRoomState"]
  C_InRoomState : -string BgmPath
  C_InRoomState : -int roomId
  C_InRoomState : -bool isHost
  C_InRoomState : -RoomPlayer[] players
  class C_InRoomState_RoomPlayer["InRoomState.RoomPlayer"]
  <<record>> C_InRoomState_RoomPlayer
  C_InRoomState_RoomPlayer : +string Name
  C_InRoomState_RoomPlayer : +bool IsReady
  class C_LobbyState["LobbyState"]
  C_LobbyState : -string TitleBgm
  C_LobbyState : -string BgmPath
  C_LobbyState : -string Logo
  C_LobbyState : -bool browsing
  class C_NicknameState["NicknameState"]
  C_NicknameState : -string BgmPath
  C_NicknameState : -string Menu
  class C_BattleAnimationManager["BattleAnimationManager (클라이언트)"]
  <<external>> C_BattleAnimationManager
  class C_ConsoleRenderThreads["ConsoleRenderThreads (클라이언트)"]
  <<external>> C_ConsoleRenderThreads
  class C_HpTween["HpTween (클라이언트)"]
  <<external>> C_HpTween
  class C_ISoundManager["ISoundManager (클라이언트)"]
  <<external>> C_ISoundManager
  class C_InGameRenderer["InGameRenderer (클라이언트)"]
  <<external>> C_InGameRenderer
  class C_InGameRenderer_PokemonListView["InGameRenderer.PokemonListView (클라이언트)"]
  <<external>> C_InGameRenderer_PokemonListView
  class P_BattlePosition["BattlePosition (공유)"]
  <<external>> P_BattlePosition
  class P_BattleView["BattleView (공유)"]
  <<external>> P_BattleView
  class P_DoubleBattleView["DoubleBattleView (공유)"]
  <<external>> P_DoubleBattleView
  class P_MegaFormView["MegaFormView (공유)"]
  <<external>> P_MegaFormView
  class P_MoveView["MoveView (공유)"]
  <<external>> P_MoveView
  class P_PokemonCatalogEntry["PokemonCatalogEntry (공유)"]
  <<external>> P_PokemonCatalogEntry
  class P_PokemonCatalogResponse["PokemonCatalogResponse (공유)"]
  <<external>> P_PokemonCatalogResponse
  class P_PokemonSelection["PokemonSelection (공유)"]
  <<external>> P_PokemonSelection
  class P_PokemonView["PokemonView (공유)"]
  <<external>> P_PokemonView
  class P_RankingEntry["RankingEntry (공유)"]
  <<external>> P_RankingEntry
  class P_RoomSummary["RoomSummary (공유)"]
  <<external>> P_RoomSummary
  class P_TeamMemberView["TeamMemberView (공유)"]
  <<external>> P_TeamMemberView
  class P_TeamPreview["TeamPreview (공유)"]
  <<external>> P_TeamPreview
  class P_TypeView["TypeView (공유)"]
  <<external>> P_TypeView
  C_ClientEvent <|-- C_AudioUpdate
  C_ClientEvent <|-- C_ConnectionClosed
  C_ClientEvent <|-- C_ServerMessage
  C_ClientEvent <|-- C_TimerTick
  C_ClientEvent <|-- C_UserInput
  C_ClientState --> C_ClientState_NoticeTone : NotificationTone
  C_ClientState *-- C_ClientState_NoticeTone
  C_ClientState <|-- C_DoubleBattleState
  C_ClientState <|-- C_InGameState
  C_ClientState <|-- C_InRoomState
  C_ClientState <|-- C_LobbyState
  C_ClientState <|-- C_NicknameState
  C_DoubleBattleState --> C_BattleAnimationManager : animations
  C_DoubleBattleState --> C_DoubleBattleState_DoubleMenu : menu
  C_DoubleBattleState *-- C_DoubleBattleState_DoubleMenu
  C_DoubleBattleState --> C_HpTween : hp
  C_DoubleBattleState ..> C_InGameState
  C_DoubleBattleState ..> C_LobbyState
  C_DoubleBattleState --> P_BattlePosition : hp
  C_DoubleBattleState --> P_DoubleBattleView : view
  C_DoubleBattleState --> P_MegaFormView : selectedMegaForm
  C_DoubleBattleState --> P_PokemonCatalogResponse : catalog
  C_DoubleBattleState --> P_PokemonView : seenOpponents
  C_DoubleBattleState --> P_TeamMemberView : Active
  C_InGameRenderer ..> C_PokemonNumbers
  C_InGameRenderer_PokemonListView --> C_PokemonNumbers
  C_InGameState --> C_BattleAnimationManager : animations
  C_InGameState ..> C_DoubleBattleState
  C_InGameState --> C_HpTween : playerHp
  C_InGameState --> C_InGameState_BattleMenu : menu
  C_InGameState *-- C_InGameState_BattleMenu
  C_InGameState ..> C_InRoomState
  C_InGameState ..> C_LobbyState
  C_InGameState --> C_PokemonNumbers : numbers
  C_InGameState --> P_BattleView : battle
  C_InGameState --> P_MegaFormView : selectedMegaForm
  C_InGameState --> P_MoveView : movesById
  C_InGameState --> P_PokemonCatalogEntry : pickedPokemon
  C_InGameState --> P_PokemonCatalogResponse : catalog
  C_InGameState --> P_PokemonSelection : team
  C_InGameState --> P_PokemonView : seenOpponents
  C_InGameState --> P_TeamPreview : preview
  C_InGameState --> P_TypeView : typeFilter
  C_InRoomState ..> C_InGameState
  C_InRoomState --> C_InRoomState_RoomPlayer : players
  C_InRoomState *-- C_InRoomState_RoomPlayer
  C_InRoomState ..> C_LobbyState
  C_LobbyState ..> C_InRoomState
  C_LobbyState --> P_RankingEntry : ranking
  C_LobbyState --> P_RoomSummary : roomList
  C_NicknameState ..> C_LobbyState
  C_PokemonNumbers --> P_PokemonCatalogEntry : byLabel
  C_Program ..> C_ClientState
  C_Program ..> C_ConsoleRenderThreads
  C_Program ..> C_ISoundManager
  C_Program ..> C_NicknameState
```

## 클라이언트 ② 화면 그리기

화면 그리기는 정적 클래스로 나뉩니다. `InGameRenderer`가 팀 선택·팀 미리보기·전투·결과 화면을 그리고, 전투 화면은 `BattleLayout`(대각선 배치 좌표), `BattlePanelRenderer`(정보 상자·기록 창·명령 창), `PokemonRenderer`(포켓몬 그림), `AttackImageRenderer`(공격·몬스터볼·메가진화·결과 그림), `BattleWeatherRenderer`·`BattleTerrainRenderer`·`BattleBackgroundAnimation`(날씨·필드 배경)으로 나눕니다. 그림과 연출은 `BattleSpriteBuffer`에 먼저 합성한 뒤 바뀐 칸만 출력하고, 정보 상자 자리는 건너뜁니다. 실제 콘솔 출력은 `ConsoleRenderThreads`의 그림 스레드와 정보 스레드가 맡습니다(콘솔 커서가 하나라 출력 순서는 공유). `TextRenderer`는 한글 두 칸 폭 계산과 창 밖 잘라 쓰기를, `TypeColorRenderer`·`StatusColorRenderer`·`BattleLogColor`는 색을 맡습니다.

파일: [AttackImageRenderer.cs](../Client/scripts/Renderers/AttackImageRenderer.cs), [BattleBackgroundAnimation.cs](../Client/scripts/Renderers/BattleBackgroundAnimation.cs), [BattleLayout.cs](../Client/scripts/Renderers/BattleLayout.cs), [BattleLogColor.cs](../Client/scripts/Renderers/BattleLogColor.cs), [BattlePanelRenderer.cs](../Client/scripts/Renderers/BattlePanelRenderer.cs), [BattleSpriteBuffer.cs](../Client/scripts/Renderers/BattleSpriteBuffer.cs), [BattleTerrainRenderer.cs](../Client/scripts/Renderers/BattleTerrainRenderer.cs), [BattleWeatherRenderer.cs](../Client/scripts/Renderers/BattleWeatherRenderer.cs), [ConsoleRenderThreads.cs](../Client/scripts/Renderers/ConsoleRenderThreads.cs), [InGameRenderer.cs](../Client/scripts/Renderers/InGameRenderer.cs), [PokemonRenderer.cs](../Client/scripts/Renderers/PokemonRenderer.cs), [StatusColorRenderer.cs](../Client/scripts/Renderers/StatusColorRenderer.cs), [TextRenderer.cs](../Client/scripts/Renderers/TextRenderer.cs), [TypeColorRenderer.cs](../Client/scripts/Renderers/TypeColorRenderer.cs)

```mermaid
classDiagram
  direction LR
  class C_AttackImageRenderer["AttackImageRenderer"]
  <<static>> C_AttackImageRenderer
  C_AttackImageRenderer : -tuple images
  class C_BattleBackgroundAnimation["BattleBackgroundAnimation"]
  C_BattleBackgroundAnimation : -Lazy~Cell[][]~ frames
  C_BattleBackgroundAnimation : +Draw(now, width, top, rows, buffer)
  class C_BattleBackgroundAnimation_Cell["BattleBackgroundAnimation.Cell"]
  <<struct>> C_BattleBackgroundAnimation_Cell
  C_BattleBackgroundAnimation_Cell : +int X
  C_BattleBackgroundAnimation_Cell : +int Y
  C_BattleBackgroundAnimation_Cell : +string Ansi
  C_BattleBackgroundAnimation_Cell : +char Character
  class C_BattleLayout["BattleLayout"]
  <<struct>> C_BattleLayout
  C_BattleLayout : +int Width
  C_BattleLayout : +int Height
  C_BattleLayout : +int BottomY
  C_BattleLayout : +int OpponentBoxY
  C_BattleLayout : +int PlayerBoxY
  C_BattleLayout : +bool IsDouble
  C_BattleLayout : +int OpponentBoxX
  C_BattleLayout : +int PanelWidth
  C_BattleLayout : +int PanelGroupWidth
  C_BattleLayout : +int PlayerBoxX
  C_BattleLayout : +int SpriteColumns
  C_BattleLayout : +int SpriteCap
  C_BattleLayout : …(공개 필드·속성 18개)
  class C_BattleLogColor["BattleLogColor"]
  <<static>> C_BattleLogColor
  class C_BattlePanelRenderer["BattlePanelRenderer"]
  <<static>> C_BattlePanelRenderer
  class C_BattlePanelRenderer_Command["BattlePanelRenderer.Command"]
  <<record>> C_BattlePanelRenderer_Command
  C_BattlePanelRenderer_Command : +string Menu
  C_BattlePanelRenderer_Command : +IReadOnlyList~int~ SwitchList
  C_BattlePanelRenderer_Command : +bool ShowBack
  C_BattlePanelRenderer_Command : +MegaFormView SelectedMegaForm
  C_BattlePanelRenderer_Command : +string Busy
  C_BattlePanelRenderer_Command : +double[] MoveEffectiveness
  C_BattlePanelRenderer_Command : +string[] Targets
  C_BattlePanelRenderer_Command : +bool IsDouble
  C_BattlePanelRenderer_Command : …
  class C_BattleSpriteBuffer["BattleSpriteBuffer"]
  C_BattleSpriteBuffer : -tuple previous
  C_BattleSpriteBuffer : -tuple current
  C_BattleSpriteBuffer : +Reset()
  C_BattleSpriteBuffer : +BeginFrame(X, Y, Width, Height)
  C_BattleSpriteBuffer : +SetPixel(x, y, ansi, character)
  C_BattleSpriteBuffer : +AddImage(lines, x, y, hidden, sunkRows)
  C_BattleSpriteBuffer : +BuildUpdate(width, height)
  C_BattleSpriteBuffer : +Flush(width, height)
  class C_BattleTerrainRenderer["BattleTerrainRenderer"]
  <<static>> C_BattleTerrainRenderer
  C_BattleTerrainRenderer : -BattleBackgroundAnimation grassy
  C_BattleTerrainRenderer : -BattleBackgroundAnimation misty
  C_BattleTerrainRenderer : -BattleBackgroundAnimation electric
  class C_BattleWeatherRenderer["BattleWeatherRenderer"]
  <<static>> C_BattleWeatherRenderer
  C_BattleWeatherRenderer : -BattleBackgroundAnimation sun
  class C_ConsoleRenderThreads["ConsoleRenderThreads"]
  C_ConsoleRenderThreads : -object gate
  C_ConsoleRenderThreads : -tuple jobs
  C_ConsoleRenderThreads : -Thread spriteThread
  C_ConsoleRenderThreads : -Thread informationThread
  C_ConsoleRenderThreads : +Dispose()
  class C_InGameRenderer["InGameRenderer"]
  <<static>> C_InGameRenderer
  C_InGameRenderer : -BattleSpriteBuffer spriteBuffer
  C_InGameRenderer : -string SaveHint
  C_InGameRenderer : -string SelectionCommands
  C_InGameRenderer : -tuple spriteCache
  C_InGameRenderer : +GetSummonBallPosition(onPlayer, progress, targetX, width, top, bottom, ballRows)
  class C_InGameRenderer_MoveListView["InGameRenderer.MoveListView"]
  <<record>> C_InGameRenderer_MoveListView
  C_InGameRenderer_MoveListView : +MoveView[] Entries
  C_InGameRenderer_MoveListView : +int Total
  C_InGameRenderer_MoveListView : +int Page
  C_InGameRenderer_MoveListView : +int PageCount
  C_InGameRenderer_MoveListView : +string Search
  C_InGameRenderer_MoveListView : +int LearnableCount
  class C_InGameRenderer_PokemonListView["InGameRenderer.PokemonListView"]
  <<record>> C_InGameRenderer_PokemonListView
  C_InGameRenderer_PokemonListView : +PokemonCatalogEntry[] Entries
  C_InGameRenderer_PokemonListView : +int Total
  C_InGameRenderer_PokemonListView : +int Page
  C_InGameRenderer_PokemonListView : +int PageCount
  C_InGameRenderer_PokemonListView : +int Generation
  C_InGameRenderer_PokemonListView : +string Type
  C_InGameRenderer_PokemonListView : +bool MegaOnly
  C_InGameRenderer_PokemonListView : +string Search
  C_InGameRenderer_PokemonListView : …
  class C_InGameRenderer_PreviewView["InGameRenderer.PreviewView"]
  <<record>> C_InGameRenderer_PreviewView
  C_InGameRenderer_PreviewView : +PokemonCatalogEntry[] Mine
  C_InGameRenderer_PreviewView : +string[][] MineMoves
  C_InGameRenderer_PreviewView : +PokemonCatalogEntry[] Opponent
  C_InGameRenderer_PreviewView : +double[][] Give
  C_InGameRenderer_PreviewView : +double[][] Take
  C_InGameRenderer_PreviewView : +int ChosenLead
  class C_InGameRenderer_ResultSummary["InGameRenderer.ResultSummary"]
  <<record>> C_InGameRenderer_ResultSummary
  C_InGameRenderer_ResultSummary : +int Turns
  C_InGameRenderer_ResultSummary : +TimeSpan Duration
  C_InGameRenderer_ResultSummary : +PokemonView[] Mine
  C_InGameRenderer_ResultSummary : +PokemonView[] Opponents
  C_InGameRenderer_ResultSummary : +int TeamSize
  class C_InGameRenderer_Sprite["InGameRenderer.Sprite"]
  <<record>> C_InGameRenderer_Sprite
  C_InGameRenderer_Sprite : +string[] Lines
  C_InGameRenderer_Sprite : +int X
  C_InGameRenderer_Sprite : +int Y
  C_InGameRenderer_Sprite : +int FeetY
  C_InGameRenderer_Sprite : +bool Alive
  C_InGameRenderer_Sprite : +int MinX
  C_InGameRenderer_Sprite : +int MaxX
  class C_PokemonRenderer["PokemonRenderer"]
  <<static>> C_PokemonRenderer
  C_PokemonRenderer : -Regex AnsiCode
  C_PokemonRenderer : -string[] Placeholder
  C_PokemonRenderer : +GetHorizontalBounds(lines)
  class C_StatusColorRenderer["StatusColorRenderer"]
  <<static>> C_StatusColorRenderer
  C_StatusColorRenderer : -Dictionary~string, string~ StatusColors
  class C_TextRenderer["TextRenderer"]
  <<static>> C_TextRenderer
  C_TextRenderer : -Regex AnsiCode
  class C_TypeColorRenderer["TypeColorRenderer"]
  <<static>> C_TypeColorRenderer
  class C_PokemonNumbers["PokemonNumbers (클라이언트)"]
  <<external>> C_PokemonNumbers
  class C_Program["Program (클라이언트)"]
  <<external>> C_Program
  class P_MegaFormView["MegaFormView (공유)"]
  <<external>> P_MegaFormView
  class P_MoveView["MoveView (공유)"]
  <<external>> P_MoveView
  class P_PokemonCatalogEntry["PokemonCatalogEntry (공유)"]
  <<external>> P_PokemonCatalogEntry
  class P_PokemonView["PokemonView (공유)"]
  <<external>> P_PokemonView
  C_AttackImageRenderer ..> C_BattleSpriteBuffer
  C_BattleBackgroundAnimation --> C_BattleBackgroundAnimation_Cell : frames
  C_BattleBackgroundAnimation *-- C_BattleBackgroundAnimation_Cell
  C_BattleBackgroundAnimation ..> C_BattleSpriteBuffer
  C_BattlePanelRenderer *-- C_BattlePanelRenderer_Command
  C_BattlePanelRenderer_Command --> P_MegaFormView
  C_BattleTerrainRenderer --> C_BattleBackgroundAnimation : grassy
  C_BattleTerrainRenderer ..> C_BattleSpriteBuffer
  C_BattleWeatherRenderer --> C_BattleBackgroundAnimation : sun
  C_BattleWeatherRenderer ..> C_BattleSpriteBuffer
  C_InGameRenderer --> C_BattleLayout : battleLayout
  C_InGameRenderer --> C_BattleSpriteBuffer : spriteBuffer
  C_InGameRenderer *-- C_InGameRenderer_MoveListView
  C_InGameRenderer *-- C_InGameRenderer_PokemonListView
  C_InGameRenderer *-- C_InGameRenderer_PreviewView
  C_InGameRenderer *-- C_InGameRenderer_ResultSummary
  C_InGameRenderer *-- C_InGameRenderer_Sprite
  C_InGameRenderer ..> C_PokemonNumbers
  C_InGameRenderer_MoveListView --> P_MoveView
  C_InGameRenderer_PokemonListView --> C_PokemonNumbers
  C_InGameRenderer_PokemonListView --> P_PokemonCatalogEntry
  C_InGameRenderer_PreviewView --> P_PokemonCatalogEntry
  C_InGameRenderer_ResultSummary --> P_PokemonView
  C_Program ..> C_ConsoleRenderThreads
```

## 클라이언트 ③ 연출과 소리

`BattleAnimationManager`가 연출 순서를 맡습니다. 연출을 부르는 서버 메시지(공격·상태이상·회복·교체·메가진화)와 그 뒤의 HP·기록 변경을 큐에 넣어, 앞 연출이 끝난 뒤 다음 것을 적용합니다. 연출 하나하나는 `BattleAnimation`(공격), `StatusAnimation`(상태이상·능력치), `HealingAnimation`(회복), `SummonAnimation`(몬스터볼 소환), `WithdrawAnimation`(교체 퇴장), `FaintAnimation`(쓰러짐), `MegaEvolutionAnimation`(메가진화)이 맡고, 프레임마다 `BattleAnimationFrame` 하나로 모아 그림 스레드에 넘깁니다. 자리(`BattlePosition`)로 대상을 가리켜 1:1과 2:2가 같은 연출을 씁니다. `HpTween`은 HP 막대가 0.6초 동안 줄어드는 값을 계산합니다. 소리는 `ISoundManager` 뒤에 두어, FMOD 라이브러리가 있으면 `SoundManager`가, 없으면(macOS 등) `SilentSoundManager`가 쓰입니다.

파일: [ISoundManager.cs](../Client/scripts/Audio/ISoundManager.cs), [SoundManager.cs](../Client/scripts/Audio/SoundManager.cs), [BattleAnimation.cs](../Client/scripts/BattleAnimation.cs), [BattleAnimationFrame.cs](../Client/scripts/BattleAnimationFrame.cs), [BattleAnimationManager.cs](../Client/scripts/BattleAnimationManager.cs), [FaintAnimation.cs](../Client/scripts/FaintAnimation.cs), [HealingAnimation.cs](../Client/scripts/HealingAnimation.cs), [HpTween.cs](../Client/scripts/HpTween.cs), [MegaEvolutionAnimation.cs](../Client/scripts/MegaEvolutionAnimation.cs), [StatusAnimation.cs](../Client/scripts/StatusAnimation.cs), [SummonAnimation.cs](../Client/scripts/SummonAnimation.cs), [WithdrawAnimation.cs](../Client/scripts/WithdrawAnimation.cs)

```mermaid
classDiagram
  direction LR
  class C_ISoundManager["ISoundManager"]
  <<interface>> C_ISoundManager
  class C_SoundPlaybackState["SoundPlaybackState"]
  <<enumeration>> C_SoundPlaybackState
  class C_SoundManager["SoundManager"]
  C_SoundManager : -FMOD.System system
  C_SoundManager : -FMOD.ChannelGroup masterGroup
  C_SoundManager : -FMOD.ChannelGroup bgmGroup
  C_SoundManager : -FMOD.ChannelGroup soundGroup
  C_SoundManager : +LoadSound(id, path)
  C_SoundManager : +PlaySound(id)
  C_SoundManager : +PlaySoundSequence(firstId, nextId)
  C_SoundManager : +GetSoundState(id)
  C_SoundManager : +StopSound(id)
  C_SoundManager : +PlayBgm(path, loop)
  C_SoundManager : +PlayBgmOverride(path)
  C_SoundManager : …(공개 메서드 15개)
  class C_SoundManager_SilentSoundManager["SoundManager.SilentSoundManager"]
  C_SoundManager_SilentSoundManager : +LoadSound(id, path)
  C_SoundManager_SilentSoundManager : +PlaySound(id)
  C_SoundManager_SilentSoundManager : +PlaySoundSequence(firstId, nextId)
  C_SoundManager_SilentSoundManager : +GetSoundState(id)
  C_SoundManager_SilentSoundManager : +StopSound(id)
  C_SoundManager_SilentSoundManager : +PlayBgm(path, loop)
  C_SoundManager_SilentSoundManager : +PlayBgmOverride(path)
  C_SoundManager_SilentSoundManager : …(공개 메서드 15개)
  class C_BattleAnimation["BattleAnimation"]
  C_BattleAnimation : +bool IsBusy
  C_BattleAnimation : +Frame CurrentFrame
  C_BattleAnimation : +BattlePosition FlashTarget
  C_BattleAnimation : +Enqueue(typeId, source, target, effectiveness)
  C_BattleAnimation : +Update(now)
  class C_BattleAnimation_Frame["BattleAnimation.Frame"]
  <<struct>> C_BattleAnimation_Frame
  C_BattleAnimation_Frame : +int TypeId
  C_BattleAnimation_Frame : +BattlePosition Source
  C_BattleAnimation_Frame : +BattlePosition Target
  C_BattleAnimation_Frame : +int ImageIndex
  class C_BattleAnimationFrame["BattleAnimationFrame"]
  <<struct>> C_BattleAnimationFrame
  C_BattleAnimationFrame : +int IdleOffset
  C_BattleAnimationFrame : +BattlePosition FlashTarget
  C_BattleAnimationFrame : +BattleAnimation.Frame Attack
  C_BattleAnimationFrame : +double PlayerFaint
  C_BattleAnimationFrame : +double AllyFaint
  C_BattleAnimationFrame : +double OpponentLeftFaint
  C_BattleAnimationFrame : +double OpponentRightFaint
  C_BattleAnimationFrame : +BattlePosition OverlayTarget
  C_BattleAnimationFrame : …
  C_BattleAnimationFrame : +FaintProgress(position)
  class C_BattlePositions["BattlePositions"]
  <<static>> C_BattlePositions
  C_BattlePositions : -BattlePosition[] SummonOrder
  class C_BattleAnimationManager["BattleAnimationManager"]
  C_BattleAnimationManager : +bool IsBusy
  C_BattleAnimationManager : +int PendingCount
  C_BattleAnimationManager : +bool IsSummoning
  C_BattleAnimationManager : +bool IsSwitching
  C_BattleAnimationManager : +bool IsMegaEvolving
  C_BattleAnimationManager : +bool HoldInformation
  C_BattleAnimationManager : +ExecuteOrQueue(apply, startsAnimation)
  C_BattleAnimationManager : +StartSummon()
  C_BattleAnimationManager : +PlaySwitch(onPlayer, onOpponent, replace, recallPlayer, recallOpponent)
  C_BattleAnimationManager : +PlayAttack(typeId, fromPlayer, effectiveness)
  C_BattleAnimationManager : +PlayStatus(code, onPlayer)
  C_BattleAnimationManager : +PlayStat(typeId, onPlayer, raised)
  C_BattleAnimationManager : +PlayHealing(onPlayer)
  C_BattleAnimationManager : …(공개 메서드 13개)
  class C_FaintAnimation["FaintAnimation"]
  C_FaintAnimation : +bool IsBusy
  C_FaintAnimation : +double Progress
  C_FaintAnimation : +Start(rowCount)
  C_FaintAnimation : +Reset()
  C_FaintAnimation : +Update(now)
  class C_HealingAnimation["HealingAnimation"]
  C_HealingAnimation : +bool IsBusy
  C_HealingAnimation : +Start()
  C_HealingAnimation : +CaptureFrame(now)
  C_HealingAnimation : +Update(now, playback)
  class C_HealingAnimation_Phase["HealingAnimation.Phase"]
  <<enumeration>> C_HealingAnimation_Phase
  class C_HpTween["HpTween"]
  C_HpTween : -int key
  C_HpTween : -double from, to
  C_HpTween : -long start
  C_HpTween : +Value(now)
  C_HpTween : +Running(now)
  C_HpTween : +SetTarget(pokemonKey, hp, now)
  class C_MegaEvolutionAnimation["MegaEvolutionAnimation"]
  C_MegaEvolutionAnimation : +bool IsBusy
  C_MegaEvolutionAnimation : +Frame CurrentFrame
  C_MegaEvolutionAnimation : +Start(revealForm)
  C_MegaEvolutionAnimation : +Update(now, sound)
  class C_MegaEvolutionAnimation_Frame["MegaEvolutionAnimation.Frame"]
  <<struct>> C_MegaEvolutionAnimation_Frame
  C_MegaEvolutionAnimation_Frame : +int ImageIndex
  C_MegaEvolutionAnimation_Frame : +bool HidePokemon
  class C_StatusAnimation["StatusAnimation"]
  C_StatusAnimation : +bool IsBusy
  C_StatusAnimation : +Effect Overlay
  C_StatusAnimation : +Enqueue(code)
  C_StatusAnimation : +EnqueueStat(typeId, raised)
  C_StatusAnimation : +Update(now, sound)
  class C_StatusAnimation_Effect["StatusAnimation.Effect"]
  <<struct>> C_StatusAnimation_Effect
  C_StatusAnimation_Effect : +int TypeId
  C_StatusAnimation_Effect : +string SoundId
  class C_SummonAnimation["SummonAnimation"]
  C_SummonAnimation : +bool IsBusy
  C_SummonAnimation : +int TotalMilliseconds
  C_SummonAnimation : +Frame CurrentFrame
  C_SummonAnimation : +Start(positions)
  C_SummonAnimation : +Update(now)
  class C_SummonAnimation_Frame["SummonAnimation.Frame"]
  <<struct>> C_SummonAnimation_Frame
  C_SummonAnimation_Frame : +BattlePosition Hidden
  C_SummonAnimation_Frame : +BattlePosition ThrowTarget
  C_SummonAnimation_Frame : +double ThrowProgress
  class C_WithdrawAnimation["WithdrawAnimation"]
  C_WithdrawAnimation : +bool IsBusy
  C_WithdrawAnimation : +Frame CurrentFrame
  C_WithdrawAnimation : +Start(targets)
  C_WithdrawAnimation : +Update(now)
  class C_WithdrawAnimation_Frame["WithdrawAnimation.Frame"]
  <<struct>> C_WithdrawAnimation_Frame
  C_WithdrawAnimation_Frame : +BattlePosition Positions
  C_WithdrawAnimation_Frame : +double Progress
  class C_DoubleBattleState["DoubleBattleState (클라이언트)"]
  <<external>> C_DoubleBattleState
  class C_InGameState["InGameState (클라이언트)"]
  <<external>> C_InGameState
  class C_Program["Program (클라이언트)"]
  <<external>> C_Program
  class P_BattlePosition["BattlePosition (공유)"]
  <<external>> P_BattlePosition
  C_BattleAnimation --> C_BattleAnimation_Frame : CurrentFrame
  C_BattleAnimation *-- C_BattleAnimation_Frame
  C_BattleAnimation --> P_BattlePosition : queue
  C_BattleAnimation_Frame --> P_BattlePosition
  C_BattleAnimationFrame --> C_BattleAnimation_Frame
  C_BattleAnimationFrame --> C_MegaEvolutionAnimation_Frame
  C_BattleAnimationFrame --> C_StatusAnimation_Effect
  C_BattleAnimationFrame --> C_SummonAnimation_Frame
  C_BattleAnimationFrame --> C_WithdrawAnimation_Frame
  C_BattleAnimationFrame --> P_BattlePosition
  C_BattleAnimationManager --> C_BattleAnimation : animation
  C_BattleAnimationManager --> C_FaintAnimation : faints
  C_BattleAnimationManager --> C_HealingAnimation : healingAnimation
  C_BattleAnimationManager --> C_ISoundManager : sound
  C_BattleAnimationManager --> C_MegaEvolutionAnimation : megaEvolution
  C_BattleAnimationManager --> C_StatusAnimation : statusAnimation
  C_BattleAnimationManager --> C_SummonAnimation : summonAnimation
  C_BattleAnimationManager --> C_WithdrawAnimation : withdrawAnimation
  C_BattleAnimationManager --> P_BattlePosition : faints
  C_BattlePositions --> P_BattlePosition : SummonOrder
  C_DoubleBattleState --> C_BattleAnimationManager : animations
  C_DoubleBattleState --> C_HpTween : hp
  C_HealingAnimation --> C_HealingAnimation_Phase : phase
  C_HealingAnimation *-- C_HealingAnimation_Phase
  C_ISoundManager <|-- C_SoundManager
  C_ISoundManager <|-- C_SoundManager_SilentSoundManager
  C_InGameState --> C_BattleAnimationManager : animations
  C_InGameState --> C_HpTween : playerHp
  C_MegaEvolutionAnimation ..> C_ISoundManager
  C_MegaEvolutionAnimation --> C_MegaEvolutionAnimation_Frame : CurrentFrame
  C_MegaEvolutionAnimation *-- C_MegaEvolutionAnimation_Frame
  C_Program ..> C_ISoundManager
  C_SoundManager --> C_ISoundManager : instance
  C_SoundManager *-- C_SoundManager_SilentSoundManager
  C_StatusAnimation ..> C_ISoundManager
  C_StatusAnimation --> C_StatusAnimation_Effect : queue
  C_StatusAnimation *-- C_StatusAnimation_Effect
  C_SummonAnimation --> C_SummonAnimation_Frame : CurrentFrame
  C_SummonAnimation *-- C_SummonAnimation_Frame
  C_SummonAnimation --> P_BattlePosition : targets
  C_SummonAnimation_Frame --> P_BattlePosition
  C_WithdrawAnimation --> C_WithdrawAnimation_Frame : CurrentFrame
  C_WithdrawAnimation *-- C_WithdrawAnimation_Frame
  C_WithdrawAnimation --> P_BattlePosition : positions
  C_WithdrawAnimation_Frame --> P_BattlePosition
```

## 공유 ① 프로토콜 형식(서버·클라이언트가 같은 파일을 씀)

`Shared`는 서버와 클라이언트가 같은 소스 파일을 쓰는 프로토콜 형식입니다. 메시지는 한 줄 텍스트이고, 화면 정보는 이 레코드들을 JSON으로 직렬화해 보냅니다: `BattleView`(1:1 전투 화면: 내 팀 `TeamMemberView[]`와 상대 `PokemonView`), `DoubleBattleView`(2:2), `PokemonCatalogResponse`(게임 시작 때 보내는 포켓몬·기술 목록과 상성표), `TeamPreview`(팀 미리보기), `PokemonSelection`(팀 선택), `RoomSummary`·`RankingEntry`(로비). `CatalogCodec`은 가장 큰 메시지인 포켓몬 목록을 Brotli로 압축하고 Base64로 바꿉니다(약 85% 감소).

파일: [CatalogCodec.cs](../Shared/CatalogCodec.cs), [GameMessages.cs](../Shared/GameMessages.cs)

```mermaid
classDiagram
  direction LR
  class P_CatalogCodec["CatalogCodec"]
  <<static>> P_CatalogCodec
  P_CatalogCodec : -JsonSerializerOptions Options
  class P_BattlePosition["BattlePosition"]
  <<enumeration>> P_BattlePosition
  class P_BattleView["BattleView"]
  <<record>> P_BattleView
  P_BattleView : +TeamMemberView[] Team
  P_BattleView : +int Active
  P_BattleView : +PokemonView Opponent
  P_BattleView : +string[] FieldEffects
  P_BattleView : +bool CanMegaEvolve
  P_BattleView : +string Weather
  P_BattleView : +string Terrain
  P_BattleView : +MegaFormView[] MegaForms
  P_BattleView : …
  class P_DoubleBattleView["DoubleBattleView"]
  <<record>> P_DoubleBattleView
  P_DoubleBattleView : +TeamMemberView[] Team
  P_DoubleBattleView : +int MySlot
  P_DoubleBattleView : +int MyActive
  P_DoubleBattleView : +DoubleSlotView[] Allies
  P_DoubleBattleView : +DoubleSlotView[] Opponents
  P_DoubleBattleView : +string[] FieldEffects
  P_DoubleBattleView : +string[] MoveTargets
  P_DoubleBattleView : +bool CanMegaEvolve
  P_DoubleBattleView : …
  class P_DoubleSlotView["DoubleSlotView"]
  <<record>> P_DoubleSlotView
  P_DoubleSlotView : +PokemonView Pokemon
  P_DoubleSlotView : +string Owner
  P_DoubleSlotView : +int TeamIndex
  P_DoubleSlotView : +int TeamSize
  P_DoubleSlotView : +int Fainted
  class P_MegaFormView["MegaFormView"]
  <<record>> P_MegaFormView
  P_MegaFormView : +int PokemonId
  P_MegaFormView : +string Name
  class P_MoveView["MoveView"]
  <<record>> P_MoveView
  P_MoveView : +int MoveId
  P_MoveView : +string Name
  P_MoveView : +TypeView Type
  P_MoveView : +int Power
  P_MoveView : +int Accuracy
  P_MoveView : +int Pp
  P_MoveView : +int MaxPp
  P_MoveView : +bool BlockedByGravity
  P_MoveView : …
  class P_PokemonAppearance["PokemonAppearance"]
  <<record>> P_PokemonAppearance
  P_PokemonAppearance : +int PokemonId
  P_PokemonAppearance : +int SpeciesId
  class P_PokemonCatalogEntry["PokemonCatalogEntry"]
  <<record>> P_PokemonCatalogEntry
  P_PokemonCatalogEntry : +int PokemonId
  P_PokemonCatalogEntry : +int SpeciesId
  P_PokemonCatalogEntry : +string Name
  P_PokemonCatalogEntry : +string FormName
  P_PokemonCatalogEntry : +TypeView[] Types
  P_PokemonCatalogEntry : +int[] LearnableMoveIds
  P_PokemonCatalogEntry : +int Generation
  P_PokemonCatalogEntry : +bool CanMegaEvolve
  class P_PokemonCatalogResponse["PokemonCatalogResponse"]
  <<record>> P_PokemonCatalogResponse
  P_PokemonCatalogResponse : +PokemonCatalogEntry[] Pokemon
  P_PokemonCatalogResponse : +MoveView[] Moves
  P_PokemonCatalogResponse : +TypeMatchup[] TypeChart
  class P_PokemonSelection["PokemonSelection"]
  <<record>> P_PokemonSelection
  P_PokemonSelection : +int PokemonId
  P_PokemonSelection : +int[] MoveIds
  class P_PokemonView["PokemonView"]
  <<record>> P_PokemonView
  P_PokemonView : +int PokemonId
  P_PokemonView : +int SpeciesId
  P_PokemonView : +string Name
  P_PokemonView : +int CurrentHp
  P_PokemonView : +int MaxHp
  P_PokemonView : +TypeView[] Types
  P_PokemonView : +string Status
  P_PokemonView : +string[] StatChanges
  P_PokemonView : …
  class P_RankingEntry["RankingEntry"]
  <<record>> P_RankingEntry
  P_RankingEntry : +string Nickname
  P_RankingEntry : +int BestStreak
  class P_RoomSummary["RoomSummary"]
  <<record>> P_RoomSummary
  P_RoomSummary : +int RoomId
  P_RoomSummary : +string HostName
  P_RoomSummary : +int PlayerCount
  P_RoomSummary : +bool InGame
  P_RoomSummary : +string Mode
  class P_TeamMemberView["TeamMemberView"]
  <<record>> P_TeamMemberView
  P_TeamMemberView : +PokemonView Pokemon
  P_TeamMemberView : +MoveView[] Moves
  class P_TeamPreview["TeamPreview"]
  <<record>> P_TeamPreview
  P_TeamPreview : +int[] Mine
  P_TeamPreview : +int[] Opponent
  P_TeamPreview : +int Seconds
  class P_TypeMatchup["TypeMatchup"]
  <<record>> P_TypeMatchup
  P_TypeMatchup : +int Attack
  P_TypeMatchup : +int Defense
  P_TypeMatchup : +double Multiplier
  class P_TypeView["TypeView"]
  <<record>> P_TypeView
  P_TypeView : +int TypeId
  P_TypeView : +string Name
  P_TypeView : +string ColorRgb
  class C_BattleAnimation["BattleAnimation (클라이언트)"]
  <<external>> C_BattleAnimation
  class C_BattleAnimation_Frame["BattleAnimation.Frame (클라이언트)"]
  <<external>> C_BattleAnimation_Frame
  class C_BattleAnimationFrame["BattleAnimationFrame (클라이언트)"]
  <<external>> C_BattleAnimationFrame
  class C_BattleAnimationManager["BattleAnimationManager (클라이언트)"]
  <<external>> C_BattleAnimationManager
  class C_BattlePanelRenderer_Command["BattlePanelRenderer.Command (클라이언트)"]
  <<external>> C_BattlePanelRenderer_Command
  class C_BattlePositions["BattlePositions (클라이언트)"]
  <<external>> C_BattlePositions
  class C_DoubleBattleState["DoubleBattleState (클라이언트)"]
  <<external>> C_DoubleBattleState
  class C_InGameRenderer_MoveListView["InGameRenderer.MoveListView (클라이언트)"]
  <<external>> C_InGameRenderer_MoveListView
  class C_InGameRenderer_PokemonListView["InGameRenderer.PokemonListView (클라이언트)"]
  <<external>> C_InGameRenderer_PokemonListView
  class C_InGameRenderer_PreviewView["InGameRenderer.PreviewView (클라이언트)"]
  <<external>> C_InGameRenderer_PreviewView
  class C_InGameRenderer_ResultSummary["InGameRenderer.ResultSummary (클라이언트)"]
  <<external>> C_InGameRenderer_ResultSummary
  class C_InGameState["InGameState (클라이언트)"]
  <<external>> C_InGameState
  class C_LobbyState["LobbyState (클라이언트)"]
  <<external>> C_LobbyState
  class C_PokemonNumbers["PokemonNumbers (클라이언트)"]
  <<external>> C_PokemonNumbers
  class C_SummonAnimation["SummonAnimation (클라이언트)"]
  <<external>> C_SummonAnimation
  class C_SummonAnimation_Frame["SummonAnimation.Frame (클라이언트)"]
  <<external>> C_SummonAnimation_Frame
  class C_WithdrawAnimation["WithdrawAnimation (클라이언트)"]
  <<external>> C_WithdrawAnimation
  class C_WithdrawAnimation_Frame["WithdrawAnimation.Frame (클라이언트)"]
  <<external>> C_WithdrawAnimation_Frame
  class S_GameRoom["GameRoom (서버)"]
  <<external>> S_GameRoom
  class S_RoomManager["RoomManager (서버)"]
  <<external>> S_RoomManager
  C_BattleAnimation --> P_BattlePosition : queue
  C_BattleAnimation_Frame --> P_BattlePosition
  C_BattleAnimationFrame --> P_BattlePosition
  C_BattleAnimationManager --> P_BattlePosition : faints
  C_BattlePanelRenderer_Command --> P_MegaFormView
  C_BattlePositions --> P_BattlePosition : SummonOrder
  C_DoubleBattleState --> P_BattlePosition : hp
  C_DoubleBattleState --> P_DoubleBattleView : view
  C_DoubleBattleState --> P_MegaFormView : selectedMegaForm
  C_DoubleBattleState --> P_PokemonCatalogResponse : catalog
  C_DoubleBattleState --> P_PokemonView : seenOpponents
  C_DoubleBattleState --> P_TeamMemberView : Active
  C_InGameRenderer_MoveListView --> P_MoveView
  C_InGameRenderer_PokemonListView --> P_PokemonCatalogEntry
  C_InGameRenderer_PreviewView --> P_PokemonCatalogEntry
  C_InGameRenderer_ResultSummary --> P_PokemonView
  C_InGameState --> P_BattleView : battle
  C_InGameState --> P_MegaFormView : selectedMegaForm
  C_InGameState --> P_MoveView : movesById
  C_InGameState --> P_PokemonCatalogEntry : pickedPokemon
  C_InGameState --> P_PokemonCatalogResponse : catalog
  C_InGameState --> P_PokemonSelection : team
  C_InGameState --> P_PokemonView : seenOpponents
  C_InGameState --> P_TeamPreview : preview
  C_InGameState --> P_TypeView : typeFilter
  C_LobbyState --> P_RankingEntry : ranking
  C_LobbyState --> P_RoomSummary : roomList
  C_PokemonNumbers --> P_PokemonCatalogEntry : byLabel
  C_SummonAnimation --> P_BattlePosition : targets
  C_SummonAnimation_Frame --> P_BattlePosition
  C_WithdrawAnimation --> P_BattlePosition : positions
  C_WithdrawAnimation_Frame --> P_BattlePosition
  S_GameRoom --> P_PokemonSelection : HostTeam
  S_RoomManager --> P_PokemonSelection : fixedAiTeam
  P_BattleView --> P_MegaFormView
  P_BattleView --> P_PokemonView
  P_BattleView --> P_TeamMemberView
  P_DoubleBattleView --> P_DoubleSlotView
  P_DoubleBattleView --> P_MegaFormView
  P_DoubleBattleView --> P_TeamMemberView
  P_DoubleSlotView --> P_PokemonView
  P_MoveView --> P_TypeView
  P_PokemonCatalogEntry --> P_TypeView
  P_PokemonCatalogResponse --> P_MoveView
  P_PokemonCatalogResponse --> P_PokemonCatalogEntry
  P_PokemonCatalogResponse --> P_TypeMatchup
  P_PokemonView --> P_PokemonAppearance
  P_PokemonView --> P_TypeView
  P_TeamMemberView --> P_MoveView
  P_TeamMemberView --> P_PokemonView
```
