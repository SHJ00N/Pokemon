using Pokemon.Protocol;

// 2:2 AI 팀 만들기 (설계: docs/design/2026-11-26-double-ai-battle.md 2절 "AI")
// - 포켓몬: 플레이어가 고를 수 있는 폼 중 최종 진화체(고를 수 있는 폼으로 더 진화하지 않음), 한 팀에 같은 종 없음.
//   전설·환상 포함. 메가진화할 수 있으면 메가 폼으로 나온다(리자몽·뮤츠는 X·Y 무작위, 레쿠쟈는 화룡점정을 가짐).
// - 기술 4개: 자기 타입 공격 1, 약점 견제 공격 1, 변화기 1, 무작위 공격 1.
//   후보는 플레이어가 고를 수 있는 기술(6세대, Z·다이맥스 없음)에서 항상 실패하는 기술과 튀어오르기를 뺀 것.
//   공격 기술은 위력 70 이상만 쓴다. 일격필살기는 위력이 없어도 넣고, 자이로볼처럼 위력이 정해지지 않은 기술은 뺀다.
//   포켓몬이 실제로 배우는지와 상관없이 고른다.
static class AiTeamBuilder
{
    public const int TeamSize = 6;
    private const int SplashMoveId = 150;
    private const int MinAttackPower = 70;

    // fixedTeam: 테스트용 고정 팀 (--ai-team). 기술은 배우는지 확인하지 않는다.
    public static BattlePokemon[] Build(GameData data, Random random, PokemonSelection[]? fixedTeam)
    {
        if (fixedTeam != null)
            return fixedTeam.Select(p => new BattlePokemon(data.PokemonById[p.PokemonId],
                p.MoveIds.Select(id => data.MovesById[id]).ToArray())).ToArray();

        PokemonInfo[] selectable = data.PokemonById.Values.Where(RoomManager.IsTeamSelectable).OrderBy(p => p.Id).ToArray();
        var selectableIds = selectable.Select(p => p.Id).ToHashSet();
        PokemonInfo[] finals = selectable.Where(p =>
            !data.EvolutionsByPokemonId.GetValueOrDefault(p.Id, []).Any(selectableIds.Contains)).ToArray();
        PokemonMoveInfo[] pool = selectable.SelectMany(p => data.LearnableMovesByPokemonId[p.Id]).Distinct().Order()
            .Select(id => data.MovesById[id])
            .Where(move => !Battle.FailingMoveIds.Contains(move.Id) && move.Id != SplashMoveId && move.Id != Battle.StruggleMoveId)
            .Where(move => !IsAttack(move) || move.Power >= MinAttackPower || Battle.OhkoMoveIds.Contains(move.Id))
            .ToArray();

        var picked = new List<PokemonInfo>();
        while (picked.Count < TeamSize)
        {
            PokemonInfo pick = finals[random.Next(finals.Length)];
            if (picked.All(p => p.SpeciesId != pick.SpeciesId))
                picked.Add(pick);
        }
        return picked.Select(info => Create(data, random, info, pool)).ToArray();
    }

    private static BattlePokemon Create(GameData data, Random random, PokemonInfo info, PokemonMoveInfo[] pool)
    {
        // 메가진화할 수 있으면 메가 폼으로 만든다 (HP 종족값은 같다).
        IReadOnlyList<PokemonInfo> megaForms = data.MegaFormsByBaseId.GetValueOrDefault(info.Id) ?? [];
        PokemonInfo form = megaForms.Count == 0 ? info : megaForms[random.Next(megaForms.Count)];
        int[] types = form.Type2Id is int second ? [form.Type1Id, second] : [form.Type1Id];
        bool physical = form.BaseAttack >= form.BaseSpAttack;
        var moves = new List<PokemonMoveInfo>();

        // 1. 자기 타입 공격. 레쿠쟈처럼 메가진화에 필요한 기술이 있으면 그것을 넣는다.
        if (data.MegaRequiredMoveByBaseId.TryGetValue(info.Id, out int required) && megaForms.Count > 0)
            moves.Add(data.MovesById[required]);
        else
            AddFrom(moves, random, Prefer(pool.Where(move => IsAttack(move) && types.Contains(move.TypeId)), physical));

        // 2. 약점 견제: 가장 크게 받는 약점 타입 중 하나를 골라, 그 타입에게 효과가 굉장한 타입의 공격
        int[] allTypes = data.TypesById.Keys.Order().ToArray();
        double Taken(int attackType) => types.Aggregate(1.0, (product, defend) => product * data.GetMultiplier(attackType, defend));
        double worst = allTypes.Max(Taken);
        if (worst >= 2)
        {
            int[] weaknesses = allTypes.Where(type => Taken(type) == worst).ToArray();
            int weakness = weaknesses[random.Next(weaknesses.Length)];
            int[] counters = allTypes.Where(type => data.GetMultiplier(type, weakness) >= 2).ToArray();
            AddFrom(moves, random, Prefer(pool.Where(move => IsAttack(move) && counters.Contains(move.TypeId)), physical));
        }

        // 3. 변화기, 4. 무작위 공격. 앞에서 못 채운 칸도 무작위 공격으로 채운다.
        AddFrom(moves, random, pool.Where(move => !IsAttack(move)));
        while (moves.Count < PokemonSelection.MaxMoves)
            AddFrom(moves, random, pool.Where(IsAttack));
        return new BattlePokemon(form, moves.ToArray());
    }

    private static bool IsAttack(PokemonMoveInfo move) => move.Category != "변화";

    // 포켓몬의 강한 공격(물리·특수)과 맞는 기술을 먼저, 없으면 전부.
    private static IEnumerable<PokemonMoveInfo> Prefer(IEnumerable<PokemonMoveInfo> candidates, bool physical)
    {
        PokemonMoveInfo[] all = candidates.ToArray();
        PokemonMoveInfo[] matching = all.Where(move => (move.Category == "물리") == physical).ToArray();
        return matching.Length > 0 ? matching : all;
    }

    // 아직 고르지 않은 후보 중 하나를 무작위로 더한다. 후보가 없으면 그대로 둔다.
    private static void AddFrom(List<PokemonMoveInfo> moves, Random random, IEnumerable<PokemonMoveInfo> candidates)
    {
        PokemonMoveInfo[] left = candidates.Where(move => moves.All(chosen => chosen.Id != move.Id)).ToArray();
        if (left.Length > 0 && moves.Count < PokemonSelection.MaxMoves)
            moves.Add(left[random.Next(left.Length)]);
    }

    // 고정 팀이 6마리이고 포켓몬·기술 번호가 모두 DB에 있는지 서버를 켤 때 확인한다.
    public static void Validate(GameData data, PokemonSelection[] team)
    {
        if (team.Length != TeamSize || team.Any(p => !data.PokemonById.ContainsKey(p.PokemonId) ||
                p.MoveIds is not { Length: > 0 } || p.MoveIds.Any(id => !data.MovesById.ContainsKey(id))))
            throw new InvalidDataException($"--ai-team은 포켓몬 {TeamSize}마리와 DB에 있는 기술 번호여야 합니다.");
    }
}
