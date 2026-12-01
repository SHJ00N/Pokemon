namespace Client;

abstract class ClientState
{
    public virtual string? BgmPath => null;
    public virtual string? BgmOverridePath => null;
    protected abstract string Menu { get; }

    // 안내 문구의 종류. 서버가 거절한 요청(ERROR)은 빨강, 준비·선택 완료처럼 잘 된 일은 초록으로 표시한다.
    protected enum NoticeTone { Info, Success, Error }
    private const string SuccessColor = "#4CD964", ErrorColor = "#FF5A5A";

    // 안내를 새로 쓰면 종류는 일반(Info)으로 돌아간다. 색을 바꾸려면 SetServerMessage로 종류를 함께 정한다.
    private string? notification;
    protected string? Notification
    {
        get => notification;
        set { notification = value; NotificationTone = NoticeTone.Info; }
    }
    protected NoticeTone NotificationTone { get; private set; }

    // 화면에 그릴 안내. 종류에 맞는 색을 입힌다.
    protected string? ColoredNotification => Notification is not string text ? null : NotificationTone switch
    {
        NoticeTone.Success => TypeColorRenderer.Colorize(text, SuccessColor),
        NoticeTone.Error => TypeColorRenderer.Colorize(text, ErrorColor),
        _ => text
    };

    // 전투 화면이 겹치지 않는 창 크기. 양쪽 정보 상자와 능력치 변화가 나란히 들어가고 포켓몬 그림이 14줄 이상인 크기다.
    public const int RecommendedWidth = 130, RecommendedHeight = 40;

    // 창이 권장 크기보다 작으면 게임을 시작하기 전에 미리 알려 준다. 충분히 크면 빈 문자열
    protected static string WindowSizeAdvice()
    {
        int width = Console.WindowWidth, height = Console.WindowHeight;
        return width >= RecommendedWidth && height >= RecommendedHeight ? ""
            : $"\n창 크기 {width}×{height}: 전투 화면은 {RecommendedWidth}×{RecommendedHeight} 이상을 권장합니다. 창을 늘려 주세요.";
    }

    public abstract Task<bool> HandleCommand(
        string input, StreamWriter writer, CancellationToken cancellationToken);

    // 연출 상태는 이벤트 루프에서 갱신하고, 출력에는 그 시점의 복사본을 전달한다.
    public virtual void OnFrame() { }

    public virtual ClientState HandleServerMessage(string message)
    {
        if (message.StartsWith("ERROR "))
            SetServerMessage(message[6..], NoticeTone.Error);
        else
            SetServerMessage(message);
        return this;
    }

    protected void SetServerMessage(string message, NoticeTone tone = NoticeTone.Info)
    {
        Notification = message;
        NotificationTone = tone;
    }

    protected ClientState ChangeState(ClientState nextState)
    {
        nextState.notification = notification;
        nextState.NotificationTone = NotificationTone;
        return nextState;
    }

    // 제한시간이 있는 화면은 남은 시간 표시만 고쳐 쓴다. (TimerTick 이벤트마다 호출)
    public virtual void UpdateTimer() { }

    public virtual void ShowMenu()
    {
        ConsoleRenderThreads.Flush();
        Console.Clear();
        Console.WriteLine(Menu);
        if (ColoredNotification is string text)
            Console.WriteLine($"\n{text}");
    }

}
