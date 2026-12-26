using System.Text.Json;
using Npc.Core;

namespace Npc.MasterData;

/// <summary>콘텐츠 작성자가 바꿀 수 없는 엔진 코어 어휘와, 세계의 플래그 표가 그 어휘를 지키는지의 검사.</summary>
public static class CoreVocabulary
{
    /// <summary>
    /// 엔진이 이름으로 읽는 코어 플래그. <see cref="WorldFlags"/> 의 멤버가 곧 이것이다 —
    /// 엔진 코드가 여기 없는 이름을 쓰면 컴파일되지 않는다.
    /// </summary>
    public static readonly string[] Flags =
        [.. Enum.GetNames<WorldFlags>().Where(name => name != nameof(WorldFlags.None)).Order(StringComparer.Ordinal)];

    /// <summary>플랜 바인더가 직접 해석하는 POI 역할.</summary>
    public static readonly string[] PoiRoles =
    [
        "$home", "$workplace", "$market", "$tavern", "$temple", "$gate",
        "$nearest_field", "$nearest_safe", "$nearest_shelter", "$patrol_route",
    ];

    /// <summary>버킷 축. 값의 순서를 바꾸면 기존 플랜 키가 달라진다.</summary>
    public static readonly string[] TimeOfDay = ["Dawn", "Morning", "Noon", "Afternoon", "Evening", "Night"];
    public static readonly string[] RegionStates = ["Peace", "Alert", "War", "Disaster"];
    public static readonly string[] Climates = ["Fair", "Cold", "Storm"];

    /// <summary>시뮬레이션·소요 예측이 이름으로 조회하는 액션.</summary>
    public static readonly string[] Actions = ["MoveTo", "Gather"];

    /// <summary>
    /// 이 폴더의 플래그 표를 읽는다 (V2-114). 다른 파일이 전부 이 이름을 가리키므로 가장 먼저 부른다.
    ///
    /// <para>
    /// <b>코어 플래그의 이름과 bit 는 빌드와 같아야 한다.</b> 나머지는 세계가 정한다.
    /// 코어가 빠졌거나 옮겨졌거나, 세계가 정의한 플래그가 코어의 bit 를 가져가면 기동 실패다 —
    /// 그대로 돌면 엔진이 <c>AtHome</c> 이라고 읽은 bit 가 그 세계에서는 다른 뜻이 된다.
    /// </para>
    /// </summary>
    /// <param name="directory">masterdata 폴더.</param>
    public static WorldFlagTable LoadWorldFlags(string directory)
    {
        string path = Path.Combine(directory, "world_flags.json");

        if (!File.Exists(path))
        {
            throw new FileNotFoundException("world_flags.json 이 없다.", path);
        }

        return ParseWorldFlags(File.ReadAllText(path));
    }

    /// <summary>JSON 문자열에서 읽는다. 검사는 <see cref="LoadWorldFlags"/> 와 같다.</summary>
    public static WorldFlagTable ParseWorldFlags(string json)
    {
        (string Id, int Bit)[] flags;

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);

            flags =
            [
                .. document.RootElement.GetProperty("flags").EnumerateArray()
                    .Select(flag => (flag.GetProperty("id").GetString() ?? string.Empty, flag.GetProperty("bit").GetInt32())),
            ];
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException($"world_flags.json 을 읽지 못했다: {e.Message}", e);
        }

        if (CoreMismatch(flags) is { } error)
        {
            throw new InvalidDataException(error);
        }

        // 이름·bit 의 중복과 범위는 표가 본다.
        return new WorldFlagTable(flags);
    }

    /// <summary>코어 플래그가 빌드와 어긋난 곳. 없으면 null.</summary>
    private static string? CoreMismatch((string Id, int Bit)[] flags)
    {
        var problems = new List<string>();

        foreach (string core in Flags)
        {
            int built = WorldFlagTable.BitOf(Enum.Parse<WorldFlags>(core));

            foreach ((string id, int bit) in flags)
            {
                if (id == core && bit != built)
                {
                    problems.Add($"{core} 의 bit 가 {bit} 인데 빌드는 {built} 이다");
                }
                else if (id != core && bit == built)
                {
                    problems.Add($"{id} 가 코어 플래그 {core} 의 bit {built} 을 쓴다");
                }
            }

            if (!flags.Any(flag => flag.Id == core))
            {
                problems.Add($"{core} (bit {built}) 이 없다");
            }
        }

        return problems.Count == 0
            ? null
            : "world_flags.json 의 코어 플래그가 엔진과 다르다: " + string.Join(" · ", problems) + ". "
                + "코어 플래그의 이름과 bit 는 엔진에 고정돼 있다 (`npc explain core`). "
                + "세계가 정의하는 플래그는 다른 이름과 비어 있는 bit 를 쓴다.";
    }

    /// <summary>도입자에게 보여 줄 설명. 모든 이름은 엔진 코드가 직접 해석한다.</summary>
    public static string Explain() =>
        "# 엔진 코어 어휘\n\n"
        + "월드 플래그: " + string.Join(", ", Flags) + "\n"
        + "이 플래그들은 인지·검증·계획 코드가 이름으로 읽는다. 이름과 bit 가 빌드에 고정돼 있어 "
        + "모든 세계의 world_flags.json 이 그대로 가져야 한다.\n"
        + $"나머지 bit({WorldFlagTable.MaxFlags - Flags.Length}개)는 세계가 정의한다. 엔진을 다시 빌드하지 않는다. "
        + "세계가 정의한 플래그는 아이템이나 장소의 grants 로만 선다.\n\n"
        + "POI 역할: " + string.Join(", ", PoiRoles) + "\n"
        + "플랜의 심볼을 NPC마다 실제 POI로 바인딩한다.\n\n"
        + "버킷 시간대: " + string.Join(", ", TimeOfDay) + "\n"
        + "버킷 지역 상태: " + string.Join(", ", RegionStates) + "\n"
        + "버킷 기후: " + string.Join(", ", Climates) + "\n"
        + "세 축의 값과 순서는 플랜 캐시 키다.\n\n"
        + "코어 액션: " + string.Join(", ", Actions) + "\n"
        + "MoveTo는 이동 소요 예측, Gather는 기본 작업 소요 예측에서 이름으로 찾는다.\n";
}
