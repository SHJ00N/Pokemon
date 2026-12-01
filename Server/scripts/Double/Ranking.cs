using System.Text.Json;
using Pokemon.Protocol;

// 2:2 AI 대전 랭킹: 닉네임별 최고 연승(1승 = 1점). 서버 실행 폴더의 ranking.json에 저장해 서버를 다시 켜도 남는다.
// roomsLock 안에서만 쓴다.
sealed class Ranking
{
    private readonly string path;
    private readonly Dictionary<string, int> best;

    public Ranking(string path)
    {
        this.path = path;
        best = File.Exists(path)
            ? JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(path)) ?? new()
            : new();
    }

    // 이번 도전의 연승이 그 닉네임의 최고 기록보다 높으면 바꾸고 파일에 쓴다.
    public void Record(string nickname, int streak)
    {
        if (best.GetValueOrDefault(nickname) >= streak)
            return;
        best[nickname] = streak;
        File.WriteAllText(path, JsonSerializer.Serialize(best));
    }

    // 최고 연승이 높은 순, 같으면 닉네임 순
    public RankingEntry[] Top(int count) => best
        .OrderByDescending(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal)
        .Take(count).Select(pair => new RankingEntry(pair.Key, pair.Value)).ToArray();
}
