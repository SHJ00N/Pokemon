// 2:2 AI의 판단.
// 1단계: 쓸 수 있는 기술과 살아 있는 상대 중 무작위, 교체는 내보낼 수 있는 첫 포켓몬. (2단계에서 규칙대로 바뀐다)
// 시간 초과로 플레이어 기술을 대신 고를 때도 같은 방식으로 고른다.
static class AiBrain
{
    // MoveSlot: 기술 슬롯(1부터), Target: 하나를 노리는 기술의 대상, Struggling: 쓸 수 있는 기술이 없어 발버둥
    public static (int MoveSlot, BattleSlot? Target, bool Struggling) ChooseAction(Battle battle, BattleSlot slot)
    {
        int[] usable = Enumerable.Range(1, slot.Current.Moves.Length)
            .Where(moveSlot => battle.MoveBlockedBy(slot, moveSlot) == null).ToArray();
        BattleSlot[] foes = battle.OpposingSide(slot.Side).Slots.Where(foe => !foe.Vacant && foe.Current.Hp > 0).ToArray();
        int move = usable.Length == 0 ? 1 : usable[battle.Random.Next(usable.Length)];
        BattleSlot? target = foes.Length == 0 ? null : foes[battle.Random.Next(foes.Length)];
        return (move, target, usable.Length == 0);
    }

    // 쓰러졌거나 턴 도중 교체할 때 내보낼 팀 번호
    public static int ChooseReplacement(Battle battle, BattleSlot slot) => battle.BenchOf(slot).First();
}
