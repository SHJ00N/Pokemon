namespace Client;

// 전투 화면 배치. 본가처럼 대각선으로 엇갈리게 놓는다.
//   상대: 그림은 오른쪽 위, 정보 상자는 왼쪽 위
//   나:   그림은 왼쪽 아래, 정보 상자는 오른쪽 아래
//   맨 아래: 기록 창(왼쪽)과 명령 창(오른쪽), 그 아래 안내 줄과 입력 줄. 마지막 줄은 비워 둔다.
//   (입력 줄이 마지막 줄이면 Enter를 칠 때 터미널이 화면 전체를 한 줄 올려 그림과 상자가 밀린다.)
// 그림과 정보 상자가 같은 줄을 나눠 쓰므로, 그림·연출 출력(BattleSpriteBuffer)은 정보 상자 자리(Masks)를 건드리지 않는다.
// 맨 윗줄(0)은 날씨·필드 효과 줄이다.
internal readonly record struct BattleLayout(int Width, int Height, int BottomY, int OpponentBoxY, int PlayerBoxY)
{
    public const int BoxWidth = BattlePanelRenderer.Width;
    public const int BoxHeight = 5;      // 위아래 테두리 + 이름 줄 + HP 줄 + 능력치 변화 줄
    public const int InfoHeight = BoxHeight + 1;   // 정보 상자 + 바로 아래 그 편에 걸린 효과 줄
    public const int WindowHeight = 5;   // 기록 창·명령 창: 위아래 테두리 + 3줄
    public const int BottomRows = WindowHeight + 3;   // 창 + 안내 줄 + 입력 줄 + 빈 마지막 줄
    public const int SpriteLeft = 2;

    public int OpponentBoxX => 2;
    public int PlayerBoxX => Math.Max(2, Width - BoxWidth - 2);
    // 정보 상자와 그 아래 효과 줄 자리. 그림과 연출은 이 칸을 덮지 않는다.
    // 효과 줄은 상대 쪽은 상대 상자와 내 그림 사이의 빈 줄, 내 쪽은 기록 창 바로 위 줄이라 그림과 겹치지 않는다.
    public (int X, int Y, int Width, int Height)[] Masks =>
        [(OpponentBoxX, OpponentBoxY, BoxWidth, InfoHeight), (PlayerBoxX, PlayerBoxY, BoxWidth, InfoHeight)];

    // 그림 크기. 둘 다 크면 같은 높이에 서 보여 대각선 느낌이 사라지므로, 아래 창 위 영역의 약 60%까지만 쓴다.
    // 상대는 맨 위에 붙여 세우고(발밑이 SpriteCap+1 줄), 나는 기록 창 바로 위에 발밑을 맞춘다.
    public int SpriteColumns => Math.Max(1, Width / 2 - 4);
    public int SpriteCap => Math.Max(6, (int)(BottomY * 0.62));
    public int OpponentMaxRows => Math.Max(1, Math.Min(OpponentFeetY - 1, SpriteCap));
    public int PlayerMaxRows => Math.Max(1, Math.Min(PlayerFeetY - (OpponentBoxY + BoxHeight + 1), SpriteCap));
    // 발밑 줄(그림의 마지막 줄 바로 아래). 소환할 때 몬스터볼이 여기에 떨어진다.
    public int OpponentFeetY => Math.Min(PlayerBoxY - 1, 1 + SpriteCap);
    public int PlayerFeetY => BottomY - 1;
    // 연출을 그리는 세로 범위 [EffectTop, EffectBottom)
    public int EffectTop => 1;
    public int EffectBottom => BottomY - 1;

    // 기록 창과 명령 창의 가로 배치
    public int CommandWidth => Math.Clamp((Width - 6) / 2, 40, 72);
    public int CommandX => Math.Max(2, Width - CommandWidth - 2);
    public int LogX => 2;
    public int LogWidth => Math.Max(10, CommandX - 1 - LogX);
    public int NoticeY => Math.Min(BottomY + WindowHeight, PromptY - 1);
    public int PromptY => Math.Max(0, Height - 2);

    // 두 정보 상자와 양쪽 그림이 겹치지 않는 최소 크기
    public const int MinWidth = BoxWidth * 2 + 8, MinHeight = 26;

    public static BattleLayout For(int width, int height)
    {
        int bottomY = Math.Max(BoxHeight * 2 + 4, height - BottomRows);
        return new(width, height, bottomY, 1, bottomY - BoxHeight - 1);
    }

    public (int X, int Y) PlayerSprite(string[] sprite) => (SpriteLeft, PlayerFeetY - sprite.Length);

    // 상대 그림은 오른쪽 끝에 붙이되, 정보 상자 폭보다 좁으면 정보 상자와 같은 왼쪽 경계에 맞춘다.
    public (int X, int Y) OpponentSprite(string[] sprite) =>
        (Width - Math.Max(BoxWidth, PokemonRenderer.GetHorizontalBounds(sprite).MaxX + 1) - 2, OpponentFeetY - sprite.Length);
}
