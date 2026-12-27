using System.Collections.Immutable;
using System.Text;
using System.Text.Json.Nodes;
using Npc.WorldSpec;
using Npc.WorldSpec.Diagnostics;

namespace Npc.Cli.World;

/// <summary>
/// <c>npc world</c> 하위 명령 하나가 받는 것.
///
/// <b>출력 규약을 여기서 한 번만 지킨다</b> (<c>docs/index.html#manual-design</c> §6). <c>--json</c> 이면
/// 표준출력에는 봉투 하나만 나가고 사람용 문장은 표준오류로 간다. 명령은 <see cref="Say"/> 와
/// <see cref="Complete"/> 만 부른다.
/// </summary>
public sealed class WorldContext
{
    private readonly ImmutableDictionary<string, string> _options;
    private readonly ImmutableHashSet<string> _flags;

    internal WorldContext(
        WorldVerb verb,
        CliContext cli,
        TextWriter error,
        ImmutableArray<string> positional,
        ImmutableDictionary<string, string> options,
        ImmutableHashSet<string> flags,
        ImmutableArray<string> passThrough)
    {
        Verb = verb;
        Cli = cli;
        Error = error;
        Positional = positional;
        _options = options;
        _flags = flags;
        PassThrough = passThrough;
    }

    /// <summary>지금 도는 명령.</summary>
    public WorldVerb Verb { get; }

    /// <summary>공통 옵션.</summary>
    public CliContext Cli { get; }

    /// <summary>표준오류.</summary>
    public TextWriter Error { get; }

    /// <summary>옵션을 뺀 위치 인자.</summary>
    public ImmutableArray<string> Positional { get; }

    /// <summary><c>--</c> 뒤에 온 것. 서버에 그대로 넘긴다.</summary>
    public ImmutableArray<string> PassThrough { get; }

    /// <summary>이 실행에서 나온 진단.</summary>
    public DiagnosticBag Diagnostics { get; } = new();

    /// <summary>값을 받는 옵션. 주지 않았으면 null.</summary>
    public string? Option(string name) => _options.GetValueOrDefault(name);

    /// <summary>값 없는 옵션을 줬는가.</summary>
    public bool Has(string name) => _flags.Contains(name);

    /// <summary>진행을 알리는 사람용 한 줄. <c>--json</c> 이면 표준오류로 간다.</summary>
    public void Say(string line) => (Cli.Json ? Error : Cli.Out).WriteLine(line);

    /// <summary>인자가 틀렸다. 봉투를 내지 않는다 — 실행한 것이 없다.</summary>
    public int BadUsage(string problem)
    {
        Error.WriteLine(problem);
        Error.WriteLine($"사용법: npc world {Verb.Name} {Verb.Syntax}");
        return Program.BadUsage;
    }

    /// <summary>
    /// 끝낸다. 진단을 내고 종료 코드를 정한다 — 실패가 하나라도 있으면 1 이다.
    /// </summary>
    /// <param name="payload">봉투에 더할 항목.</param>
    /// <param name="text">성공했을 때 사람에게 보일 본문.</param>
    /// <param name="ok">진단과 별개로 실패를 알릴 때 false.</param>
    public int Complete(JsonObject? payload = null, string? text = null, bool ok = true)
    {
        bool succeeded = ok && !Diagnostics.HasErrors;

        foreach (WorldDiagnostic diagnostic in Diagnostics.Items)
        {
            Error.WriteLine(WorldEnvelope.ToText(diagnostic, WorldFolder.SpecFile));
        }

        if (Cli.Json)
        {
            string envelope = WorldEnvelope.Render(Verb.Name, succeeded, Diagnostics.Items, payload);
            Cli.Out.WriteLine(IsUnicode(Cli.Out.Encoding) ? envelope : WorldEnvelope.ToAscii(envelope));
        }
        else if (text is not null)
        {
            Cli.Out.WriteLine(text);
        }

        return succeeded ? Program.Ok : Program.Failed;
    }

    /// <summary>
    /// 한국어 Windows 의 파이프는 cp949 다. 그대로 쓰면 JSON 을 읽는 쪽(UTF-8)이 깨진 글자를 받는다.
    /// </summary>
    private static bool IsUnicode(Encoding encoding) =>
        encoding.CodePage is 65001 or 1200 or 1201 or 12000;
}
