namespace Client;

sealed class HpTween
{
    private const int HpTweenMilliseconds = 600;
    private int key = int.MinValue;
    private double from, to;
    private long start;

    public int Value(long now)
    {
        double t = Math.Clamp((now - start) / (double)HpTweenMilliseconds, 0, 1);
        double eased = 1 - (1 - t) * (1 - t);
        return (int)Math.Round(from + (to - from) * eased);
    }
    public bool Running(long now) => now - start < HpTweenMilliseconds && from != to;

    public void SetTarget(int pokemonKey, int hp, long now)
    {
        if (pokemonKey != key)
        {
            key = pokemonKey;
            from = to = hp;
            start = now;
            return;
        }
        if (hp == (int)to) return;
        from = Value(now);
        to = hp;
        start = now;
    }
}
