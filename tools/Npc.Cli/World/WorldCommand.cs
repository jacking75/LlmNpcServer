using System.Collections.Immutable;
using System.Text;
using Npc.WorldSpec.Diagnostics;

namespace Npc.Cli.World;

/// <summary><c>npc world</c> 의 하위 명령 하나.</summary>
/// <param name="Name">명령 이름. <c>--json</c> 봉투의 <c>npc.world.&lt;이름&gt;/1</c> 이 된다.</param>
/// <param name="Syntax">이름 뒤에 오는 인자 표기.</param>
/// <param name="Summary">한 줄 설명.</param>
/// <param name="Run">실체. 종료 코드를 준다.</param>
/// <param name="MinArguments">위치 인자의 최소 개수. 모자라면 인자 오류(2)다.</param>
/// <param name="Options">값을 받는 옵션.</param>
/// <param name="Flags">값이 없는 옵션.</param>
/// <param name="AllowPassThrough"><c>--</c> 뒤를 서버에 넘기는 명령인가.</param>
public sealed record WorldVerb(
    string Name,
    string Syntax,
    string Summary,
    Func<WorldContext, int> Run,
    int MinArguments = 1,
    ImmutableArray<string> Options = default,
    ImmutableArray<string> Flags = default,
    bool AllowPassThrough = false);

/// <summary>
/// <c>npc world</c> — 세계 선언(<c>world.json</c>)을 다루는 명령 묶음.
///
/// <b>명령을 더하는 자리는 <see cref="Verbs"/> 한 줄이다.</b> 인자 해석·봉투·종료 코드는 여기서
/// 하고, 판정은 <c>Npc.WorldSpec</c> 이 한다.
/// </summary>
public static class WorldCommand
{
    /// <summary>하위 명령 표. 사용법도 이 순서로 나온다.</summary>
    public static ImmutableArray<WorldVerb> Verbs { get; } =
    [
        new("init", "<폴더> [--preset village|village-economy] [--id <이름>]", "새 세계 폴더를 만든다", InitVerb.Run, Options: ["--preset", "--id"]),
        new("demo", "[<폴더>] [--preset village|village-economy] [--no-llm] [--port N] [--days N] [--no-dashboard]",
            $"준비된 마을을 만들고 띄워 지도를 보여 준다. 폴더를 안 주면 ./{DemoVerb.DefaultFolder}. `npc demo` 와 같다", DemoVerb.Run,
            MinArguments: 0, Options: ["--preset", .. RunVerb.Options], Flags: RunVerb.Flags, AllowPassThrough: true),
        new("validate", "<폴더>", "선언을 끝까지 검사한다. 아무것도 쓰지 않는다", BuildVerbs.Validate),
        new("build", "<폴더>", "생성물과 잠금을 만든다. 실패하면 앞선 것을 그대로 둔다", BuildVerbs.Build),
        new("run", "<폴더> [--days N] [--port N] [--no-dashboard] [--max-speed] [--tier t1|t2|all] [--report <폴더>] [-- 서버 옵션]",
            "만들고 서버를 띄워 지도를 보여 준다. LLM 은 --tier 를, 회차 기록은 --report 를 줄 때만이다", RunVerb.Run,
            Options: RunVerb.Options, Flags: RunVerb.Flags, AllowPassThrough: true),
        new("inspect", "<폴더>", "생성물·플랜·비용과 돌고 있는 서버의 상태", InspectVerb.Run),
        new("diff", "<폴더>", "지금 빌드하면 무엇이 달라지고 무엇이 무효가 되는가", DiffVerb.Run),
        new("forecast", "<폴더> --npc <이름|번호> [--horizon 1d] [--bucket <시간대.지역.기후>]",
            "돌리지 않고 하루를 셈한다. 조건과 가정을 같이 말한다", ForecastVerb.Run, Options: ForecastVerb.Options),
        new("test", "<폴더> [--scenario <이름,…>] [--seed N]", "시나리오를 격리해서 돌리고 기대를 채점한다",
            TestVerb.Run, Options: [.. RunOptions.Options], Flags: ["--no-llm"]),
        new("preview", "<폴더> [--scenario <이름>] [--seed N] [--out <폴더>]", "원본을 건드리지 않고 하루를 돌려 본다",
            PreviewVerb.Run, Options: [.. RunOptions.Options], Flags: ["--no-llm"]),
        new("replay", "<회차 폴더> [--server <path>]", "기록을 재생해 같은 명령이 나오는지 본다",
            ReplayVerb.Run, Options: ["--server"]),
        new("compare", "<회차 폴더> <회차 폴더>", "두 회차의 조건 · 처음 갈라진 곳과 원인 · 영향",
            CompareVerb.Run, MinArguments: 2),
        new("explain", "<회차 폴더|세계 폴더> --npc <이름> [--decision <번호>] [--against <회차>] | --overview",
            "그 NPC 가 왜 그렇게 했는지 기록으로 설명한다. --overview 는 개념 지도와 쓸 수 있는 이름", ExplainVerb.Run,
            MinArguments: 0, Options: ["--npc", "--decision", "--against"], Flags: ["--overview"]),
        new("import-run", "<기록 폴더> <세계 폴더>", "게임서버에 붙여 돌린 기록을 회차로 들인다. compare · explain 이 읽는다",
            ImportRunVerb.Run, MinArguments: 2),
        new("export-link", "<폴더> [--host <주소>] [--port N] [--npcs N] [--zone a,b | --shard N] [--out <폴더>]",
            "게임서버에 넘길 번들과 NPC 서버 설정", LinkVerbs.Export,
            Options: LinkVerbs.ExportOptions, Flags: ["--dynamic-roster"]),
        new("conformance", "<폴더> [--host <주소>] [--port N] [--seconds N] [--config <설정>] [--no-probe]",
            "떠 있는 게임서버가 연동 규약을 지키는지 본다", LinkVerbs.Conformance,
            Options: LinkVerbs.ConformanceOptions, Flags: ["--no-probe"]),
        new("import-v1", "<masterdata> <폴더> [--reference] [--planstore <dir>] [--id <이름>]",
            "v1 세계를 가져온다. 원본은 읽기만 한다. --reference 면 복사하지 않고 가리킨다", ImportVerb.Run,
            MinArguments: 2, Options: ["--planstore", "--id"], Flags: ["--reference"]),
        new("pack", "<폴더> [--out <파일>]", "빌드를 마친 세계를 파일 하나로 묶는다. 다른 기계나 서버로 옮길 때 쓴다",
            PackageVerbs.Pack, Options: ["--out"]),
        new("unpack", "<묶음 파일> <새 폴더>", "묶음을 검사하고 새 폴더에 푼다", PackageVerbs.Unpack, MinArguments: 2),
        new("rename", "<폴더> <갈래> <옛 이름> <새 이름>", "번호를 지키면서 이름만 바꾼다", RenameVerb.Run, MinArguments: 4),
        new("schema", "[--out <path>]", "world.json 의 JSON Schema", SchemaVerb.Run, MinArguments: 0, Options: ["--out"]),
        new("codes", "[--out <path>]", "진단 코드 사전", CodesVerb.Run, MinArguments: 0, Options: ["--out"]),
    ];

    /// <summary>사용법.</summary>
    public static string Usage()
    {
        var sb = new StringBuilder("npc world — 세계 선언(world.json)을 검증하고 만들고 실행한다\n\n사용법: npc world <명령> [인자] [옵션]\n\n");
        const int Column = 44;

        foreach (WorldVerb verb in Verbs)
        {
            string call = $"{verb.Name} {verb.Syntax}";

            // 인자가 긴 명령은 설명을 다음 줄에 둔다. 한 명령에 맞추면 나머지 설명이 전부 화면 밖으로 밀린다.
            sb.Append("  ").Append(call.Length < Column ? call.PadRight(Column) : $"{call}\n{new string(' ', Column + 2)}")
                .Append(verb.Summary).Append('\n');
        }

        sb.Append("\n공통: --json 표준출력에 결과 하나만 낸다 (사람용 문장은 표준오류)\n");
        sb.Append("종료 코드: 0 성공 · 1 검사 실패 · 2 인자 오류");

        return sb.ToString();
    }

    /// <summary>실행한다. 첫 인자가 하위 명령의 이름이다.</summary>
    public static int Run(CliContext cli, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(cli);

        return Run(cli, cli.Args, error);
    }

    /// <summary>하위 명령 하나를 <c>world</c> 없이 부른다 (<c>npc demo</c>).</summary>
    public static int Run(string verb, CliContext cli, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(cli);

        return Run(cli, [verb, .. cli.Args], error);
    }

    private static int Run(CliContext cli, ImmutableArray<string> args, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(error);

        string? name = args.IsEmpty ? null : args[0];

        if (name is null or "help")
        {
            cli.Out.WriteLine(Usage());
            return name is null ? Program.BadUsage : Program.Ok;
        }

        WorldVerb? verb = Verbs.FirstOrDefault(v => string.Equals(v.Name, name, StringComparison.Ordinal));

        if (verb is null)
        {
            error.WriteLine($"모르는 명령: world {name}");
            error.WriteLine(Usage());
            return Program.BadUsage;
        }

        if (Parse(verb, cli, args, error) is not { } context)
        {
            return Program.BadUsage;
        }

        try
        {
            return verb.Run(context);
        }
        catch (Exception e) when (context.Diagnostics.TryAdd(e))
        {
            return context.Complete(ok: false);
        }
    }

    private static WorldContext? Parse(WorldVerb verb, CliContext cli, ImmutableArray<string> args, TextWriter error)
    {
        var positional = ImmutableArray.CreateBuilder<string>();
        var options = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        var flags = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        ImmutableArray<string> passThrough = [];
        string? problem = null;

        for (int i = 1; i < args.Length && problem is null; i++)
        {
            string argument = args[i];

            if (argument == "--" && verb.AllowPassThrough)
            {
                passThrough = args[(i + 1)..];
                break;
            }

            if (!argument.StartsWith("--", StringComparison.Ordinal))
            {
                positional.Add(argument);
            }
            else if (!verb.Flags.IsDefault && verb.Flags.Contains(argument))
            {
                flags.Add(argument);
            }
            else if (!verb.Options.IsDefault && verb.Options.Contains(argument))
            {
                if (i + 1 < args.Length)
                {
                    options[argument] = args[++i];
                }
                else
                {
                    problem = $"{argument} 에 값이 없다.";
                }
            }
            else
            {
                problem = $"모르는 옵션: {argument}";
            }
        }

        if (problem is null && positional.Count < verb.MinArguments)
        {
            problem = "인자가 모자란다.";
        }

        if (problem is not null)
        {
            error.WriteLine(problem);
            error.WriteLine($"사용법: npc world {verb.Name} {verb.Syntax}");
            return null;
        }

        return new WorldContext(
            verb, cli, error, positional.ToImmutable(), options.ToImmutable(), flags.ToImmutable(), passThrough);
    }
}
