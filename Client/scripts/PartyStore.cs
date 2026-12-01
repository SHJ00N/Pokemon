using System.Text.Json;
using Pokemon.Protocol;

namespace Client;

// 파티 저장. 닉네임마다 파티 3칸(1~3)과 마지막으로 낸 팀(최근)을 이 컴퓨터의 사용자 설정 폴더에 JSON으로 저장한다.
// 서버 DB는 읽기 전용이라 클라이언트가 저장한다. 서버는 불러온 팀도 다른 팀과 똑같이 검증한다.
//   macOS·Linux: ~/.config/PosixPokemon/parties.json, Windows: %APPDATA%\PosixPokemon\parties.json
//   POSIX_PARTY_FILE 환경 변수로 다른 파일을 쓸 수 있다(테스트용).
static class PartyStore
{
    public const string RecentSlot = "최근";
    public static readonly string[] Slots = ["1", "2", "3", RecentSlot];

    // 닉네임이 받아들여지면(NAME_ACCEPTED) 정한다. 파티는 닉네임별로 따로 저장된다.
    public static string? Nickname { get; set; }

    private static string FilePath => Environment.GetEnvironmentVariable("POSIX_PARTY_FILE") is { Length: > 0 } path ? path
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.Create),
            "PosixPokemon", "parties.json");

    // 닉네임 → 칸 → 팀
    private static Dictionary<string, Dictionary<string, PokemonSelection[]>> ReadAll()
    {
        try
        {
            return File.Exists(FilePath)
                ? JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, PokemonSelection[]>>>(File.ReadAllText(FilePath)) ?? new()
                : new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();   // 파일이 깨졌거나 읽을 수 없으면 저장된 파티가 없는 것으로 본다.
        }
    }

    public static Dictionary<string, PokemonSelection[]> Load() =>
        Nickname != null && ReadAll().TryGetValue(Nickname, out var parties) ? parties : new();

    // 저장에 실패하면 이유를 돌려준다.
    public static string? Save(string slot, IReadOnlyList<PokemonSelection> team)
    {
        if (Nickname == null) return "닉네임을 알 수 없어 저장하지 못했습니다.";
        try
        {
            var all = ReadAll();
            if (!all.TryGetValue(Nickname, out var parties))
                all[Nickname] = parties = new();
            parties[slot] = team.ToArray();
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = true }));
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"파티를 저장하지 못했습니다: {ex.Message}";
        }
    }
}
