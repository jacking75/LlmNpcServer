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
        new("validate", "<폴더>", "선언을 끝까지 검사한다. 아무것도 쓰지 않는다", BuildVerbs.Validate),
        new("build", "<폴더>", "생성물과 잠금을 만든다. 실패하면 앞선 것을 그대로 둔다", BuildVerbs.Build),
        new("rename", "<폴더> <갈래> <옛 이름> <새 이름>", "번호를 지키면서 이름만 바꾼다", RenameVerb.Run, MinArguments: 4),
        new("schema", "[--out <path>]", "world.json 의 JSON Schema", SchemaVerb.Run, MinArguments: 0, Options: ["--out"]),
        new("codes", "[--out <path>]", "진단 코드 사전", CodesVerb.Run, MinArguments: 0, Options: ["--out"]),
    ];

    /// <summary>사용법.</summary>
    public static string Usage()
    {
        var sb = new StringBuilder("npc world — 세계 선언(world.json)을 검증하고 만들고 실행한다\n\n사용법: npc world <명령> [인자] [옵션]\n\n");
        int width = Verbs.Max(v => v.Name.Length + v.Syntax.Length) + 3;

        foreach (WorldVerb verb in Verbs)
        {
            sb.Append("  ").Append($"{verb.Name} {verb.Syntax}".PadRight(width)).Append(verb.Summary).Append('\n');
        }

        sb.Append("\n공통: --json 표준출력에 결과 하나만 낸다 (사람용 문장은 표준오류)\n");
        sb.Append("종료 코드: 0 성공 · 1 검사 실패 · 2 인자 오류");

        return sb.ToString();
    }

    /// <summary>실행한다.</summary>
    public static int Run(CliContext cli, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(cli);
        ArgumentNullException.ThrowIfNull(error);

        string? name = cli.Arg(0);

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

        if (Parse(verb, cli, error) is not { } context)
        {
            return Program.BadUsage;
        }

        try
        {
            return verb.Run(context);
        }
        catch (WorldSpecException e)
        {
            context.Diagnostics.AddRange(e.Diagnostics);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            context.Diagnostics.Error("W602", string.Empty, e.Message);
        }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException or ArgumentException
            or KeyNotFoundException or System.Text.Json.JsonException)
        {
            // 여기까지 온 것은 선언의 잘못으로 설명하지 못한 것이다. 사용자 탓으로 돌리지 않는다.
            context.Diagnostics.Error("W900", string.Empty, $"{e.GetType().Name}: {e.Message}");
        }

        return context.Complete(ok: false);
    }

    private static WorldContext? Parse(WorldVerb verb, CliContext cli, TextWriter error)
    {
        var positional = ImmutableArray.CreateBuilder<string>();
        var options = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        var flags = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        ImmutableArray<string> passThrough = [];
        string? problem = null;

        for (int i = 1; i < cli.Args.Length && problem is null; i++)
        {
            string argument = cli.Args[i];

            if (argument == "--" && verb.AllowPassThrough)
            {
                passThrough = [.. cli.Args[(i + 1)..]];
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
                if (i + 1 < cli.Args.Length)
                {
                    options[argument] = cli.Args[++i];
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
