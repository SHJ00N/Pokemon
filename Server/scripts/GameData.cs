using System.Collections.Frozen;
using Microsoft.Data.Sqlite;

internal sealed record PokemonTypeInfo(int Id, string Name, string ColorRgb);

internal sealed record PokemonMoveInfo(
    int Id, string Name, int TypeId, string Category,
    int? Power, int? Accuracy, int Pp, int Priority, bool IsMultiHit, int Generation);

internal sealed record StatusConditionInfo(int Id, string Code, string Name);

internal sealed record MoveStatusEffectInfo(
    int MoveId, int StatusId, double Chance, string Target, string Timing, int EffectGroup);

// 기술 부가 효과 (MoveMeta). 값의 의미는 Server/resources/db/README.md "기술 부가 효과"
internal sealed record MoveMetaInfo(
    int MoveId, string Category, string Target, string? Ailment, int AilmentChance,
    int? MinHits, int? MaxHits, int? MinTurns, int? MaxTurns,
    int Drain, int Healing, int CritRate, int FlinchChance, int StatChance);

// 기술의 능력치 변화 (MoveStatChange). Stat: attack, defense, special-attack, special-defense, speed, accuracy, evasion
// Target: self(자신) 또는 opponent(상대)
internal sealed record MoveStatChangeInfo(int MoveId, string Stat, int Change, int Chance, string Target);

// Id: 폼 번호 (기본 폼 = 전국도감 번호, 다른 폼 = 10001 이후). SpeciesId: 전국도감 번호
// IsSelectable: 팀에 넣을 수 있는 폼인지 (메가진화·거다이맥스 등 전투 중에만 되는 폼은 false)
internal sealed record PokemonInfo(
    int Id,
    int SpeciesId,
    string Name,
    string? FormName,
    bool IsDefault,
    bool IsSelectable,
    int Type1Id,
    int? Type2Id,
    int BaseHp,
    int BaseAttack,
    int BaseDefense,
    int BaseSpAttack,
    int BaseSpDefense,
    int BaseSpeed,
    int Weight,    // 몸무게 (0.1kg 단위)
    int Generation);

/* 
db에서 추출한 기본 데이터
테이블 목록 : 포켓몬(폼), 타입, 기술, 타입간 상관 관계, 포켓몬별 기술 목록, 상태이상, 기술별 상태이상 효과,
              기술 부가 효과(MoveMeta), 기술의 능력치 변화(MoveStatChange)
포켓몬·기술·타입·상성은 현재 세대(페어리 포함 18타입) 데이터다.
PokemonFormChange에서 6세대 메가진화 관계를 읽는다. (Server/resources/db/README.md)

*/

internal sealed class GameData
{
    // 실행중 변경되지 않는 데이터이므로 FrozenDictionary 사용
    public FrozenDictionary<int, PokemonInfo> PokemonById { get; } // 포켓몬 테이블
    public FrozenDictionary<int, IReadOnlyList<PokemonInfo>> MegaFormsByBaseId { get; }
    public FrozenDictionary<int, int> MegaRequiredMoveByBaseId { get; } // 메가진화하려면 알고 있어야 하는 기술 (레쿠쟈: 화룡점정)
    public FrozenDictionary<int, PokemonTypeInfo> TypesById { get; } // 타입 테이블
    public FrozenDictionary<int, PokemonMoveInfo> MovesById { get; } // 기술 테이블
    public FrozenDictionary<int, StatusConditionInfo> StatusConditionsById { get; } // 상태이상 테이블
    public FrozenDictionary<int, IReadOnlyList<MoveStatusEffectInfo>> MoveStatusEffectsByMoveId { get; } // 기술의 상태이상 적용 확률 테이블
    public FrozenDictionary<int, MoveMetaInfo> MoveMetaById { get; } // 기술 부가 효과 테이블 (없는 기술도 있다)
    public FrozenDictionary<int, IReadOnlyList<MoveStatChangeInfo>> MoveStatChangesByMoveId { get; } // 기술의 능력치 변화 테이블
    public FrozenDictionary<int, FrozenSet<string>> MoveFlagsByMoveId { get; } // 기술 플래그 (contact, snatch, mirror, heal 등)
    public FrozenDictionary<(int AttackTypeId, int DefendTypeId), double> EffectivenessByType { get; } // 타입 상성 테이블

    public FrozenDictionary<int, FrozenSet<int>> LearnableMovesByPokemonId { get; } // 배우는 기술 목록 테이블
    // 진화 관계: 폼 번호 → 진화한 폼 번호들 (PokemonEvolution). 2:2 AI가 최종 진화체를 고를 때 쓴다.
    public FrozenDictionary<int, int[]> EvolutionsByPokemonId { get; private init; } = FrozenDictionary<int, int[]>.Empty;

    private GameData(
        FrozenDictionary<int, PokemonInfo> pokemonById,
        FrozenDictionary<int, PokemonTypeInfo> typesById,
        FrozenDictionary<int, PokemonMoveInfo> movesById,
        FrozenDictionary<(int AttackTypeId, int DefendTypeId), double> effectivenessByType,
        FrozenDictionary<int, FrozenSet<int>> learnableMovesByPokemonId,
        FrozenDictionary<int, StatusConditionInfo> statusConditionsById,
        FrozenDictionary<int, IReadOnlyList<MoveStatusEffectInfo>> moveStatusEffectsByMoveId,
        FrozenDictionary<int, MoveMetaInfo> moveMetaById,
        FrozenDictionary<int, IReadOnlyList<MoveStatChangeInfo>> moveStatChangesByMoveId,
        FrozenDictionary<int, FrozenSet<string>> moveFlagsByMoveId,
        FrozenDictionary<int, IReadOnlyList<PokemonInfo>> megaFormsByBaseId,
        FrozenDictionary<int, int> megaRequiredMoveByBaseId)
    {
        MoveFlagsByMoveId = moveFlagsByMoveId;
        PokemonById = pokemonById;
        MegaFormsByBaseId = megaFormsByBaseId;
        MegaRequiredMoveByBaseId = megaRequiredMoveByBaseId;
        TypesById = typesById;
        MovesById = movesById;
        EffectivenessByType = effectivenessByType;
        LearnableMovesByPokemonId = learnableMovesByPokemonId;
        StatusConditionsById = statusConditionsById;
        MoveStatusEffectsByMoveId = moveStatusEffectsByMoveId;
        MoveMetaById = moveMetaById;
        MoveStatChangesByMoveId = moveStatChangesByMoveId;
    }

    public static GameData Load(string databasePath)
    {
        if (!File.Exists(databasePath))
            throw new FileNotFoundException(databasePath + "포켓몬 DB 파일을 찾을 수 없습니다.", databasePath);

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadOnly
        }.ToString();

        using var connection = new SqliteConnection(connectionString);
        connection.Open();

        FrozenDictionary<int, PokemonTypeInfo> types = LoadTypes(connection);
        FrozenDictionary<int, PokemonInfo> pokemon = LoadPokemons(connection);
        FrozenDictionary<int, PokemonMoveInfo> moves = LoadMoves(connection);
        FrozenDictionary<(int AttackTypeId, int DefendTypeId), double> effectiveness =
            LoadEffectiveness(connection);

        // 데이터 유효성 확인
        foreach (PokemonInfo entry in pokemon.Values)
        {
            if (!types.ContainsKey(entry.Type1Id) ||
                (entry.Type2Id is int type2Id && !types.ContainsKey(type2Id)))
                throw new InvalidDataException($"포켓몬 {entry.Id}의 타입 ID가 유효하지 않습니다.");
        }
        foreach (PokemonMoveInfo entry in moves.Values)
        {
            if (!types.ContainsKey(entry.TypeId))
                throw new InvalidDataException($"기술 {entry.Id}의 타입 ID가 유효하지 않습니다.");
        }
        if (effectiveness.Count != types.Count * types.Count ||
            effectiveness.Keys.Any(pair =>
                !types.ContainsKey(pair.AttackTypeId) || !types.ContainsKey(pair.DefendTypeId)))
            throw new InvalidDataException("타입 상성표에 누락되거나 유효하지 않은 조합이 있습니다.");

        var learnsets = LoadLearnsets(connection, pokemon, moves);
        var statuses = LoadStatusConditions(connection);
        var statusEffects = LoadMoveStatusEffects(connection, moves, statuses);
        var moveMeta = LoadMoveMeta(connection, moves);
        var statChanges = LoadMoveStatChanges(connection, moves);
        var flags = LoadMoveFlags(connection, moves);
        var megaForms = LoadMegaForms(connection, pokemon);
        var megaRequiredMoves = LoadMegaRequiredMoves(connection, megaForms, moves);
        return new GameData(pokemon, types, moves, effectiveness, learnsets, statuses, statusEffects,
            moveMeta, statChanges, flags, megaForms, megaRequiredMoves)
        {
            EvolutionsByPokemonId = LoadEvolutions(connection, pokemon)
        };
    }

    private static FrozenDictionary<int, int[]> LoadEvolutions(SqliteConnection connection, FrozenDictionary<int, PokemonInfo> pokemon)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT from_pokemon_id, to_pokemon_id FROM PokemonEvolution ORDER BY from_pokemon_id, to_pokemon_id";
        using var reader = command.ExecuteReader();
        var evolutions = new Dictionary<int, List<int>>();
        while (reader.Read())
        {
            int from = reader.GetInt32(0), to = reader.GetInt32(1);
            if (!pokemon.ContainsKey(from) || !pokemon.ContainsKey(to))
                throw new InvalidDataException($"진화 관계 {from} → {to}의 포켓몬이 없습니다.");
            if (!evolutions.TryGetValue(from, out var targets))
                evolutions.Add(from, targets = []);
            targets.Add(to);
        }
        return evolutions.ToFrozenDictionary(pair => pair.Key, pair => pair.Value.ToArray());
    }

    // 두 타입의 상성 관계에 따른 데미지 배율
    public double GetMultiplier(int attackTypeId, int defendTypeId) =>
        EffectivenessByType[(attackTypeId, defendTypeId)];

    private static FrozenDictionary<int, IReadOnlyList<PokemonInfo>> LoadMegaForms(
        SqliteConnection connection, FrozenDictionary<int, PokemonInfo> pokemon)
    {
        // 기존 이미지가 있는 6세대 메가 폼은 DB에서 메가독침붕(10090)까지다.
        const int LastGen6MegaFormId = 10090;
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT base_pokemon_id, pokemon_id
            FROM PokemonFormChange
            WHERE method = 'mega' AND pokemon_id <= $lastFormId
            ORDER BY base_pokemon_id, pokemon_id
            """;
        command.Parameters.AddWithValue("$lastFormId", LastGen6MegaFormId);
        using var reader = command.ExecuteReader();
        var forms = new Dictionary<int, List<PokemonInfo>>();
        while (reader.Read())
        {
            int baseId = reader.GetInt32(0);
            PokemonInfo form = pokemon[reader.GetInt32(1)];
            if (pokemon[baseId].SpeciesId != form.SpeciesId || pokemon[baseId].BaseHp != form.BaseHp)
                throw new InvalidDataException($"메가진화 폼 {form.Id}의 종 또는 HP 종족값이 기본 폼과 다릅니다.");
            if (!forms.TryGetValue(baseId, out var options))
                forms.Add(baseId, options = []);
            options.Add(form);
        }
        return forms.ToFrozenDictionary(pair => pair.Key, pair => (IReadOnlyList<PokemonInfo>)pair.Value.AsReadOnly());
    }

    // 메가진화하려면 그 기술을 알고 있어야 하는 포켓몬 (6세대 ORAS: 레쿠쟈는 화룡점정)
    private static FrozenDictionary<int, int> LoadMegaRequiredMoves(SqliteConnection connection,
        FrozenDictionary<int, IReadOnlyList<PokemonInfo>> megaForms, FrozenDictionary<int, PokemonMoveInfo> moves)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT base_pokemon_id, move_id
            FROM PokemonFormChange
            WHERE method = 'mega' AND move_id IS NOT NULL
            """;
        using var reader = command.ExecuteReader();
        var required = new Dictionary<int, int>();
        while (reader.Read())
        {
            int baseId = reader.GetInt32(0), moveId = reader.GetInt32(1);
            if (!megaForms.ContainsKey(baseId))
                continue;
            if (!moves.ContainsKey(moveId))
                throw new InvalidDataException($"포켓몬 {baseId}의 메가진화에 필요한 기술 {moveId}가 없습니다.");
            required.Add(baseId, moveId);
        }
        return required.ToFrozenDictionary();
    }

    private static FrozenDictionary<int, PokemonInfo> LoadPokemons(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT p.pokemon_id, p.species_id, p.name, form_name, is_default, is_selectable,
                   type1_id, type2_id,
                   base_hp, base_attack, base_defense,
                   base_sp_attack, base_sp_defense, base_speed, weight, s.generation
            FROM Pokemon p
            JOIN PokemonSpecies s ON s.species_id = p.species_id
            ORDER BY p.pokemon_id
            """;
        using var reader = command.ExecuteReader();

        var pokemonById = new Dictionary<int, PokemonInfo>();
        while(reader.Read())
        {
            var pokemon = new PokemonInfo(
                reader.GetInt32(0),
                reader.GetInt32(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetBoolean(4),
                reader.GetBoolean(5),
                reader.GetInt32(6),
                reader.IsDBNull(7) ? null : reader.GetInt32(7),
                reader.GetInt32(8),
                reader.GetInt32(9),
                reader.GetInt32(10),
                reader.GetInt32(11),
                reader.GetInt32(12),
                reader.GetInt32(13),
                reader.GetInt32(14),
                reader.GetInt32(15));
            if (!pokemonById.TryAdd(pokemon.Id, pokemon))
                throw new InvalidDataException($"중복된 포켓몬 번호: {pokemon.Id}");
        }

        if (pokemonById.Count == 0)
            throw new InvalidDataException("포켓몬 DB가 비어 있습니다.");

        return pokemonById.ToFrozenDictionary();
    }

    private static FrozenDictionary<int, FrozenSet<int>> LoadLearnsets(
        SqliteConnection connection, FrozenDictionary<int, PokemonInfo> pokemon,
        FrozenDictionary<int, PokemonMoveInfo> moves)
    {
        var learnsets = pokemon.Keys.ToDictionary(id => id, _ => new HashSet<int>());
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT pokemon_id, move_id FROM PokemonLearnset";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            int pokemonId = reader.GetInt32(0);
            int moveId = reader.GetInt32(1);
            if (!learnsets.TryGetValue(pokemonId, out var ids) || !moves.ContainsKey(moveId))
                throw new InvalidDataException($"잘못된 습득 기술 연결: {pokemonId}, {moveId}");
            if (!ids.Add(moveId))
                throw new InvalidDataException($"중복된 습득 기술 연결: {pokemonId}, {moveId}");
        }
        if (learnsets.Values.Any(ids => ids.Count == 0))
            throw new InvalidDataException("포켓몬의 습득 기술 목록이 누락되었습니다.");
        return learnsets.ToFrozenDictionary(pair => pair.Key, pair => pair.Value.ToFrozenSet());
    }
    private static FrozenDictionary<int, PokemonTypeInfo> LoadTypes(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT type_id, name, color_rgb FROM Type ORDER BY type_id";
        using var reader = command.ExecuteReader();
        var types = new Dictionary<int, PokemonTypeInfo>();
        while (reader.Read())
        {
            var type = new PokemonTypeInfo(
                reader.GetInt32(0), reader.GetString(1), reader.GetString(2));
            if (!types.TryAdd(type.Id, type))
                throw new InvalidDataException($"중복된 타입 ID: {type.Id}");
        }

        if (types.Count == 0)
            throw new InvalidDataException("타입 DB가 비어 있습니다.");
        return types.ToFrozenDictionary();
    }

    private static FrozenDictionary<int, PokemonMoveInfo> LoadMoves(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT move_id, name, type_id, category, power, accuracy, pp, priority, is_multi_hit, generation
            FROM PokemonMove ORDER BY move_id
            """;
        using var reader = command.ExecuteReader();
        var moves = new Dictionary<int, PokemonMoveInfo>();
        while (reader.Read())
        {
            var move = new PokemonMoveInfo(
                reader.GetInt32(0), reader.GetString(1), reader.GetInt32(2),
                reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetInt32(4),
                reader.IsDBNull(5) ? null : reader.GetInt32(5), reader.GetInt32(6), reader.GetInt32(7),
                reader.GetBoolean(8), reader.GetInt32(9));
            if (!moves.TryAdd(move.Id, move))
                throw new InvalidDataException($"중복된 기술 ID: {move.Id}");
        }

        if (moves.Count == 0)
            throw new InvalidDataException("기술 DB가 비어 있습니다.");
        return moves.ToFrozenDictionary();
    }

    private static FrozenDictionary<int, StatusConditionInfo> LoadStatusConditions(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT status_id, code, name FROM StatusCondition ORDER BY status_id";
        using var reader = command.ExecuteReader();
        var statuses = new Dictionary<int, StatusConditionInfo>();
        while (reader.Read())
        {
            var status = new StatusConditionInfo(reader.GetInt32(0), reader.GetString(1), reader.GetString(2));
            if (!statuses.TryAdd(status.Id, status))
                throw new InvalidDataException($"중복된 상태이상 ID: {status.Id}");
        }
        return statuses.ToFrozenDictionary();
    }

    private static FrozenDictionary<int, IReadOnlyList<MoveStatusEffectInfo>> LoadMoveStatusEffects(
        SqliteConnection connection, FrozenDictionary<int, PokemonMoveInfo> moves,
        FrozenDictionary<int, StatusConditionInfo> statuses)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT move_id, status_id, chance, target, timing, effect_group
            FROM MoveStatusEffect ORDER BY move_id, effect_group, status_id
            """;
        using var reader = command.ExecuteReader();
        var effects = moves.Keys.ToDictionary(id => id, _ => new List<MoveStatusEffectInfo>());
        while (reader.Read())
        {
            var effect = new MoveStatusEffectInfo(reader.GetInt32(0), reader.GetInt32(1), reader.GetDouble(2),
                reader.GetString(3), reader.GetString(4), reader.GetInt32(5));
            if (!effects.TryGetValue(effect.MoveId, out var list) || !statuses.ContainsKey(effect.StatusId))
                throw new InvalidDataException($"상태이상 효과의 기술 또는 상태 ID가 유효하지 않습니다: {effect.MoveId}");
            list.Add(effect);
        }

        foreach (var list in effects.Values)
        {
            foreach (var group in list.Where(e => e.EffectGroup > 0)
                         .GroupBy(e => (e.EffectGroup, e.Target, e.Timing)))
            {
                if (group.Sum(e => e.Chance) > 100 + 1e-9)
                    throw new InvalidDataException("상태이상 선택 그룹의 확률 합계가 100%를 초과합니다.");
            }
        }

        return effects.ToFrozenDictionary(pair => pair.Key,
            pair => (IReadOnlyList<MoveStatusEffectInfo>)pair.Value.AsReadOnly());
    }

    private static FrozenDictionary<int, MoveMetaInfo> LoadMoveMeta(
        SqliteConnection connection, FrozenDictionary<int, PokemonMoveInfo> moves)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT move_id, category, target, ailment, ailment_chance, min_hits, max_hits, min_turns, max_turns,
                   drain, healing, crit_rate, flinch_chance, stat_chance
            FROM MoveMeta ORDER BY move_id
            """;
        using var reader = command.ExecuteReader();
        int? OptionalInt(int index) => reader.IsDBNull(index) ? null : reader.GetInt32(index);
        var meta = new Dictionary<int, MoveMetaInfo>();
        while (reader.Read())
        {
            var entry = new MoveMetaInfo(reader.GetInt32(0), reader.GetString(1), reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3), reader.GetInt32(4),
                OptionalInt(5), OptionalInt(6), OptionalInt(7), OptionalInt(8),
                reader.GetInt32(9), reader.GetInt32(10), reader.GetInt32(11), reader.GetInt32(12), reader.GetInt32(13));
            if (!moves.ContainsKey(entry.MoveId) || !meta.TryAdd(entry.MoveId, entry))
                throw new InvalidDataException($"기술 부가 효과의 기술 번호가 잘못되었습니다: {entry.MoveId}");
        }
        return meta.ToFrozenDictionary();
    }

    private static FrozenDictionary<int, IReadOnlyList<MoveStatChangeInfo>> LoadMoveStatChanges(
        SqliteConnection connection, FrozenDictionary<int, PokemonMoveInfo> moves)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT move_id, stat, change, chance, target FROM MoveStatChange ORDER BY move_id, rowid";
        using var reader = command.ExecuteReader();
        var changes = moves.Keys.ToDictionary(id => id, _ => new List<MoveStatChangeInfo>());
        while (reader.Read())
        {
            var change = new MoveStatChangeInfo(reader.GetInt32(0), reader.GetString(1), reader.GetInt32(2),
                reader.GetInt32(3), reader.GetString(4));
            if (!changes.TryGetValue(change.MoveId, out var list))
                throw new InvalidDataException($"능력치 변화의 기술 번호가 잘못되었습니다: {change.MoveId}");
            list.Add(change);
        }
        return changes.ToFrozenDictionary(pair => pair.Key,
            pair => (IReadOnlyList<MoveStatChangeInfo>)pair.Value.AsReadOnly());
    }

    // 모든 기술에 대해 플래그 집합을 돌려준다 (플래그가 없으면 빈 집합).
    private static FrozenDictionary<int, FrozenSet<string>> LoadMoveFlags(
        SqliteConnection connection, FrozenDictionary<int, PokemonMoveInfo> moves)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT move_id, flag FROM MoveFlag";
        using var reader = command.ExecuteReader();
        var flags = moves.Keys.ToDictionary(id => id, _ => new HashSet<string>());
        while (reader.Read())
        {
            if (!flags.TryGetValue(reader.GetInt32(0), out var set))
                throw new InvalidDataException($"기술 플래그의 기술 번호가 잘못되었습니다: {reader.GetInt32(0)}");
            set.Add(reader.GetString(1));
        }
        return flags.ToFrozenDictionary(pair => pair.Key, pair => pair.Value.ToFrozenSet());
    }

    private static FrozenDictionary<(int AttackTypeId, int DefendTypeId), double>
        LoadEffectiveness(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT attack_type_id, defend_type_id, multiplier
            FROM TypeEffectiveness
            """;
        using var reader = command.ExecuteReader();
        var effectiveness = new Dictionary<(int AttackTypeId, int DefendTypeId), double>();
        while (reader.Read())
        {
            var pair = (reader.GetInt32(0), reader.GetInt32(1));
            if (!effectiveness.TryAdd(pair, reader.GetDouble(2)))
                throw new InvalidDataException($"중복된 타입 상성: {pair}");
        }

        return effectiveness.ToFrozenDictionary();
    }
}
