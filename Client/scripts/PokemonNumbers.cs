using Pokemon.Protocol;

namespace Client;

// 팀 선택 화면에 보이는 포켓몬 번호. 기본 폼은 전국도감 번호(720), 다른 폼은 도감 번호 뒤에 순서를 붙인다(720-1).
// 서버의 폼 번호(10086 등)는 외우기 어려우므로 화면에는 이 번호를 쓰고, 입력은 두 가지 모두 받는다.
// 포켓몬 목록을 받은 뒤에는 바뀌지 않으므로 출력 스레드에서 읽어도 안전하다.
sealed class PokemonNumbers
{
    private readonly Dictionary<int, string> labels = new();
    private readonly Dictionary<string, PokemonCatalogEntry> byLabel = new(StringComparer.Ordinal);

    public PokemonNumbers(IEnumerable<PokemonCatalogEntry> pokemon)
    {
        foreach (var species in pokemon.GroupBy(entry => entry.SpeciesId))
        {
            // 기본 폼(폼 번호 = 도감 번호)을 먼저, 나머지 폼은 폼 번호 순서로 1, 2, 3…을 붙인다.
            int order = 0;
            foreach (PokemonCatalogEntry entry in species
                .OrderBy(entry => entry.PokemonId == entry.SpeciesId ? 0 : 1).ThenBy(entry => entry.PokemonId))
            {
                string label = entry.PokemonId == entry.SpeciesId ? $"{entry.SpeciesId}" : $"{entry.SpeciesId}-{++order}";
                labels[entry.PokemonId] = label;
                byLabel[label] = entry;
            }
        }
    }

    public string Label(PokemonCatalogEntry entry) => labels.GetValueOrDefault(entry.PokemonId, entry.PokemonId.ToString());

    // "25", "720-1" 같은 화면 번호로 찾는다. 없으면 null
    public PokemonCatalogEntry? Find(string label) => byLabel.GetValueOrDefault(label);
}
