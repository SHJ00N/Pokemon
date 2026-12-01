using System.Text.Json.Serialization;

namespace Pokemon.Protocol;

public sealed record TypeView(int TypeId, string Name, string ColorRgb);
// Category: 물리·특수·변화. 포켓몬 목록(POKEMON_CATALOG)에만 넣고, 전투 화면 정보에서는 null이라 JSON에 쓰지 않는다.
public sealed record MoveView(int MoveId, string Name, TypeView Type, int? Power, int? Accuracy,
    int? Pp = null, int? MaxPp = null, bool BlockedByGravity = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Category = null);
// 변신으로 표시할 그림의 폼 번호와, 그 그림이 없을 때 쓸 종 번호
public sealed record PokemonAppearance(int PokemonId, int SpeciesId);
// PokemonId: 폼 번호 (기본 폼은 전국도감 번호, 리전폼 등은 10001 이후). SpeciesId: 전국도감 번호
// Status: 교체해도 남는 상태이상의 한국어 이름(마비, 잠듦, 얼음, 화상, 독, 맹독). 없으면 null
// StatChanges: 0이 아닌 능력치 랭크와 기충전. 예: ["공격 +2", "스피드 -1", "기충전"]
public sealed record PokemonView(int PokemonId, int SpeciesId, string Name, int CurrentHp, int MaxHp, TypeView[] Types,
    string? Status, string[]? StatChanges, PokemonAppearance? Appearance = null);
// FormName: 같은 종의 다른 폼과 구분하는 이름 (알로라의 모습, 어택폼 등). 구분할 필요가 없으면 null
public sealed record PokemonCatalogEntry(int PokemonId, int SpeciesId, string Name, string? FormName,
    TypeView[] Types, int[] LearnableMoveIds, int Generation = 0, bool CanMegaEvolve = false);
// TypeChart: 공격 타입 → 방어 타입 상성 배율 중 1배가 아닌 것. 클라이언트가 기술 창에 상대에게 쓸 때의 효과를 보이는 데 쓴다.
public sealed record TypeMatchup(int Attack, int Defense, double Multiplier);
public sealed record PokemonCatalogResponse(PokemonCatalogEntry[] Pokemon, MoveView[] Moves, TypeMatchup[]? TypeChart = null);
// 팀 미리보기(TEAM_PREVIEW): 양쪽 팀이 다 정해지면 서로의 팀(폼 번호)을 보여 주고 선봉을 고르게 한다(LEAD 1~3).
// 상대 팀은 포켓몬만 공개하고 기술은 공개하지 않는다. Seconds: 선봉 선택 제한시간
public sealed record TeamPreview(int[] Mine, int[] Opponent, int Seconds);
public sealed record PokemonSelection(int PokemonId, int[] MoveIds)
{
    public const int MaxMoves = 4;

    public static int RequiredMoveCount(int learnableMoveCount) => Math.Min(MaxMoves, learnableMoveCount);
}

// 로비의 방 목록 한 줄. 방 이름은 "<HostName>의 방"으로 표시한다.
// PlayerCount가 2이거나 InGame이면 들어갈 수 없다.
public sealed record RoomSummary(int RoomId, string HostName, int PlayerCount, bool InGame);

// 전투 화면 정보. 받는 플레이어 기준으로 내 팀 전체와 상대의 현재 출전 포켓몬만 담는다.
public sealed record TeamMemberView(PokemonView Pokemon, MoveView[] Moves);
public sealed record MegaFormView(int PokemonId, string Name);
// FieldEffects는 화면 표시용 문구이며, Weather와 Terrain은 현재 적용된 날씨·필드 코드다.
public sealed record BattleView(TeamMemberView[] Team, int Active, PokemonView Opponent, string[] FieldEffects,
    bool CanMegaEvolve = false, string? Weather = null, string? Terrain = null, MegaFormView[]? MegaForms = null);
