using System.Collections.Immutable;
using System.Text;

namespace Npc.WorldSpec.Diagnostics;

/// <summary>사전의 한 줄.</summary>
/// <param name="Code">코드.</param>
/// <param name="Title">무엇이 어긋났을 때 나오는가.</param>
/// <param name="Hint">무엇을 하면 되는가. 호출부가 더 구체적인 말을 줄 수 있다.</param>
/// <param name="Related">같은 문제를 보는 v1 코드(<c>V10</c>)나 근거 문서.</param>
public sealed record DiagnosticEntry(string Code, string Title, string Hint, ImmutableArray<string> Related);

/// <summary>
/// 세계 선언 진단의 사전. <c>FixHints</c>(v1 의 V 코드)와 같은 일을 하고, 관련 V 코드로 이어진다.
///
/// 코드에 여기 없는 번호를 쓰면 그 자리에서 던지고, 여기 있는데 아무도 쓰지 않는 번호는
/// <c>DiagnosticCatalogTests</c> 가 잡는다. <c>docs/v2/DIAGNOSTICS.md</c> 는 이 표에서 만든다.
/// </summary>
public static class DiagnosticCatalog
{
    /// <summary>생성 문서의 경로.</summary>
    public const string DocumentPath = "docs/v2/DIAGNOSTICS.md";

    private static readonly (string Prefix, string Title)[] s_sections =
    [
        ("W1", "구문 · 스키마 (W1xx)"),
        ("W2", "참조 (W2xx)"),
        ("W3", "v1 의 선 (W3xx)"),
        ("W4", "의미 (W4xx)"),
        ("W5", "미지원 (W5xx)"),
        ("W6", "실행 · 산출물 (W6xx)"),
        ("W9", "컴파일러 결함 (W9xx)"),
    ];

    private static readonly ImmutableSortedDictionary<string, DiagnosticEntry> s_entries = Build();

    /// <summary>코드 오름차순.</summary>
    public static IEnumerable<DiagnosticEntry> Entries => s_entries.Values;

    /// <summary>사전에서 찾는다. 없으면 던진다 — 힌트 없는 진단을 내보내지 않는다.</summary>
    public static DiagnosticEntry Get(string code) =>
        s_entries.TryGetValue(code, out DiagnosticEntry? entry)
            ? entry
            : throw new ArgumentException($"진단 코드 '{code}' 가 DiagnosticCatalog 에 없다.", nameof(code));

    /// <summary>사전 문서. 시각을 넣지 않는다 — 같은 코드면 같은 파일이다.</summary>
    public static string RenderDocument()
    {
        var sb = new StringBuilder(8 * 1024);

        sb.Append("# 세계 선언 진단 사전\n\n");
        sb.Append("> **이 파일은 생성물이다.** 손으로 고치지 않는다 — `npc world codes --out ")
          .Append(DocumentPath).Append("` 가 다시 만든다.\n");
        sb.Append("> 원천은 `src/Npc.WorldSpec/Diagnostics/DiagnosticCatalog.cs` 다.\n\n");
        sb.Append("`npc world` 명령이 내는 `code` 로 여기를 찾아 **무엇을 하면 되는지**를 읽는다. ")
          .Append("같은 힌트가 `--json` 의 `diagnostics[].hint` 에 실린다.\n");
        sb.Append("`related` 의 `V…` 코드는 `docs/llm/VALIDATION.md` 의 마스터데이터 검증 코드다.\n\n");

        foreach ((string prefix, string title) in s_sections)
        {
            DiagnosticEntry[] rows = [.. Entries.Where(e => e.Code.StartsWith(prefix, StringComparison.Ordinal))];

            if (rows.Length == 0)
            {
                continue;
            }

            sb.Append("## ").Append(title).Append("\n\n| 코드 | 언제 | 무엇을 하면 되는가 | 관련 |\n|---|---|---|---|\n");

            foreach (DiagnosticEntry row in rows)
            {
                sb.Append("| `").Append(row.Code).Append("` | ").Append(Cell(row.Title))
                  .Append(" | ").Append(Cell(row.Hint)).Append(" | ")
                  .Append(row.Related.IsEmpty ? "—" : string.Join(" · ", row.Related.Select(r => $"`{r}`")))
                  .Append(" |\n");
            }

            sb.Append('\n');
        }

        return sb.ToString();
    }

    private static string Cell(string text) => text.Replace("|", "\\|", StringComparison.Ordinal);

    private static ImmutableSortedDictionary<string, DiagnosticEntry> Build()
    {
        var builder = ImmutableSortedDictionary.CreateBuilder<string, DiagnosticEntry>(StringComparer.Ordinal);

        void Add(string code, string title, string hint, params string[] related) =>
            builder.Add(code, new DiagnosticEntry(code, title, hint, [.. related]));

        // ── W1xx 구문 · 스키마 ─────────────────────────────────
        Add("W100",
            "`world.json` 이 없다",
            "세계 폴더의 경로가 맞는지 본다. 새로 만들려면 `npc world init <폴더>` 를 한다.");

        Add("W101",
            "JSON 으로 읽히지 않는다",
            "가리킨 줄과 그 윗줄의 쉼표·따옴표·괄호를 본다. 주석과 마지막 쉼표는 쓸 수 없다.");

        Add("W102",
            "꼭 있어야 하는 항목이 없다",
            "빠진 항목을 더한다. 항목의 뜻은 `world.schema.json` 의 설명에 있다.");

        Add("W103",
            "모르는 항목이 있다",
            "이름의 철자를 본다. 모르는 항목은 무시하지 않고 실패시킨다 — 무시하면 적은 것이 듣지 않는 이유를 알 수 없다.");

        Add("W104",
            "값의 형식이 다르다",
            "형식을 맞춘다. 숫자에는 따옴표를 붙이지 않고, 한 개라도 배열이면 `[ ]` 로 감싼다.");

        Add("W105",
            "값이나 개수가 범위를 벗어난다",
            "범위 안의 값으로 고친다. 범위는 `world.schema.json` 의 `minimum`·`maximum`·`minItems` 에 있다.");

        Add("W106",
            "이름의 모양이 다르다",
            "이름은 소문자와 밑줄로, 상태는 대문자로 시작하게 쓴다. 화면에 보일 이름은 `name` 에 적는다.");

        Add("W107",
            "정해진 값 가운데 하나가 아니다",
            "진단이 말하는 값 가운데서 고른다. 목록은 `world.schema.json` 의 `enum` 에도 있다.");

        Add("W108",
            "`schemaVersion` 이 이 npc 가 읽는 판이 아니다",
            "이 npc 는 판 2 를 읽는다. 더 새 선언이면 npc 를 올린다. v1 마스터데이터 폴더라면 `npc world import-v1` 로 가져온다.");

        Add("W109",
            "같은 이름이 두 번 있다",
            "하나를 지우거나 다른 이름을 준다. 장소의 이름은 구역이 달라도 겹칠 수 없다.");

        Add("W110",
            "`world.lock.json` 이 깨졌다",
            "버전 관리에서 마지막으로 멀쩡하던 잠금을 되살린다. 지우고 다시 만들면 번호가 새로 배정되어 고정 플랜과 저장된 상태가 어긋난다.");

        Add("W111",
            "이름을 바꿀 수 없다",
            "`world.lock.json` 에 있는 이름을, 한 번도 쓰지 않은 이름으로 바꾼다.");

        // ── W3xx v1 의 선 ──────────────────────────────────────
        Add("W303",
            "세계 정의 상태를 더 만들 수 없다",
            "상태는 64비트 한 칸에 담기고 엔진과 preset 이 43개를 쓴다. 지운 상태의 자리도 돌려받지 못한다. 비슷한 상태를 하나로 합친다.");

        Add("W308",
            "줄 번호가 남지 않았다",
            "직업과 행동의 번호는 63 까지다. 지운 이름의 번호는 다시 쓰지 않으므로, 이름만 바꿀 때는 지우고 새로 적지 말고 `npc world rename` 을 쓴다.");

        // ── W4xx 의미 ──────────────────────────────────────────
        Add("W408",
            "이름을 바꾼 것처럼 보인다",
            "이름만 바꾼 것이면 `npc world rename` 을 쓴다. 정말 지우고 새로 만든 것이면 그대로 둔다.");

        // ── W6xx 실행 · 산출물 ─────────────────────────────────
        Add("W601",
            "NPC 서버 실행 파일을 찾지 못했다",
            "`--server <경로>` 나 환경변수 `NPC_SERVER` 로 `npc-server` 실행 파일을 가리킨다. "
            + "배포 zip 이면 `bin/cli` 와 `bin/host` 를 같은 폴더 아래에 둔다. 저장소라면 `dotnet build -c Release` 를 먼저 한다.",
            "docs/v2/DESIGN.md");

        Add("W602",
            "파일이나 폴더를 읽고 쓰지 못했다",
            "경로가 맞는지, 다른 프로그램이 파일을 잡고 있지 않은지 본다.");

        // ── W9xx 컴파일러 결함 ─────────────────────────────────
        Add("W900",
            "예상하지 못한 오류로 멈췄다",
            "선언을 고쳐서 풀 문제가 아니다. 이 메시지와 `world.json` 을 붙여 버그로 알린다.");

        return builder.ToImmutable();
    }
}
