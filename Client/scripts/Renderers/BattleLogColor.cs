namespace Client;

// 전투 기록 한 줄을 우리 편·상대 편 색으로 칠한다(1:1, 2:2 공통).
// 서버는 받는 사람 시점으로 보내며 상대 포켓몬 앞에는 "상대"를 붙인다. 예: "상대 뮤츠의 사이코키네시스!"
static class BattleLogColor
{
    private const string Ours = "#7EC8FF", Opponent = "#FF8C8C";            // 최근 줄
    private const string OlderOurs = "#4F86AD", OlderOpponent = "#AD5C5C";  // 1:1 기록 창의 지난 줄

    // true: 우리 편 줄, false: 상대 편 줄, null: 날씨·필드처럼 어느 편도 아닌 줄.
    // ourNames: 지금까지 우리 편으로 나온 포켓몬 이름(메가진화 전 이름 포함). 줄이 들어온 순간에 나눈다.
    // "X가 쓰러졌다!"는 쓰러뜨린 편의 색이다. 상대 포켓몬이 쓰러지면 우리 편 색, 우리 포켓몬이 쓰러지면 상대 편 색.
    public static bool? SideOf(string line, IReadOnlyCollection<string> ourNames) =>
        line.EndsWith("쓰러졌다!") && SubjectSide(line, ourNames) is bool fainted ? !fainted : SubjectSide(line, ourNames);

    private static bool? SubjectSide(string line, IReadOnlyCollection<string> ourNames)
    {
        if (line.StartsWith("상대"))
            return false;
        if (line.StartsWith("가라,") || line.StartsWith("돌아와,") || line.StartsWith("시간 초과로") ||
            ourNames.Any(name => line.StartsWith(name)))
            return true;
        if (line.Contains("상대 "))   // 예: 뾰족한 바위가 상대 X에게 박혔다!
            return false;
        if (ourNames.Any(name => line.Contains(name)))   // 예: 뾰족한 바위가 X에게 박혔다!
            return true;
        return null;
    }

    // neutralColor: 어느 편도 아닌 줄의 색. null이면 칠하지 않는다.
    public static string Paint(string text, bool? mine, bool older = false, string? neutralColor = null) => mine switch
    {
        true => TypeColorRenderer.Colorize(text, older ? OlderOurs : Ours),
        false => TypeColorRenderer.Colorize(text, older ? OlderOpponent : Opponent),
        null => neutralColor == null ? text : TypeColorRenderer.Colorize(text, neutralColor)
    };

    public static List<string> HistoryLines(IReadOnlyList<string> log, IReadOnlyList<bool?> sides, IReadOnlyList<int> turns)
    {
        var lines = new List<string>();
        int shownTurn = -1;
        for (int index = 0; index < log.Count; index++)
        {
            if (turns[index] != shownTurn)
            {
                shownTurn = turns[index];
                lines.Add(shownTurn == 0 ? "── 전투 시작 ──" : $"── {shownTurn}턴 ──");
            }
            lines.Add(Paint(log[index], sides[index]));
        }
        return lines;
    }
}
