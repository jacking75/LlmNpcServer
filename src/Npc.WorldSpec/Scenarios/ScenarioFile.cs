using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Npc.MasterData;
using Npc.MasterData.Scenarios;
using Npc.WorldSpec.Diagnostics;

namespace Npc.WorldSpec.Scenarios;

/// <summary>찾아서 읽은 시나리오 하나.</summary>
/// <param name="Id">이름. 파일 이름에서 확장자를 뺀 것이다.</param>
/// <param name="Text">내용. 줄 끝은 <c>\n</c> 로 맞춘다.</param>
/// <param name="Script">읽은 결과.</param>
public sealed record ScenarioFile(string Id, string Text, ScenarioScript Script)
{
    private const string PresetPrefix = "Npc.WorldSpec.scenarios.";

    /// <summary>내장 시나리오의 이름. 세계를 가리지 않게 장소 종류로만 적혀 있다.</summary>
    public static IReadOnlyList<string> Presets { get; } =
        [.. Assembly.GetExecutingAssembly().GetManifestResourceNames()
            .Where(n => n.StartsWith(PresetPrefix, StringComparison.Ordinal))
            .Select(n => n[PresetPrefix.Length..^".jsonl".Length])
            .Order(StringComparer.Ordinal)];

    /// <summary>내용의 SHA-256.</summary>
    public string Sha256 => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Text)));

    /// <summary>
    /// 찾아서 읽는다. 파일 경로 → 세계 폴더의 <c>scenarios/&lt;id&gt;.jsonl</c> → 내장 시나리오 순이다.
    /// </summary>
    /// <param name="idOrPath">이름이나 경로.</param>
    /// <param name="worldFolder">세계 폴더.</param>
    /// <param name="data">장소·존 이름을 푸는 데 쓴다.</param>
    /// <exception cref="WorldSpecException">없거나 형식이 틀렸다. 틀린 줄을 전부 담는다.</exception>
    public static ScenarioFile Load(string idOrPath, string worldFolder, MasterDataSet data)
    {
        ArgumentException.ThrowIfNullOrEmpty(idOrPath);

        string inWorld = Path.Combine(worldFolder, WorldFolder.Scenarios, idOrPath + ".jsonl");
        string? path = File.Exists(idOrPath) ? idOrPath : File.Exists(inWorld) ? inWorld : null;
        string? text = path is null ? ReadPreset(idOrPath) : File.ReadAllText(path);
        var bag = new DiagnosticBag();

        if (text is null)
        {
            bag.Error(
                "W657", string.Empty,
                $"시나리오 '{idOrPath}' 가 없다. 찾아본 자리: {inWorld} · 내장({string.Join(", ", Presets)})");
            throw new WorldSpecException(bag.Items);
        }

        return Parse(path is null ? idOrPath : Path.GetFileNameWithoutExtension(path), text, data);
    }

    /// <summary>글자에서 읽는다.</summary>
    public static ScenarioFile Parse(string id, string text, MasterDataSet data)
    {
        ArgumentNullException.ThrowIfNull(text);

        text = text.ReplaceLineEndings("\n");

        var problems = new List<ScenarioProblem>();
        ScenarioScript script = ScenarioScript.Read(text.Split('\n'), data, problems);
        var bag = new DiagnosticBag();

        foreach (ScenarioProblem problem in problems)
        {
            bag.Error("W150", string.Empty, $"시나리오 {id} 의 {problem.Line}번째 줄: {problem.Message}");
        }

        bag.ThrowIfErrors();

        return new ScenarioFile(id, text, script);
    }

    private static string? ReadPreset(string id)
    {
        using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"{PresetPrefix}{id}.jsonl");

        if (stream is null)
        {
            return null;
        }

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
