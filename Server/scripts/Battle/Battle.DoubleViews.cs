using System.Text.Json;
using Pokemon.Protocol;

// 2:2 화면 정보 (DOUBLE_STATE). 접속한 플레이어마다 자기 자리 기준으로 만든다. AI(접속 없음)에게는 보내지 않는다.
partial class Battle
{
    private void SendDoubleState(BattleSlot? megaEvolved)
    {
        foreach (BattleSide side in new[] { HostSide, GuestSide })
        {
            BattleSide foes = OpposingSide(side);
            foreach (BattleSlot mine in side.Slots.Where(slot => slot.Owner.Session != null))
            {
                int[] teamIndices = mine.Owner.TeamIndices.ToArray();
                var team = teamIndices.Select(index => side.Team[index]).Select(p => new TeamMemberView(GetPokemon(p),
                    p.Moves.Select(move => GetMove(move) with
                    {
                        BlockedByGravity = p == mine.Current && IsBlockedByGravity(move.Move)
                    }).ToArray())).ToArray();
                int? myActive = mine.Vacant ? null : Array.IndexOf(teamIndices, mine.Active);
                string[] moveTargets = mine.Current.Moves
                    .Select(move => data.MoveMetaById.GetValueOrDefault(move.Move.Id)?.Target ?? "selected-pokemon").ToArray();
                MegaFormView[] megaForms = GetMegaForms(mine).Select(form => new MegaFormView(form.Id, form.Name)).ToArray();
                string prefix = megaEvolved == null ? "DOUBLE_STATE "
                    : megaEvolved.Side == side ? "DOUBLE_MEGA SELF " : "DOUBLE_MEGA OPPONENT ";
                Send(mine.Owner, prefix + JsonSerializer.Serialize(new DoubleBattleView(team, mine.Index, myActive,
                    side.Slots.Select(SlotView).ToArray(), foes.Slots.Select(SlotView).ToArray(), GetFieldEffects(), moveTargets,
                    megaForms.Length > 0, Weather, Terrain, megaForms, GetSideEffects(side), GetSideEffects(foes))));
            }
        }
    }

    // 빈 자리는 포켓몬 없이 주인만 보낸다.
    private DoubleSlotView SlotView(BattleSlot slot) =>
        new(slot.Vacant ? null : GetPokemon(slot.Current), slot.Owner.Session?.Nickname ?? "AI");
}
