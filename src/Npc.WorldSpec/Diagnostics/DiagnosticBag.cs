using System.Collections.Immutable;
using Npc.MasterData.Validation;

namespace Npc.WorldSpec.Diagnostics;

/// <summary>
/// 진단을 모은다. 처음 하나에서 멈추지 않는다 — 고칠 것이 다섯이면 다섯을 한 번에 보여야
/// 고치고 돌리기를 다섯 번 하지 않는다.
/// </summary>
public sealed class DiagnosticBag
{
    private readonly List<WorldDiagnostic> _items = [];

    /// <summary>발견한 순서 그대로의 목록.</summary>
    public ImmutableArray<WorldDiagnostic> Items => [.. _items];

    /// <summary>실패가 하나라도 있는가. 경고는 세지 않는다.</summary>
    public bool HasErrors => _items.Exists(d => d.Severity == DiagnosticSeverity.Error);

    /// <summary>실패를 더한다. 힌트를 주지 않으면 사전의 것을 쓴다.</summary>
    public void Error(string code, string pointer, string message, string? hint = null, int line = 0, params string[] related) =>
        Add(DiagnosticSeverity.Error, code, pointer, message, hint, line, related);

    /// <summary>경고를 더한다.</summary>
    public void Warn(string code, string pointer, string message, string? hint = null, int line = 0, params string[] related) =>
        Add(DiagnosticSeverity.Warning, code, pointer, message, hint, line, related);

    /// <summary>이미 만든 진단을 더한다.</summary>
    public void Add(WorldDiagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        _items.Add(diagnostic);
    }

    /// <summary>여러 건을 더한다.</summary>
    public void AddRange(IEnumerable<WorldDiagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        _items.AddRange(diagnostics);
    }

    /// <summary>실패가 있으면 던진다.</summary>
    public void ThrowIfErrors()
    {
        if (HasErrors)
        {
            throw new WorldSpecException(Items);
        }
    }

    private void Add(
        DiagnosticSeverity severity, string code, string pointer, string message, string? hint, int line, string[] related)
    {
        DiagnosticEntry entry = DiagnosticCatalog.Get(code);

        // v1 검증기에 위임한 건은 v1 의 힌트를 뒤에 잇는다. 두 사전이 다른 말을 하지 않게 한다.
        string v1 = string.Join(
            ' ', related.Select(FixHints.HintOf).Where(h => h.Length > 0).Distinct(StringComparer.Ordinal));

        string text = hint ?? entry.Hint;

        _items.Add(new WorldDiagnostic(
            code,
            severity,
            pointer,
            message,
            v1.Length == 0 ? text : $"{text} {v1}",
            [.. entry.Related.Concat(related).Distinct(StringComparer.Ordinal)],
            line));
    }
}
