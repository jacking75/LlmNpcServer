using System.Reflection;

namespace Npc.WorldSpec;

/// <summary>
/// 내장 preset. 원천은 <c>samples/worlds/&lt;이름&gt;/world.json</c> 이고 어셈블리에 담겨 있다 —
/// 저장소도 SDK 도 없는 자리에서 <c>npc world init</c> 이 되게 한다.
/// </summary>
public static class WorldPresets
{
    /// <summary>기본 preset.</summary>
    public const string Default = "village";

    /// <summary>경제를 켠 작은 마을. 밀밭을 끊으면 제빵사의 하루가 달라지는 시나리오가 같이 있다.</summary>
    public const string Economy = "village-economy";

    private const string Prefix = "Npc.WorldSpec.presets.";

    /// <summary>고를 수 있는 이름.</summary>
    public static IReadOnlyList<string> Names { get; } = [Default, Economy];

    /// <summary>그 preset 의 <c>world.json</c>. 모르는 이름이면 null.</summary>
    public static string? Read(string name) =>
        Names.Contains(name, StringComparer.Ordinal) ? Resource($"{Prefix}{name}.{WorldFolder.SpecFile}") : null;

    /// <summary>그 preset 이 같이 갖고 있는 시나리오. 파일 이름과 내용이다. 없으면 비어 있다.</summary>
    public static IEnumerable<(string Name, string Text)> ScenariosOf(string name)
    {
        string prefix = $"{Prefix}{name}.{WorldFolder.Scenarios}.";

        return Assembly.GetExecutingAssembly().GetManifestResourceNames()
            .Where(n => n.StartsWith(prefix, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(n => (n[prefix.Length..], Resource(n)));
    }

    private static string Resource(string name)
    {
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"내장 preset 이 없다: {name}");
        using var reader = new StreamReader(stream);

        // 체크아웃 설정에 따라 줄 끝이 달라진다. 어디서 만들어도 같은 글자가 나오게 맞춘다.
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }
}
