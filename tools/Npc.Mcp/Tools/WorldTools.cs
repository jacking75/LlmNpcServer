using System.ComponentModel;
using System.Globalization;
using ModelContextProtocol.Server;
using Npc.WorldSpec;

namespace Npc.Mcp.Tools;

/// <summary>
/// 세계 선언(<c>world.json</c>) 툴. <b>전부 <c>npc world … --json</c> 과 같은 함수를 부르고 같은 봉투를 낸다.</b>
///
/// 선언·생성물·운영 상태를 고치지 않는 것만 여기 둔다. <c>preview</c> 와 <c>test</c> 는 격리된 서버를 띄우고
/// 회차 기록을 세계 폴더의 <c>reports/</c> 에 남긴다. 만드는 것은 쓰기 툴의 <c>world_build</c> 다.
/// </summary>
[McpServerToolType]
public sealed class WorldTools
{
    private readonly McpOptions _options;

    /// <summary>DI 가 만든다.</summary>
    /// <param name="options">서버 설정.</param>
    public WorldTools(McpOptions options) => _options = options;

    /// <summary>선언을 끝까지 검사한다.</summary>
    /// <param name="folder">세계 폴더.</param>
    [McpServerTool(Name = "world_validate")]
    [Description(
        "세계 선언(world.json)을 끝까지 검사한다. 문제마다 code·pointer·line·hint 를 낸다. "
        + "아무것도 쓰지 않는다. world.json 을 고친 뒤에는 반드시 이것부터 부른다.")]
    public string Validate([Description("world.json 이 있는 폴더")] string folder) =>
        CliShell.World(_options, "validate", [folder]);

    /// <summary>지금 빌드하면 달라지는 것.</summary>
    /// <param name="folder">세계 폴더.</param>
    [McpServerTool(Name = "world_diff")]
    [Description(
        "지금 빌드하면 무엇이 달라지는가 — NPC 번호, 게임서버와의 연결, 구워 둔 플랜의 무효와 다시 굽는 비용. "
        + "아무것도 쓰지 않는다.")]
    public string Diff([Description("world.json 이 있는 폴더")] string folder) =>
        CliShell.World(_options, "diff", [folder]);

    /// <summary>생성물·플랜·서버의 상태.</summary>
    /// <param name="folder">세계 폴더.</param>
    [McpServerTool(Name = "world_inspect")]
    [Description("세계의 지금 상태 — 생성물이 선언과 맞는가, 플랜이 얼마나 있나, 비용, 돌고 있는 서버.")]
    public string Inspect([Description("world.json 이 있는 폴더")] string folder) =>
        CliShell.World(_options, "inspect", [folder]);

    /// <summary>돌리지 않고 하루를 셈한다.</summary>
    /// <param name="folder">세계 폴더.</param>
    /// <param name="npc">NPC 이름이나 번호.</param>
    /// <param name="bucket">시간대·지역·기후.</param>
    [McpServerTool(Name = "world_forecast")]
    [Description(
        "NPC 하나의 하루를 서버를 띄우지 않고 셈한다 — 시간표, 할 수 있는 행동과 조건, 상황이 바뀔 때의 반응. "
        + "전부 가정(certainty: assumed)이다. assumptions 와 limits 를 빼고 사실처럼 옮기지 않는다. "
        + "실제로 어떻게 되는지는 world_preview 로 돌려 본다.")]
    public string Forecast(
        [Description("world.json 이 있는 폴더")] string folder,
        [Description("NPC 이름이나 번호. 예: blacksmith_02")] string npc,
        [Description("상황 `<시간대>.<지역 상태>.<기후>`. 예: Night.War.Storm. 비우면 평소")] string? bucket = null) =>
        CliShell.World(_options, "forecast", [folder], "--npc", npc, Name(bucket, "--bucket"), bucket);

    /// <summary>격리해서 하루를 돌린다.</summary>
    /// <param name="folder">세계 폴더.</param>
    /// <param name="scenario">시나리오.</param>
    /// <param name="seed">시드.</param>
    /// <param name="name">회차 이름.</param>
    [McpServerTool(Name = "world_preview")]
    [Description(
        "격리된 서버에서 하루를 실제로 돌려 요약한다. LLM 을 부르지 않는다. 원본 세계는 그대로고, "
        + "회차 기록만 세계 폴더의 reports/ 에 남는다. 그 폴더(run.folder)를 world_compare·world_explain 에 준다. "
        + "**견줄 두 회차에는 name 을 다르게 준다** — 같은 이름은 앞 회차를 덮는다.")]
    public string Preview(
        [Description("world.json 이 있는 폴더")] string folder,
        [Description("시나리오 이름. 없으면 평소의 하루")] string? scenario = null,
        [Description("시드. 같은 시드는 같은 하루다")] int? seed = null,
        [Description("회차 이름. 영문·숫자·-·_ 만. 비우면 시나리오 이름이나 preview")] string? name = null)
    {
        if (string.IsNullOrEmpty(name))
        {
            return CliShell.World(
                _options, "preview", [folder],
                Name(scenario, "--scenario"), scenario, Seed(seed), Number(seed));
        }

        // 이름만 받는다. 경로를 받으면 읽기 툴이 아무 데나 쓴다.
        if (!name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            return $"[exit 2]\n회차 이름은 영문·숫자·-·_ 만 쓴다: '{name}'";
        }

        return File.Exists(Path.Combine(folder, WorldFolder.SpecFile))
            ? CliShell.World(
                _options, "preview", [folder],
                Name(scenario, "--scenario"), scenario, Seed(seed), Number(seed),
                "--out", Path.Combine(folder, WorldFolder.Reports, name))
            : $"[exit 2]\nname 은 세계 폴더에서만 쓴다 — {WorldFolder.SpecFile} 이 없다: '{folder}'";
    }

    /// <summary>시나리오를 채점한다.</summary>
    /// <param name="folder">세계 폴더.</param>
    /// <param name="scenario">시나리오들.</param>
    /// <param name="seed">시드.</param>
    [McpServerTool(Name = "world_test")]
    [Description(
        "시나리오를 격리해서 돌리고 기대를 하나씩 채점한다. 못 지킨 기대의 근거까지 낸다. LLM 을 부르지 않는다. "
        + "원본 세계는 그대로고, 회차 기록만 세계 폴더의 reports/ 에 남는다.")]
    public string Test(
        [Description("world.json 이 있는 폴더")] string folder,
        [Description("시나리오 이름. 여럿이면 쉼표로 잇는다. 없으면 전부")] string? scenario = null,
        [Description("시드")] int? seed = null) =>
        CliShell.World(
            _options, "test", [folder],
            Name(scenario, "--scenario"), scenario, Seed(seed), Number(seed));

    /// <summary>두 회차를 견준다.</summary>
    /// <param name="left">기준 회차.</param>
    /// <param name="right">견줄 회차.</param>
    [McpServerTool(Name = "world_compare")]
    [Description(
        "두 회차 기록을 견준다 — 조건이 같았는가, 처음 갈라진 곳과 그 까닭, 몇 명에게 번졌는가. "
        + "조건이 다르면 comparable 이 false 다. 그때의 차이를 고친 것의 효과로 읽지 않는다.")]
    public string Compare(
        [Description("기준 회차 폴더 (world_preview 의 결과)")] string left,
        [Description("견줄 회차 폴더")] string right) =>
        CliShell.World(_options, "compare", [left, right]);

    /// <summary>결정의 까닭.</summary>
    /// <param name="run">회차 폴더나 세계 폴더.</param>
    /// <param name="npc">NPC 이름.</param>
    /// <param name="decision">결정 번호.</param>
    /// <param name="against">견줄 회차.</param>
    [McpServerTool(Name = "world_explain")]
    [Description(
        "그 NPC 가 왜 그렇게 했는지 기록으로 설명한다. decision 을 비우면 할 일을 정한 마지막 결정을 설명하고 결정 목록을 같이 낸다. "
        + "certainty 가 confirmed 가 아닌 것은 기록에 없는 가정이다 — 사실처럼 옮기지 않는다.")]
    public string Explain(
        [Description("회차 폴더, 또는 세계 폴더(가장 최근 회차)")] string run,
        [Description("NPC 이름. 예: blacksmith_02")] string npc,
        [Description("결정 번호. 비우면 할 일을 정한 마지막 결정")] string? decision = null,
        [Description("견줄 회차 폴더. 주면 어디서 달라졌는지도 말한다")] string? against = null) =>
        CliShell.World(
            _options, "explain", [run], "--npc", npc,
            Name(decision, "--decision"), decision, Name(against, "--against"), against);

    /// <summary>값이 있을 때만 옵션 이름을 낸다.</summary>
    private static string? Name(string? value, string option) => string.IsNullOrEmpty(value) ? null : option;

    private static string? Seed(int? seed) => seed is null ? null : "--seed";

    private static string? Number(int? value) => value?.ToString(CultureInfo.InvariantCulture);
}
