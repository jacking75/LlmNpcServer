using System.Collections.Immutable;

namespace Npc.WorldSpec.Diagnostics;

/// <summary>진단의 무게.</summary>
public enum DiagnosticSeverity
{
    /// <summary>실패다. 하나라도 있으면 종료 코드가 1 이다.</summary>
    Error,

    /// <summary>실패는 아니지만 의도한 것인지 봐야 한다.</summary>
    Warning,
}

/// <summary>
/// 세계 선언의 진단 한 건. 형태는 <c>docs/index.html#manual-design</c> §6 이 정한다.
///
/// <b>위치(<see cref="Pointer"/>)는 원천 <c>world.json</c> 의 것이다.</b> 생성물의 위치를 주면
/// 사용자는 자기가 쓰지 않은 파일을 고치게 된다.
/// </summary>
/// <param name="Code">진단 코드 (<c>W201</c>). <see cref="DiagnosticCatalog"/> 에 있어야 한다.</param>
/// <param name="Severity">무게.</param>
/// <param name="Pointer">원천 파일의 JSON Pointer. 문서 전체면 빈 문자열.</param>
/// <param name="Message">무엇이 어긋났는지 한 줄.</param>
/// <param name="Hint">무엇을 하면 되는지.</param>
/// <param name="Related">위임한 v1 코드(<c>V10</c>)나 근거 문서.</param>
/// <param name="Line">원천 파일의 줄 번호. 모르면 0. 사람용 출력에만 쓴다.</param>
public sealed record WorldDiagnostic(
    string Code,
    DiagnosticSeverity Severity,
    string Pointer,
    string Message,
    string Hint,
    ImmutableArray<string> Related,
    int Line = 0);

/// <summary>진단을 실은 예외. 껍질이 봉투로 바꿔 낸다.</summary>
public sealed class WorldSpecException : Exception
{
    /// <summary>진단 목록으로 만든다.</summary>
    public WorldSpecException(ImmutableArray<WorldDiagnostic> diagnostics)
        : base(string.Join('\n', diagnostics.Select(d => $"{d.Code} {d.Message}"))) => Diagnostics = diagnostics;

    /// <summary>진단 한 건으로 만든다.</summary>
    public WorldSpecException(WorldDiagnostic diagnostic)
        : this([diagnostic])
    {
    }

    /// <summary>표준 생성자.</summary>
    public WorldSpecException()
        : this(string.Empty)
    {
    }

    /// <summary>표준 생성자.</summary>
    public WorldSpecException(string message)
        : base(message) => Diagnostics = [];

    /// <summary>표준 생성자.</summary>
    public WorldSpecException(string message, Exception innerException)
        : base(message, innerException) => Diagnostics = [];

    /// <summary>진단 목록.</summary>
    public ImmutableArray<WorldDiagnostic> Diagnostics { get; }
}
