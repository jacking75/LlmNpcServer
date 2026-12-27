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
/// <c>DiagnosticCatalogTests</c> 가 잡는다. <c>docs/index.html#manual-diagnostics</c> 는 이 표에서 만든다.
/// </summary>
public static class DiagnosticCatalog
{
    /// <summary>생성 문서의 경로.</summary>
    public const string DocumentPath = "docs/index.html#manual-diagnostics";

    private static readonly (string Prefix, string Title)[] s_sections =
    [
        ("W1", "구문 · 스키마 (W1xx)"),
        ("W2", "참조 (W2xx)"),
        ("W3", "v1 의 선 (W3xx)"),
        ("W4", "의미 (W4xx)"),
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
        sb.Append("> **자동 생성한 사전입니다.** `npc world codes --out codes.md`로 별도 파일을 만들 수 있습니다.\n");
        sb.Append("> 원천은 `src/Npc.WorldSpec/Diagnostics/DiagnosticCatalog.cs` 다.\n\n");
        sb.Append("`npc world` 명령이 내는 `code` 로 여기를 찾아 **무엇을 하면 되는지**를 읽는다. ")
          .Append("같은 힌트가 `--json` 의 `diagnostics[].hint` 에 실린다.\n");
        sb.Append("`related` 의 `V…` 코드는 `docs/index.html#manual-validation` 의 마스터데이터 검증 코드다.\n\n");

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
            "하나를 지우거나 다른 이름을 준다. 장소의 이름은 구역이 달라도 겹칠 수 없고, 다른 장소의 `type` 과도 같을 수 없다.");

        Add("W110",
            "`world.lock.json` 이 깨졌다",
            "버전 관리에서 마지막으로 멀쩡하던 잠금을 되살린다. 지우고 다시 만들면 번호가 새로 배정되어 고정 플랜과 저장된 상태가 어긋난다.");

        Add("W111",
            "이름을 바꿀 수 없다",
            "`world.lock.json` 에 있는 이름을, 한 번도 쓰지 않은 이름으로 바꾼다.");

        // ── W2xx 참조 ──────────────────────────────────────────
        Add("W201",
            "없는 장소를 가리킨다",
            "`regions[].places[]` 에 그 장소를 더하거나, 있는 장소의 이름이나 `type` 을 적는다.");

        Add("W202",
            "없는 아이템을 가리킨다",
            "`items` 에 그 아이템을 더하거나 이름을 고친다.");

        Add("W203",
            "없는 레시피를 가리킨다",
            "`recipes` 에 그 레시피를 더하거나 이름을 고친다.");

        Add("W204",
            "없는 행동을 가리킨다",
            "내장 행동의 별칭이나 `actions` 에 적은 이름을 쓴다. 별칭의 표는 `npc world explain <폴더> --overview` 에 있다.");

        Add("W205",
            "없는 상태를 가리킨다",
            "내장 상태의 이름을 쓰거나 `states` 에 그 상태를 더한다.");

        Add("W206",
            "구역이 없거나 이어지지 않는다",
            "`regions[].adjacent` 에 있는 구역의 이름을 적는다. 모든 구역이 이어져야 NPC 가 오갈 수 있다.");

        Add("W207",
            "행동의 인자가 맞지 않는다",
            "인자의 이름과 값을 고친다. 받는 인자는 행동마다 다르다.",
            "docs/index.html#reference_masterdata");

        // ── W3xx v1 의 선 ──────────────────────────────────────
        Add("W302",
            "행동이 40개를 넘는다",
            "직업의 `allowedActions` 에서 쓰지 않는 행동을 빼거나, `actions` 의 비슷한 행동을 하나로 합친다. 아무 직업도 쓰지 않는 내장 행동은 세지 않는다.");

        Add("W303",
            "세계 정의 상태를 더 만들 수 없다",
            "상태는 64비트 한 칸에 담기고 엔진과 preset 이 43개를 쓴다. 지운 상태의 자리도 돌려받지 못한다. 비슷한 상태를 하나로 합친다.");

        Add("W304",
            "하루의 단계 수가 맞지 않는다",
            "`fallback` 을 3~10 단계로 맞춘다. 끝나면 처음부터 되풀이하므로 하루를 다 적지 않아도 된다.");

        Add("W305",
            "내장된 이름과 겹친다",
            "다른 이름을 준다. 내장된 것과 같은 뜻이면 선언에서 지우고 그대로 쓴다.");

        Add("W306",
            "레시피의 결과가 맞지 않는다",
            "레시피 하나는 한 가지만 만들고, 한 아이템을 만드는 레시피는 하나다. 결과가 여럿이면 레시피를 나누고, 만드는 법이 여럿이면 하나를 고른다.");

        Add("W307",
            "근무 시간이 없는 직업이 근무 중에만 하는 행동을 한다",
            "직업에 `dutyHours` 를 적는다 (예: `[\"Morning\", \"Noon\"]`). 아니면 `allowedActions` 에서 그 행동을 뺀다.");

        Add("W308",
            "줄 번호가 남지 않았다",
            "직업과 행동의 번호는 63 까지다. 지운 이름의 번호는 다시 쓰지 않으므로, 이름만 바꿀 때는 지우고 새로 적지 말고 `npc world rename` 을 쓴다.");

        Add("W309",
            "두 장소가 거리표에 담기지 않을 만큼 멀다",
            "장소의 좌표를 가까이 옮긴다. 구역이 다르면 거리는 맞닿은 구역의 중심을 따라 잰다 — 가까이 있는 구역끼리 `adjacent` 로 이으면 돌아가는 길이 준다. 그래도 넘으면 세계를 나눈다.");

        // ── W4xx 의미 ──────────────────────────────────────────
        Add("W401",
            "갈 곳이 맞지 않는다",
            "그 종류의 장소를 세계에 더하거나, 있는 장소로 고친다.");

        Add("W402",
            "일터의 자리가 모자란다",
            "일터의 `capacity` 를 늘리거나, 일터를 더하거나, 직업의 `count` 를 줄인다.");

        Add("W403",
            "집이 모자란다",
            "집의 `capacity` 를 늘리거나, 집을 더하거나, 직업의 `count` 를 줄인다.");

        Add("W404",
            "구역의 정원을 넘는다",
            "구역의 `capacity` 를 늘리거나 다른 구역에 집을 둔다. NPC 는 일터에서 가까운 집에 산다.");

        Add("W405",
            "하루가 이어지지 않는다",
            "가리킨 단계 앞에 필요한 상태를 만드는 단계를 넣는다. 장소가 필요하면 `go_…` 를, 아이템이 필요하면 `inventory` 나 만드는 단계를 더한다.");

        Add("W406",
            "아무것도 세우지 않는 상태가 있다",
            "아이템이나 장소의 `grants` 에 그 상태를 적는다. 행동의 `grants` 는 기대일 뿐이고 실제로 세우지 않는다.");

        Add("W407",
            "한 상태를 아이템과 장소가 함께 세운다",
            "상태를 둘로 나눈다. 가진 것이 바뀌거나 자리를 옮길 때마다 서로의 값을 지운다.");

        Add("W408",
            "이름을 바꾼 것처럼 보인다",
            "이름만 바꾼 것이면 `npc world rename` 을 쓴다. 정말 지우고 새로 만든 것이면 그대로 둔다.");

        Add("W409",
            "허용하지 않은 행동이 하루에 있다",
            "`allowedActions` 에 그 행동을 더하거나 `fallback` 에서 뺀다.");

        Add("W410",
            "엔진이 맡은 상태를 장소나 아이템이 세운다",
            "시간·피로·위협처럼 엔진이 세우는 상태는 `grants` 에 적지 않는다. 비슷한 뜻이 필요하면 `states` 에 새 이름을 만든다.");

        Add("W411",
            "행동이 적은 상태를 그 명령이 바꾸지 않는다",
            "상태를 세우는 아이템을 정하고 `command` 를 `InventoryChange` 로, `amount` 를 1(세움)이나 -1(내림)로 적는다. 연결한 게임이 그 이벤트를 보낸다면 그대로 둔다.");

        Add("W412",
            "독립 세계의 스위치와 규칙이 맞지 않거나 꼭 있어야 하는 규칙이 빠졌다",
            "가리킨 자리에 빠진 규칙을 적는다. 처음 재고와 돈, 물건이 들어오는 자리, 값은 정해 주지 않는다 — 지어낸 값으로 며칠 돌다가 마르는 것보다 지금 멈추는 편이 낫다.");
        Add("W413",
            "물건이나 돈이 들어오는 길이 없다",
            "`economy.sources` 에 나는 자리를 더하거나, 만드는 레시피를 `economy.recipes` 에 더하거나, 처음 재고를 적는다. 처음 재고만 있으면 경고다.");
        Add("W414",
            "경제의 규칙이 서로 어긋난다",
            "가리킨 자리의 이름과 수를 고친다. 계정은 `accounts` 에, 직업은 `professions` 에 있어야 하고, 한 장소는 한 계정만 맡는다.");

        // ── W150 시나리오 ────────────────────────────────────
        Add("W150",
            "시나리오의 줄을 읽지 못했다",
            "가리킨 줄을 고친다. 줄은 event · sim · world · expect · expect_not · control · time_scale 중 하나이고, "
            + "메모는 이름을 `_` 로 시작하는 필드에 적는다. 형식은 `docs/index.html#manual-design` §11 에 있다.",
            "docs/index.html#manual-design");

        // ── W6xx 실행 · 산출물 ─────────────────────────────────
        Add("W601",
            "NPC 서버 실행 파일을 찾지 못했다",
            "`--server <경로>` 나 환경변수 `NPC_SERVER` 로 `npc-server` 실행 파일을 가리킨다. "
            + "배포 zip 이면 `bin/cli` 와 `bin/host` 를 같은 폴더 아래에 둔다. 저장소라면 `dotnet build -c Release` 를 먼저 한다.",
            "docs/index.html#manual-design");

        Add("W602",
            "파일이나 폴더를 읽고 쓰지 못했다",
            "경로가 맞는지, 다른 프로그램이 파일을 잡고 있지 않은지 본다.");

        Add("W603",
            "생성물이 없거나 원천과 맞지 않는다",
            "`npc world build <폴더>` 를 한다.");

        Add("W604",
            "서버가 오류로 끝났다",
            "마지막 출력에 이유가 있다. 전체는 세계 폴더의 `state/server.log` 에 남는다. 포트가 겹쳤으면 `--port` 로 바꾼다.");

        Add("W605",
            "새 세계를 만들 수 없다",
            "비어 있는 폴더 이름을 준다. 이미 있는 세계는 `world.json` 을 고친다.");

        Add("W606",
            "들여온 v1 마스터데이터를 쓸 수 없다",
            "`world.json` 이 아니라 그 폴더의 파일을 고친다. `npc validate --masterdata <폴더>` 가 같은 검사를 하고, "
            + "규칙마다 고치는 법은 `docs/index.html#manual-validation` 에 있다.",
            "docs/index.html#manual-validation");

        Add("W607",
            "들여온 v1 세계에는 없는 명령이다",
            "번호와 이름이 마스터데이터 파일에 있다. 그 파일을 고치고 `npc diff` · `npc validate` 를 쓴다.");

        Add("W650",
            "회차가 끝까지 돌지 않았다",
            "메시지에 붙은 서버의 마지막 출력을 본다. 전체는 회차 폴더의 `server.log` 에 있다. "
            + "끝나지 않은 회차는 판정하지도 비교하지도 않는다.");

        Add("W651",
            "회차 폴더를 읽지 못했다",
            "`npc world preview` 나 `npc world test` 가 만든 폴더(`run.json` 이 있는 곳)를 가리킨다. "
            + "게임서버에 붙여 돌린 기록이면 먼저 `npc world import-run` 으로 들인다. "
            + $"세계 정의의 사본(`{Runs.RunFiles.Definitions}/`)이 없는 옛 회차는 세계를 고친 뒤에 읽을 수 없다. 다시 돌린다.");

        Add("W653",
            "회차 폴더가 아닌 곳에 쓰려고 했다",
            "`--out`(`world run` 은 `--report`)에 빈 폴더나 지난 회차의 폴더를 준다. 다른 파일이 있는 폴더는 지우지 않는다.");

        Add("W654",
            "시나리오가 통과하지 못했다",
            "메시지의 근거 줄을 회차 폴더의 `link.jsonl` 에서 본다. 기대가 틀렸으면 시나리오를, 행동이 틀렸으면 세계를 고친다. "
            + "왜 그렇게 행동했는지는 `npc world explain <회차 폴더> --npc <이름>` 이 말한다.");

        Add("W655",
            "재생이 기록과 다르다",
            "처음 갈라진 자리부터 본다. 뒤는 그 여파다. 서버나 세계가 기록할 때와 같은 판인지 먼저 확인한다. "
            + "`run.json` 의 `startTick` 이 0 이 아니면 되살려 이어 돈 회차다. 시작 상태가 폴더에 없어 재생으로 확인하지 못한다.");

        Add("W656",
            "회차의 기록이 끝난 뒤에 바뀌었다",
            "결과를 믿지 않는다. 같은 조건으로 다시 돌려 새 회차를 만든다. 조건은 `run.json` 에 있다.");

        Add("W657",
            "시나리오가 없다",
            "이름의 철자를 본다. 세계 폴더의 `scenarios/<이름>.jsonl` 로 두거나 파일 경로를 준다.");

        Add("W658",
            "설명할 결정을 찾지 못했다",
            "NPC 의 이름과 결정 번호를 본다. 번호는 `npc world explain <회차 폴더> --npc <이름>` 이 마지막 결정부터 보여 준다. "
            + "결정 기록이 없는 회차면 `npc world preview` 로 다시 돌린다.");

        Add("W659",
            "서버가 멎어 회차를 끝냈다",
            "세계가 틀린 것이 아니라 서버가 나아가지 못한 것이다. 같은 명령을 한 번 더 돌려 본다. "
            + "되풀이되면 메시지의 처리한 틱과 회차 폴더의 `server.log` 를 붙여 결함으로 알린다.");

        Add("W660",
            "연동할 NPC 를 고르지 못했다",
            "`--zone` 의 존 이름과 `--shard` 의 번호가 세계에 있는지 본다. NPC 서버를 띄울 때도 같은 값을 준다.",
            "docs/index.html#reference_link");

        Add("W661",
            "게임서버에 붙지 못했다",
            "게임서버가 떠 있는지, 포트가 맞는지 본다. 떠 있는데 거절되면 번들이 낡았거나 `--npcs` · `--time-scale` · 비밀"
            + "(`NPC_LINK_SECRET`)이 다른 것이다. `npc world export-link` 로 번들을 다시 뽑는다.",
            "docs/index.html#reference_link");

        Add("W662",
            "게임서버가 연동 규약을 어겼다",
            "메시지의 위반을 게임서버에서 고친다. SDK(`docs/index.html#manual-developer`)를 쓰면 핸드셰이크·시퀀스·근접 거리는 SDK 가 지킨다.",
            "docs/index.html#reference_link");

        Add("W670",
            "묶을 수 없는 세계다",
            "v1 을 가리키기만 하는 세계면 `npc world import-v1` 을 `--reference` 없이 다시 해서 파일을 안으로 들인다. "
            + "`extra/` 에 둔 큰 파일은 따로 옮긴다.",
            "docs/index.html#manual-design");

        Add("W671",
            "세계 묶음이 온전하지 않다",
            "옮기다 깨졌거나 누가 고친 것이다. 원래 세계에서 `npc world pack` 으로 다시 만든다. 손으로 고친 묶음은 열리지 않는다.",
            "docs/index.html#manual-design");

        Add("W672",
            "더 새로운 버전이 만든 세계 묶음이다",
            "묶음을 만든 것과 같거나 새로운 버전의 `npc` 로 연다.",
            "docs/index.html#manual-design");

        // ── W9xx 컴파일러 결함 ─────────────────────────────────
        Add("W900",
            "예상하지 못한 오류로 멈췄다",
            "선언을 고쳐서 풀 문제가 아니다. 이 메시지와 `world.json` 을 붙여 버그로 알린다.");

        Add("W901",
            "선언은 맞는데 만든 것이 v1 검증에 걸렸다",
            "선언의 잘못이 아니라 컴파일러의 결함이다. 이 메시지와 `world.json` 을 붙여 버그로 알린다.");

        Add("W902",
            "선언은 맞는데 만든 것을 v1 로더가 받지 않았다",
            "선언의 잘못이 아니라 컴파일러의 결함이다. 이 메시지와 `world.json` 을 붙여 버그로 알린다.");

        return builder.ToImmutable();
    }
}
