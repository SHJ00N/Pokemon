using Pokemon.Protocol;

namespace Client;

static class BattlePositions
{
    public static readonly BattlePosition[] SummonOrder =
        [BattlePosition.Player, BattlePosition.Ally, BattlePosition.OpponentLeft, BattlePosition.OpponentRight];

    public static bool IsFriendly(this BattlePosition position) => position is BattlePosition.Player or BattlePosition.Ally;

    public static BattlePosition FromSide(bool onPlayer) => onPlayer ? BattlePosition.Player : BattlePosition.OpponentLeft;

    public static BattlePosition Pair(bool player, bool opponent) =>
        (player ? BattlePosition.Player : BattlePosition.None) | (opponent ? BattlePosition.OpponentLeft : BattlePosition.None);

    public static DoubleSlotView At(this DoubleBattleView view, BattlePosition position) => position switch
    {
        BattlePosition.Player => view.Allies[view.MySlot],
        BattlePosition.Ally => view.Allies[1 - view.MySlot],
        BattlePosition.OpponentLeft => view.Opponents[0],
        _ => view.Opponents[1]
    };
}

// 렌더러에 넘길 시점의 값만 담는다.
readonly record struct BattleAnimationFrame(int IdleOffset, BattlePosition FlashTarget, BattleAnimation.Frame? Attack,
    double PlayerFaint, double AllyFaint, double OpponentLeftFaint, double OpponentRightFaint,
    BattlePosition OverlayTarget, StatusAnimation.Effect? StatusEffect, int? HealingImage,
    SummonAnimation.Frame? Summon, WithdrawAnimation.Frame? Withdraw, MegaEvolutionAnimation.Frame? MegaEvolution)
{
    public double FaintProgress(BattlePosition position) => position switch
    {
        BattlePosition.Player => PlayerFaint,
        BattlePosition.Ally => AllyFaint,
        BattlePosition.OpponentLeft => OpponentLeftFaint,
        _ => OpponentRightFaint
    };
}
