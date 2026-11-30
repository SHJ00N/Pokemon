using Pokemon.Protocol;

// 2:2 AI 팀 만들기.
// 1단계: 플레이어가 고를 수 있는 폼 중 서로 다른 종 6마리, 각자 배우는 기술 중 무작위 최대 4개.
// (2단계에서 최종 진화체·메가 상태·기술 4개 규칙으로 바뀐다.)
static class AiTeamBuilder
{
    public const int TeamSize = 6;

    // fixedTeam: 테스트용 고정 팀 (--ai-team). 기술은 배우는지 확인하지 않는다.
    public static BattlePokemon[] Build(GameData data, Random random, PokemonSelection[]? fixedTeam)
    {
        if (fixedTeam != null)
            return fixedTeam.Select(p => new BattlePokemon(data.PokemonById[p.PokemonId],
                p.MoveIds.Select(id => data.MovesById[id]).ToArray())).ToArray();

        PokemonInfo[] candidates = data.PokemonById.Values.Where(RoomManager.IsTeamSelectable).OrderBy(p => p.Id).ToArray();
        var picked = new List<PokemonInfo>();
        while (picked.Count < TeamSize)
        {
            PokemonInfo pick = candidates[random.Next(candidates.Length)];
            if (picked.All(p => p.SpeciesId != pick.SpeciesId))
                picked.Add(pick);
        }
        return picked.Select(info =>
        {
            int[] moves = data.LearnableMovesByPokemonId[info.Id].Order().OrderBy(_ => random.Next())
                .Take(PokemonSelection.MaxMoves).ToArray();
            return new BattlePokemon(info, moves.Select(id => data.MovesById[id]).ToArray());
        }).ToArray();
    }

    // 고정 팀이 6마리이고 포켓몬·기술 번호가 모두 DB에 있는지 서버를 켤 때 확인한다.
    public static void Validate(GameData data, PokemonSelection[] team)
    {
        if (team.Length != TeamSize || team.Any(p => !data.PokemonById.ContainsKey(p.PokemonId) ||
                p.MoveIds is not { Length: > 0 } || p.MoveIds.Any(id => !data.MovesById.ContainsKey(id))))
            throw new InvalidDataException($"--ai-team은 포켓몬 {TeamSize}마리와 DB에 있는 기술 번호여야 합니다.");
    }
}
