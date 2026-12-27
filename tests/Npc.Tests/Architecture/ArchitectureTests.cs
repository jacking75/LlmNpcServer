using System.Xml.Linq;

namespace Npc.Tests.Architecture;

/// <summary>
/// AGENTS.md §3 의 프로젝트 의존 규칙을 강제한다.
/// 특히 Npc.Runtime → Npc.Llm 참조는 틱 루프에 LLM 호출이 들어올 길을 여는 것이라 금지다.
/// </summary>
public sealed class ArchitectureTests
{
    /// <summary>AGENTS.md §3 · docs/11 §2 의 의존 그래프. 값이 허용된 참조 집합이다.</summary>
    private static readonly Dictionary<string, string[]> s_allowedReferences = new()
    {
        ["Npc.Contracts"] = [],
        ["Npc.Core"] = ["Npc.Contracts"],
        ["Npc.Wire"] = ["Npc.Contracts"],
        ["Npc.MasterData"] = ["Npc.Core"],
        ["Npc.Planning"] = ["Npc.Core", "Npc.MasterData"],

        // F-03. 정의 설명 생성기. Core·MasterData 만 본다 — 런타임도 LLM 도 모른다.
        ["Npc.Narrative"] = ["Npc.Core", "Npc.MasterData"],
        ["Npc.Runtime"] = ["Npc.Contracts", "Npc.Core", "Npc.MasterData", "Npc.Planning"],
        ["Npc.Llm"] = ["Npc.Core", "Npc.MasterData"],

        // D-03. 기억·관계 저장소. Core 만 본다 — 마스터데이터도 런타임도 모른다.
        ["Npc.Memory"] = ["Npc.Core"],
        ["Npc.Gateway"] = ["Npc.Contracts", "Npc.Wire"],
        ["Npc.Sim"] = ["Npc.Contracts", "Npc.MasterData"],
        ["Npc.Host"] =
        [
            "Npc.Contracts", "Npc.Core", "Npc.MasterData", "Npc.Planning",
            "Npc.Runtime", "Npc.Llm", "Npc.Memory", "Npc.Gateway", "Npc.Sim", "Npc.Hosting",
            "Npc.World", "Npc.World.Storage",
        ],
    };

    /// <summary>
    /// v2 프로젝트의 승인된 의존 그래프 (AGENTS.md §3 · docs/index.html#manual-design §1).
    /// 아직 없는 프로젝트는 건너뛰고, 생기는 순간부터 위 표와 똑같이 강제한다.
    /// 여기 적힌 것을 전부 참조할 의무는 없다 — <b>더 참조하는 것이 금지다.</b>
    /// </summary>
    private static readonly Dictionary<string, string[]> s_v2AllowedReferences = new()
    {
        ["Npc.WorldSpec"] = ["Npc.Core", "Npc.MasterData"],
        ["Npc.Hosting"] =
            ["Npc.Contracts", "Npc.Core", "Npc.MasterData", "Npc.Planning", "Npc.Runtime", "Npc.Gateway"],
        ["Npc.Sdk"] = ["Npc.Contracts", "Npc.Hosting"],
        ["Npc.Sdk.Sidecar"] = ["Npc.Contracts", "Npc.Wire"],
        ["Npc.World"] = ["Npc.Contracts", "Npc.Core", "Npc.MasterData"],
        ["Npc.World.Storage"] = ["Npc.World"],
    };

    /// <summary>v2 프로젝트가 승인된 것보다 더 참조하지 않는다.</summary>
    [Fact]
    public void Architecture_V2ProjectsStayInsideTheApprovedGraph()
    {
        foreach ((string project, string[] allowed) in s_v2AllowedReferences)
        {
            if (File.Exists(CsprojPath(project)))
            {
                Assert.Empty(ProjectReferencesOf(project).Except(allowed));
            }
        }
    }

    [Fact]
    public void Architecture_RuntimeDoesNotReferenceLlm()
    {
        string[] refs = ProjectReferencesOf("Npc.Runtime");

        Assert.DoesNotContain("Npc.Llm", refs);
    }

    /// <summary>
    /// <b>런타임은 기억 저장소도 모른다</b> (D-03). 참조가 생기면 틱 루프 안에서
    /// 저장소를 읽는 길이 열리고, 그 읽기는 <c>await</c> 이거나 <c>lock</c> 이다 — 둘 다 금지다.
    /// </summary>
    [Fact]
    public void Architecture_RuntimeDoesNotReferenceMemory()
    {
        Assert.DoesNotContain("Npc.Memory", ProjectReferencesOf("Npc.Runtime"));
        Assert.DoesNotContain("Npc.Memory", ProjectReferencesOf("Npc.Planning"));
    }

    [Fact]
    public void Architecture_DependencyGraphMatchesSpec()
    {
        foreach ((string project, string[] allowed) in s_allowedReferences)
        {
            string[] actual = ProjectReferencesOf(project);

            Assert.Equal(allowed.Order().ToArray(), actual.Order().ToArray());
        }
    }

    [Fact]
    public void Architecture_ContractsAndCoreHaveNoNuGetDependency()
    {
        foreach (string project in new[] { "Npc.Contracts", "Npc.Core" })
        {
            XDocument doc = XDocument.Load(CsprojPath(project));
            string[] packages = doc.Descendants("PackageReference")
                .Select(e => e.Attribute("Include")?.Value ?? string.Empty)
                .ToArray();

            Assert.Empty(packages);
        }
    }

    private static string CsprojPath(string project) =>
        TestPaths.At("src", project, project + ".csproj");

    private static string[] ProjectReferencesOf(string project)
    {
        XDocument doc = XDocument.Load(CsprojPath(project));

        return doc.Descendants("ProjectReference")
            .Select(e => Path.GetFileNameWithoutExtension(
                (e.Attribute("Include")?.Value ?? string.Empty).Replace('\\', '/')))
            .ToArray();
    }
}
