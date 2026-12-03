using System;
using System.Text;
using System.Net;
using System.Net.Sockets;
using System.Collections.Concurrent;
using Pokemon.Protocol;

class Program
{
    private static readonly ConcurrentDictionary<Guid, ClientSession> Clients = new();

    /*
    서버는 비동기 방식으로 클라이언트의 접속과 통신을 처리합니다. 
    완료되지 않은 작업을 await하면 해당 함수가 잠시 멈추고 호출한 쪽으로 돌아옵니다.
    */
    // 내부에서 async task 타입 함수를 호출하므로 main 함수의 반환 타입을 변경
    static async Task Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;

        // db 조회 및 게임 데이터 목록 생성
        string databasePath = Path.Combine(AppContext.BaseDirectory, "resources", "db", "Pokemon.db");
        GameData data = GameData.Load(databasePath);
        // 사용: Server.exe [포트] [--seed 정수] [--action-seconds 초] [--ai-team JSON파일] [--exact-log]. 네 옵션은 테스트용이다.
        // 시드가 있으면 방마다 무작위가 고정되고, --action-seconds는 턴마다 행동 선택 제한시간을 바꾼다.
        // --ai-team은 2:2 AI의 포켓몬 6마리를 PokemonSelection 배열로 고정한다(기술은 배우는지 확인하지 않음).
        // --exact-log는 기록의 데미지를 보는 편과 관계없이 실제 양으로 적는다(1:1에서 상대 포켓몬 데미지도 %가 아닌 숫자).
        string? TextOption(string name)
        {
            int index = Array.IndexOf(args, name);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }
        int? Option(string name) => TextOption(name) is string text ? int.Parse(text) : null;
        PokemonSelection[]? aiTeam = TextOption("--ai-team") is string aiTeamPath
            ? System.Text.Json.JsonSerializer.Deserialize<PokemonSelection[]>(File.ReadAllText(aiTeamPath)) : null;
        var rooms = new RoomManager(data, Option("--seed"), Option("--action-seconds") ?? RoomManager.ActionTimeLimitSeconds,
            aiTeam, exactLog: args.Contains("--exact-log"));
        _ = rooms.RunTimersAsync();     // 선택 제한시간 확인
        Console.WriteLine(
            $"Loaded {data.PokemonById.Count} Pokemon, {data.TypesById.Count} types, " +
            $"{data.EffectivenessByType.Count} type matchups, and {data.MovesById.Count} moves, " +
            $"{data.LearnableMovesByPokemonId.Values.Sum(ids => ids.Count)} learnset entries from {databasePath}");
        Console.WriteLine($"포켓몬 목록 메시지: JSON {rooms.CatalogJsonBytes:N0}B → Brotli 압축·Base64 {rooms.CatalogMessageBytes:N0}B");
        
        // TCP 소켓 생성
        // macOS는 AirPlay 수신기가 5000번 포트를 사용하므로 5050을 기본값으로 한다.
        int port = args.Length == 0 ? 5050 : int.Parse(args[0]);
        IPEndPoint localEndPoint = new IPEndPoint(IPAddress.Any, port);

        using Socket server = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);

        server.Bind(localEndPoint);
        server.Listen(20);  // 최대 20개의 클라이언트 요청 대기

        Console.WriteLine($"클라이언트 접속 대기 중... 포트: {port}");

        while (true)
        {
            
            Socket client = await server.AcceptAsync();
            var session = new ClientSession(client, rooms);
            Clients.TryAdd(session.Id, session);
            Console.WriteLine($"{client.RemoteEndPoint}: 접속 / 현재 {Clients.Count}명");

            // 클라이언트의 수신을 기다리는 동안 다음 접속을 받는다.
            _ = HandleClientAsync(session);
        }
    }

    private static async Task HandleClientAsync(ClientSession session)
    {
        try
        {
            await session.RunAsync();
        }
        finally
        {
            Clients.TryRemove(session.Id, out _);
            Console.WriteLine($"{session.Address}: 접속 종료 / 현재 {Clients.Count}명");
        }
    }
}
