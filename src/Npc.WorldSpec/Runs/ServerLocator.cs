using System.Collections.Immutable;
using Npc.WorldSpec.Diagnostics;

namespace Npc.WorldSpec.Runs;

/// <summary>찾은 <c>npc-server</c>. <c>.dll</c> 이면 <c>dotnet</c> 으로 띄운다.</summary>
/// <param name="Path">실행 파일이나 어셈블리의 절대 경로.</param>
public sealed record ServerLocation(string Path)
{
    /// <summary>apphost 가 아니라 어셈블리인가.</summary>
    public bool IsAssembly => Path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// <c>npc-server</c> 실행 파일을 찾는다. 순서는 <c>docs/index.html#manual-design</c> §5 가 정한다:
/// <c>--server</c> → <c>NPC_SERVER</c> → 배포 zip 의 이웃 폴더 → 저장소 빌드 산출물.
///
/// 앞의 둘은 사람이 콕 집은 것이라 없으면 다음으로 넘어가지 않는다 — 넘어가면 다른 실행 파일이
/// 조용히 뜬다.
/// </summary>
public static class ServerLocator
{
    /// <summary>환경변수 이름.</summary>
    public const string EnvironmentVariable = "NPC_SERVER";

    private static readonly Tool s_server = new("npc-server", "host", Path.Combine("src", "Npc.Host"));
    private static readonly Tool s_conformance = new("npc-conformance", "conformance", Path.Combine("tools", "Npc.Conformance"));

    /// <summary>찾는다. 없으면 <c>W601</c> 로 던지고 찾아본 자리를 전부 말한다.</summary>
    public static ServerLocation Find(string? explicitPath) => Find(
        explicitPath,
        Environment.GetEnvironmentVariable(EnvironmentVariable),
        AppContext.BaseDirectory);

    /// <summary>적합성 키트를 찾는다. 서버와 같은 배치에 같이 놓인다.</summary>
    public static ServerLocation FindConformance() => Search(s_conformance, AppContext.BaseDirectory);

    /// <summary>환경을 주입받는 실체.</summary>
    public static ServerLocation Find(string? explicitPath, string? environment, string baseDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(baseDirectory);

        if (!string.IsNullOrEmpty(explicitPath))
        {
            return Pinned(explicitPath, "--server");
        }

        if (!string.IsNullOrEmpty(environment))
        {
            return Pinned(environment, EnvironmentVariable);
        }

        return Search(s_server, baseDirectory);
    }

    private static ServerLocation Search(Tool tool, string baseDirectory)
    {
        var searched = ImmutableArray.CreateBuilder<string>();

        foreach (string candidate in Candidates(tool, baseDirectory))
        {
            if (File.Exists(candidate))
            {
                return new ServerLocation(candidate);
            }

            searched.Add(candidate);
        }

        throw NotFound($"{tool.Name} 를 찾지 못했다.", searched);
    }

    private static ServerLocation Pinned(string path, string source)
    {
        string full = System.IO.Path.GetFullPath(path);

        return File.Exists(full)
            ? new ServerLocation(full)
            : throw NotFound($"{source} 가 가리키는 파일이 없다.", [full]);
    }

    private static WorldSpecException NotFound(string message, IEnumerable<string> searched)
    {
        var bag = new DiagnosticBag();
        bag.Error("W601", string.Empty, $"{message} 찾아본 자리: {string.Join(" · ", searched)}");

        return new WorldSpecException(bag.Items);
    }

    private static IEnumerable<string> Candidates(Tool tool, string baseDirectory)
    {
        string exe = OperatingSystem.IsWindows() ? ".exe" : string.Empty;

        // 배포 zip: bin/cli/npc 옆의 bin/host/npc-server. Studio 도 bin/studio 라 같은 상대 위치다.
        yield return Path.GetFullPath(Path.Combine(baseDirectory, "..", tool.Folder, tool.Name + exe));

        // 저장소: 자기와 같은 구성(Release·Debug)의 산출물을 먼저 본다. 섞으면 낡은 빌드가 뜬다.
        if (FindRepository(baseDirectory) is not { } repository)
        {
            yield break;
        }

        bool debug = baseDirectory.Contains(
            $"{Path.DirectorySeparatorChar}Debug{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase);

        foreach (string configuration in debug ? new[] { "Debug", "Release" } : ["Release", "Debug"])
        {
            string folder = Path.Combine(repository, tool.Project, "bin", configuration);

            string[] frameworks = Directory.Exists(folder)
                ? [.. Directory.GetDirectories(folder, "net*").OrderDescending(StringComparer.Ordinal)]
                : [Path.Combine(folder, "net10.0")];

            foreach (string framework in frameworks)
            {
                yield return Path.Combine(framework, Path.GetFileName(tool.Project) + exe);
                yield return Path.Combine(framework, Path.GetFileName(tool.Project) + ".dll");
            }
        }
    }

    /// <param name="Name">배포 zip 의 실행 파일 이름.</param>
    /// <param name="Folder">배포 zip 의 <c>bin/</c> 아래 폴더.</param>
    /// <param name="Project">저장소의 프로젝트 폴더. 마지막 이름이 어셈블리 이름이다.</param>
    private sealed record Tool(string Name, string Folder, string Project);

    private static string? FindRepository(string start)
    {
        for (var folder = new DirectoryInfo(start); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "NpcServer.sln")))
            {
                return folder.FullName;
            }
        }

        return null;
    }
}
