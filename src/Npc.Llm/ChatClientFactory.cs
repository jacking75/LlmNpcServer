using System.ClientModel;
using System.ClientModel.Primitives;
using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.AI;
using OpenAI;

namespace Npc.Llm;

/// <summary>엔진 종류. 비용 계산과 캐시 판정 방식이 갈린다.</summary>
public enum LlmEngineKind
{
    /// <summary>dotLLM (별도 프로세스 · OpenAI 호환). <b>GPLv3 — 인프로세스 임베딩 금지</b> (AGENTS.md §2.7).</summary>
    DotLlm = 0,

    /// <summary>llama.cpp 계열 로컬 서버 (LM Studio 등).</summary>
    LlamaCpp = 1,

    /// <summary>외부 API.</summary>
    External = 2,
}

/// <summary>
/// 엔진 하나의 설정. <c>appsettings.Llm.json</c> 한 줄에 대응한다.
/// </summary>
/// <param name="Id">짧은 식별자. 메트릭·manifest 에 그대로 실린다.</param>
/// <param name="Kind">엔진 종류.</param>
/// <param name="Model">서버에 보낼 모델 id.</param>
/// <param name="Endpoint">OpenAI 호환 base URL.</param>
/// <param name="ApiKeyEnv">API 키 환경변수 이름. 로컬은 null. <b>키 자체를 설정 파일에 쓰지 않는다.</b></param>
/// <param name="InputUsdPerMTok">입력 100만 토큰당 단가(USD). 로컬은 0.</param>
/// <param name="CachedInputUsdPerMTok">캐시 적중 입력 100만 토큰당 단가(USD).</param>
/// <param name="OutputUsdPerMTok">출력 100만 토큰당 단가(USD).</param>
/// <param name="SuffixTag">
/// 서픽스 끝에 붙는 엔진 전용 꼬리표 (Qwen3 의 <c>/no_think</c> 같은 것).
/// <b>프리픽스는 절대 건드리지 않는다</b> — 캐시가 깨진다 (AGENTS.md §2.5).
/// </param>
/// <param name="Temperature">시도 1의 temperature. 재시도는 +0.2 다 (docs/12 §6).</param>
/// <param name="MaxOutputTokens">출력 상한. 플랜 하나는 300~700 토큰이다.</param>
/// <param name="ForceJsonSchema">
/// <c>response_format=json_schema</c> 로 강제할 것인가.
/// <b>기본값은 false 다</b> — W1(T0-09)에서 강제 디코딩은 유효 JSON 99/100 을 내면서
/// 어휘 검증 통과가 0 이었다. 두 모드를 T2-19 첫 회차에서 재고 확정한다.
/// </param>
/// <param name="TimeoutSeconds">HTTP 타임아웃. 로컬 CPU 추론은 분 단위가 나온다.</param>
public sealed record LlmEngineOptions(
    string Id,
    LlmEngineKind Kind,
    string Model,
    string Endpoint,
    string? ApiKeyEnv = null,
    double InputUsdPerMTok = 0,
    double CachedInputUsdPerMTok = 0,
    double OutputUsdPerMTok = 0,
    string SuffixTag = "",
    float Temperature = 0.4f,
    int MaxOutputTokens = 1024,
    bool ForceJsonSchema = false,
    int TimeoutSeconds = 600,
    string ModelSha256 = "")
{
    /// <summary>로컬 엔진인가. 로컬은 캐시 적중을 토큰이 아니라 prefill 시간으로 판정한다.</summary>
    public bool IsLocal => Kind != LlmEngineKind.External;

    /// <summary>
    /// 모델 파일이 바뀌었는지 보는 기준 (C-08). 비어 있으면 대조하지 않는다.
    ///
    /// <b>모델 파일이 조용히 바뀌면 플랜 품질도 조용히 바뀐다</b> — 같은 프롬프트·같은
    /// 프리픽스 SHA 인데 통과율만 달라지고, 원인을 찾을 좌표가 없다. <c>/v1/models</c> 응답의
    /// 모델 id 에 이 값이 들어 있는지로 본다.
    ///
    /// <b>불일치는 경고이지 차단이 아니다.</b> 막으면 사람이 이 검사를 꺼 버린다.
    /// </summary>
    public bool ChecksModelHash => ModelSha256.Length > 0;

    /// <summary>키가 필요한데 환경변수가 비어 있으면 이 엔진은 쓸 수 없다.</summary>
    public bool IsConfigured =>
        ApiKeyEnv is null || !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ApiKeyEnv));

    /// <summary>이번 호출의 비용(USD). 캐시 적중분은 싼 단가로 센다.</summary>
    public double CostUsd(long promptTokens, long cachedTokens, long completionTokens)
    {
        long fresh = Math.Max(0, promptTokens - cachedTokens);

        return ((fresh * InputUsdPerMTok)
            + (cachedTokens * CachedInputUsdPerMTok)
            + (completionTokens * OutputUsdPerMTok)) / 1_000_000d;
    }
}

/// <summary>
/// <c>appsettings.Llm.json</c> 전체. docs/10 §2 T0-2.
/// <b>설정만 바꿔 로컬 ↔ 외부를 바꾼다</b> — 코드에는 제공사가 나오지 않는다.
/// </summary>
public sealed class LlmOptions
{
    /// <summary>설정 파일 이름.</summary>
    public const string FileName = "appsettings.Llm.json";
    /// <summary>저장소에 올리지 않는 개인 엔진 설정.</summary>
    public const string LocalFileName = "appsettings.Llm.local.json";
    /// <summary>
    /// 저장소에서 설정 파일을 두는 폴더. 탐색은 단계마다 그 폴더를 먼저, 이 하위 폴더를 다음에 본다 —
    /// 배포 zip 은 최상위에, 저장소는 여기에 둔다.
    /// </summary>
    public const string ConfigFolder = "config";

    /// <summary>기본 엔진 id.</summary>
    public required string Default { get; init; }

    /// <summary>설정된 엔진들. 파일 등장 순서.</summary>
    public required ImmutableArray<LlmEngineOptions> Engines { get; init; }

    /// <summary>
    /// 우선순위. 앞에서부터 <b>키가 채워져 있는 첫 엔진</b>을 쓴다.
    /// 비어 있으면 <see cref="Default"/> 하나만 있는 것으로 본다.
    /// </summary>
    public ImmutableArray<string> Preferred { get; init; } = [];

    /// <summary>
    /// 티어별 페일오버 체인 (C-01). 키는 <c>t1</c>·<c>t2</c>.
    ///
    /// <b><see cref="Preferred"/> 와 다르다.</b> 저것은 기동 시 하나를 고르는 것이고,
    /// 이것은 <b>런타임에 순서대로 넘어가는 것</b>이다 — 제공사 하나가 죽어도 T2 처리율이 유지된다.
    ///
    /// 체인을 "같은 모델을 다른 경로로" 로 두면 프리픽스 캐시가 제공사별이라 미적중이 나도
    /// 프롬프트 품질은 유지된다.
    /// </summary>
    public ImmutableDictionary<string, ImmutableArray<string>> Chains { get; init; } =
        ImmutableDictionary<string, ImmutableArray<string>>.Empty;

    /// <summary>
    /// 이 티어의 체인. 없으면 <paramref name="fallbackId"/> 하나짜리 체인이다.
    ///
    /// <b>키가 없는 엔진은 뺀다</b> — 시도해 봐야 인증 오류로 실패하고, 그 실패가
    /// 브레이커를 열어 뒤 엔진까지 늦춘다.
    /// </summary>
    /// <param name="tier"><c>t1</c> 또는 <c>t2</c>.</param>
    /// <param name="fallbackId">체인이 없을 때 쓸 엔진 id. null 이면 <see cref="Default"/>.</param>
    public ImmutableArray<LlmEngineOptions> Chain(string tier, string? fallbackId = null)
    {
        ArgumentNullException.ThrowIfNull(tier);

        var chosen = ImmutableArray.CreateBuilder<LlmEngineOptions>();

        if (Chains.TryGetValue(tier, out ImmutableArray<string> ids) && !ids.IsDefaultOrEmpty)
        {
            foreach (string id in ids)
            {
                foreach (LlmEngineOptions engine in Engines)
                {
                    if (string.Equals(engine.Id, id, StringComparison.Ordinal)
                        && ChatClientFactory.IsAvailable(engine))
                    {
                        chosen.Add(engine);
                        break;
                    }
                }
            }
        }

        if (chosen.Count == 0)
        {
            LlmEngineOptions single = Engine(fallbackId);

            if (ChatClientFactory.IsAvailable(single))
            {
                chosen.Add(single);
            }
        }

        return chosen.ToImmutable();
    }

    /// <summary>id 로 엔진을 고른다. null 이면 <see cref="Default"/>.</summary>
    public LlmEngineOptions Engine(string? id = null)
    {
        string wanted = id ?? Default;

        foreach (LlmEngineOptions engine in Engines)
        {
            if (string.Equals(engine.Id, wanted, StringComparison.Ordinal))
            {
                return engine;
            }
        }

        throw new InvalidDataException(
            $"'{wanted}' 엔진이 {FileName} 에 없다. 있는 것: {string.Join(", ", Engines.Select(e => e.Id))}");
    }

    /// <summary>
    /// 지금 이 기계에서 <b>실제로 쓸 수 있는</b> 엔진. <c>preferred</c> 순서를 따르고,
    /// 키가 없는 것은 건너뛴다.
    ///
    /// <b>"어느 제공사를 먼저 쓸지" 를 코드가 아니라 설정이 정하게 한다.</b>
    /// 키가 있느냐 없느냐로 사람이 매번 <c>--model</c> 을 바꿔 주면 회차마다 엔진이 달라지고,
    /// 그러면 실측치를 나란히 놓을 수 없다.
    /// </summary>
    /// <returns>쓸 수 있는 첫 엔진. 전부 못 쓰면 <see cref="Default"/> (실패는 호출 시점에 난다).</returns>
    public LlmEngineOptions PreferredEngine()
    {
        foreach (string id in Preferred)
        {
            foreach (LlmEngineOptions engine in Engines)
            {
                if (string.Equals(engine.Id, id, StringComparison.Ordinal) && ChatClientFactory.IsAvailable(engine))
                {
                    return engine;
                }
            }
        }

        return Engine();
    }

    /// <summary>파일에서 읽는다.</summary>
    public static LlmOptions Load(string path)
    {
        LlmOptionsDto? dto = JsonSerializer.Deserialize(
            File.ReadAllText(path), LlmJsonContext.Default.LlmOptionsDto);

        if (dto?.Engines is null || dto.Engines.Length == 0)
        {
            throw new InvalidDataException($"{path} 에서 엔진을 하나도 읽지 못했다.");
        }

        string localPath = LocalPathFor(path);
        LlmLocalDto? local = File.Exists(localPath)
            ? JsonSerializer.Deserialize(File.ReadAllText(localPath), LlmJsonContext.Default.LlmLocalDto)
            : null;
        var engines = dto.Engines.ToList();
        if (local?.Engines is { } additions)
        {
            foreach (LlmEngineDto engine in additions)
            {
                int index = engines.FindIndex(existing => string.Equals(existing.Id, engine.Id, StringComparison.Ordinal));
                if (index >= 0) engines[index] = engine;
                else engines.Add(engine);
            }
        }

        return new LlmOptions
        {
            Default = local?.Default ?? dto.Default,
            Preferred = (local?.Preferred ?? dto.Preferred) is { } preferred ? [.. preferred] : [],
            Chains = (local?.Chains ?? dto.Chains) is not { } chains
                ? ImmutableDictionary<string, ImmutableArray<string>>.Empty
                : chains.ToImmutableDictionary(
                    pair => pair.Key,
                    pair => ImmutableArray.Create(pair.Value),
                    StringComparer.OrdinalIgnoreCase),
            Engines = [.. engines.Select(e => e.ToOptions())],
        };
    }

    /// <summary>
    /// 개인 설정의 자리. 설정 파일 바로 옆이고, 거기 없으면 <see cref="ConfigFolder"/> 의 위 폴더다.
    /// v1 은 저장소 최상위에 두었다. 이 파일은 저장소에 없으므로 올려받을 때 같이 옮겨지지 않는다 —
    /// 못 본 척하면 로컬로 돌려 둔 체인이 말없이 저장소의 외부 엔진으로 돌아간다.
    /// </summary>
    private static string LocalPathFor(string path)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        string beside = Path.Combine(folder, LocalFileName);

        return !File.Exists(beside)
            && string.Equals(Path.GetFileName(folder), ConfigFolder, StringComparison.OrdinalIgnoreCase)
            && Path.GetDirectoryName(folder) is { } above
                ? Path.Combine(above, LocalFileName)
                : beside;
    }

    /// <summary>
    /// 실행 위치에서 위로 올라가며 <c>appsettings.Llm.json</c> 을 찾는다. 단계마다 <see cref="ConfigFolder"/> 도 본다.
    /// 호스트·프리베이크 도구·테스트가 같은 파일 하나를 본다 — 사본이 생기면 어느 쪽이 진짜인지 알 수 없다.
    /// </summary>
    public static LlmOptions LoadDefault(string? startDirectory = null)
    {
        var directory = new DirectoryInfo(startDirectory ?? AppContext.BaseDirectory);

        while (directory is not null)
        {
            string candidate = Path.Combine(directory.FullName, FileName);

            if (File.Exists(candidate))
            {
                return Load(candidate);
            }

            candidate = Path.Combine(directory.FullName, ConfigFolder, FileName);

            if (File.Exists(candidate))
            {
                return Load(candidate);
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException($"{FileName} 을 찾지 못했다.", FileName);
    }

    // --- JSON DTO. 소스 생성기로 직렬화한다. ---

    internal sealed record LlmOptionsDto(
        string Default,
        string[]? Preferred,
        LlmEngineDto[] Engines,
        Dictionary<string, string[]>? Chains = null);

    internal sealed record LlmLocalDto(
        string? Default,
        string[]? Preferred,
        LlmEngineDto[]? Engines,
        Dictionary<string, string[]>? Chains);

    internal sealed record LlmEngineDto(
        string Id,
        string Kind,
        string Model,
        string Endpoint,
        string? ApiKeyEnv,
        double InputUsdPerMTok,
        double CachedInputUsdPerMTok,
        double OutputUsdPerMTok,
        string? SuffixTag,
        float? Temperature,
        int? MaxOutputTokens,
        bool ForceJsonSchema,
        int? TimeoutSeconds,
        string? ModelSha256 = null)
    {
        public LlmEngineOptions ToOptions() => new(
            Id,
            Enum.TryParse(Kind, ignoreCase: true, out LlmEngineKind kind)
                ? kind
                : throw new InvalidDataException($"{LlmOptions.FileName}: '{Kind}' 엔진 종류를 모른다 ({Id})."),
            Model,
            Endpoint,
            ApiKeyEnv,
            InputUsdPerMTok,
            CachedInputUsdPerMTok,
            OutputUsdPerMTok,
            SuffixTag ?? string.Empty,
            Temperature ?? 0.4f,
            MaxOutputTokens ?? 1024,
            ForceJsonSchema,
            TimeoutSeconds ?? 600,
            ModelSha256 ?? string.Empty);
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(LlmOptions.LlmOptionsDto))]
[JsonSerializable(typeof(LlmOptions.LlmLocalDto))]
internal sealed partial class LlmJsonContext : JsonSerializerContext;

/// <summary>
/// 로컬(dotLLM · llama.cpp)과 외부를 <b>같은 <see cref="IChatClient"/> 코드 경로</b>로 부른다.
/// docs/10 §2 T0-2 · AGENTS.md §2.7.
///
/// 제공사 SDK(<c>OpenAI</c>)를 아는 곳은 이 파일 하나뿐이다 —
/// <c>Npc.Llm</c> 밖에서 제공사 SDK 를 직접 부르면 티어 라우팅(W9)이 성립하지 않는다.
/// </summary>
public static class ChatClientFactory
{
    /// <summary>엔진 설정에서 클라이언트를 만든다.</summary>
    public static IChatClient Create(LlmEngineOptions engine)
    {
        ArgumentNullException.ThrowIfNull(engine);

        string key = ApiKeyOf(engine);

        var options = new OpenAIClientOptions
        {
            Endpoint = new Uri(engine.Endpoint),
            // 429 를 그대로 보고 싶다. 재시도는 호출부(AIMD)가 정한다 — SDK 가 조용히 삼키면
            // T2-19 의 "429 최초 발생 동시성" 실측이 통째로 무의미해진다.
            RetryPolicy = new ClientRetryPolicy(maxRetries: 0),
            NetworkTimeout = TimeSpan.FromSeconds(engine.TimeoutSeconds),
        };

        return new OpenAIClient(new ApiKeyCredential(key), options)
            .GetChatClient(engine.Model)
            .AsIChatClient();
    }

    /// <summary>
    /// 이 엔진이 쓸 수 있는가 — API 키 환경변수가 필요 없거나, 필요한데 채워져 있으면 참.
    /// 키가 없는 엔진을 목록에서 걸러낼 때 쓴다. <see cref="Create"/> 를 try/catch 로 감싸지 않게 한다.
    /// </summary>
    public static bool IsAvailable(LlmEngineOptions engine)
    {
        ArgumentNullException.ThrowIfNull(engine);

        return engine.ApiKeyEnv is null
            || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(engine.ApiKeyEnv));
    }

    /// <summary>
    /// 키를 읽는다. 비어 있으면 <b>여기서</b> 멈춘다 —
    /// 그대로 넘기면 SDK 가 "Value cannot be an empty string. (Parameter 'key')" 를 던져
    /// 어느 환경변수가 비었는지 알 수 없다.
    /// </summary>
    private static string ApiKeyOf(LlmEngineOptions engine)
    {
        if (engine.ApiKeyEnv is null)
        {
            return "not-needed";
        }

        string? key = Environment.GetEnvironmentVariable(engine.ApiKeyEnv);

        return string.IsNullOrEmpty(key)
            ? throw new InvalidOperationException(
                $"'{engine.Id}' 엔진에 필요한 환경변수 {engine.ApiKeyEnv} 가 비어 있다.")
            : key;
    }

    /// <summary>프리픽스(system) + 서픽스(user) 2메시지. 엔진 꼬리표는 서픽스 끝에만 붙는다.</summary>
    public static List<ChatMessage> BuildMessages(LlmEngineOptions engine, string prefix, string suffix)
    {
        ArgumentNullException.ThrowIfNull(engine);

        return
        [
            new ChatMessage(ChatRole.System, prefix),
            new ChatMessage(ChatRole.User, suffix + engine.SuffixTag),
        ];
    }

    /// <summary>이 시도의 호출 옵션. 재시도는 temperature 를 올린다 (docs/12 §6).</summary>
    public static ChatOptions BuildChatOptions(LlmEngineOptions engine, SchemaProvider schema, int attempt)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(schema);

        var options = new ChatOptions
        {
            Temperature = engine.Temperature + (0.2f * Math.Max(0, attempt - 1)),
            MaxOutputTokens = engine.MaxOutputTokens,
        };

        if (engine.ForceJsonSchema)
        {
            options.ResponseFormat = ChatResponseFormat.ForJsonSchema(
                JsonDocument.Parse(schema.PlanSchemaJson).RootElement, "NpcPlan");
        }

        return options;
    }

    /// <summary>
    /// (prompt, cached, completion) 토큰 수를 꺼낸다.
    ///
    /// 캐시 적중 토큰은 제공사마다 이름이 달라 세 곳을 순서대로 본다.
    /// <b>dotLLM 0.1.0-preview.3 은 항상 0 을 보고한다</b> (W1_env.md §4.4) —
    /// 로컬 엔진의 캐시 판정은 토큰이 아니라 prefill 시간 감소로 한다.
    /// </summary>
    public static (long Prompt, long Cached, long Completion) ReadUsage(ChatResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);

        UsageDetails? usage = response.Usage;
        long prompt = usage?.InputTokenCount ?? 0;
        long completion = usage?.OutputTokenCount ?? 0;
        long cached = 0;

        // (1) M.E.AI 가 매핑해 주는 추가 카운트 — OpenAI 호환 서버는 대개 여기에 들어온다.
        if (usage?.AdditionalCounts is { Count: > 0 } counts)
        {
            foreach (KeyValuePair<string, long> entry in counts)
            {
                if (entry.Key.Contains("cached", StringComparison.OrdinalIgnoreCase))
                {
                    cached = entry.Value;
                    break;
                }
            }
        }

        // (2) OpenAI SDK 원시 객체.
        if (cached == 0 && response.RawRepresentation is OpenAI.Chat.ChatCompletion completionRaw)
        {
            cached = completionRaw.Usage?.InputTokenDetails?.CachedTokenCount ?? 0;
        }

        // (3) 그래도 0 이면 원시 JSON 에서 prompt_tokens_details.cached_tokens 를 긁는다.
        if (cached == 0)
        {
            cached = ScrapeCachedTokens(response.RawRepresentation);
        }

        return (prompt, cached, completion);
    }

    /// <summary>
    /// 사용량을 읽는다. <b>제공사가 적어 주지 않았으면 우리가 센다</b> — 0 으로 두면 캡이 영영 차지 않는다.
    /// 캐시 할인은 없다고 본다.
    /// </summary>
    /// <param name="response">받은 답.</param>
    /// <param name="asked">보낸 메시지.</param>
    public static (long Prompt, long Cached, long Completion) ReadUsage(ChatResponse response, IEnumerable<ChatMessage> asked)
    {
        ArgumentNullException.ThrowIfNull(asked);

        (long prompt, long cached, long completion) = ReadUsage(response);

        return prompt + completion > 0
            ? (prompt, cached, completion)
            : (asked.Sum(m => (long)PromptPrefix.CountTokens(m.Text)), 0, PromptPrefix.CountTokens(response.Text));
    }

    private static long ScrapeCachedTokens(object? raw)
    {
        string? json = raw switch
        {
            BinaryData data => data.ToString(),
            JsonElement element => element.GetRawText(),
            string text => text,
            _ => null,
        };

        if (json is null)
        {
            return 0;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);

            if (document.RootElement.TryGetProperty("usage", out JsonElement usage)
                && usage.TryGetProperty("prompt_tokens_details", out JsonElement details)
                && details.TryGetProperty("cached_tokens", out JsonElement cached))
            {
                return cached.GetInt64();
            }
        }
        catch (JsonException)
        {
            // 원시 표현이 JSON 이 아닐 수 있다. 캐시 토큰을 모르는 것은 실패가 아니다.
        }

        return 0;
    }
}
