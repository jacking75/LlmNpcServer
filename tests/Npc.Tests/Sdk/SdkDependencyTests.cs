using System.Text.Json;

namespace Npc.Tests.Sdk;

/// <summary>
/// SDK 를 참조한 게임에 무엇이 따라오는가 (V2-202). LLM · 웹 · DB 는 따라오지 않는다.
///
/// csproj 가 아니라 복원 결과를 본다 — 두 단계 아래에서 끌려온 패키지는 csproj 에 안 보인다.
/// </summary>
public sealed class SdkDependencyTests
{
    [Fact]
    public void Sdk_BringsNoLlmWebOrDatabase()
    {
        using JsonDocument assets = JsonDocument.Parse(
            File.ReadAllText(TestPaths.At("src", "Npc.Sdk", "obj", "project.assets.json")));

        string[] libraries =
        [
            .. assets.RootElement.GetProperty("libraries").EnumerateObject()
                .Select(l => l.Name.Split('/')[0])
                .Order(StringComparer.Ordinal),
        ];

        // 늘리려면 여기에 적고 이유를 남긴다. 게임이 그 패키지를 함께 배포하게 되기 때문이다.
        string[] allowedPackages =
        [
            "MemoryPack",                                                // Npc.Wire — 루프백 링크가 TCP 와 큐를 나눠 쓴다
            "MemoryPack.Core",
            "MemoryPack.Generator",
            "Microsoft.Extensions.DependencyInjection.Abstractions",
            "Microsoft.Extensions.Logging.Abstractions",                 // Npc.Runtime 의 소스 생성 로거
        ];

        Assert.Empty(libraries.Where(l => !l.StartsWith("Npc.", StringComparison.Ordinal)).Except(allowedPackages));
        Assert.Empty(libraries.Intersect(["Npc.Llm", "Npc.Memory", "Npc.Host", "Npc.WorldSpec", "Npc.Sim"]));

        // 공유 프레임워크로 들어오는 길. ASP.NET 은 패키지 목록에 안 나온다. 직접 참조와 아래 프로젝트의 참조를 다 본다.
        IEnumerable<string> frameworks =
        [
            .. assets.RootElement.GetProperty("project").GetProperty("frameworks").EnumerateObject()
                .SelectMany(f => f.Value.GetProperty("frameworkReferences").EnumerateObject())
                .Select(r => r.Name),
            .. assets.RootElement.GetProperty("targets").EnumerateObject()
                .SelectMany(t => t.Value.EnumerateObject())
                .Where(l => l.Value.TryGetProperty("frameworkReferences", out _))
                .SelectMany(l => l.Value.GetProperty("frameworkReferences").EnumerateArray())
                .Select(r => r.GetString()!),
        ];

        Assert.Equal(["Microsoft.NETCore.App"], frameworks.Distinct());
    }
}
