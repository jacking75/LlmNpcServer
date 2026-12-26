using Microsoft.Extensions.AI;
using Npc.Llm;
using Npc.MasterData;

namespace Npc.Tests.Llm;

/// <summary>T2-08 — IChatClient 생성. docs/10 §2 T0-2 · AGENTS.md §2.7.</summary>
public sealed class ChatClientFactoryTests
{
    private static readonly LlmOptions s_options = LlmOptions.Load(TestPaths.At(LlmOptions.ConfigFolder, LlmOptions.FileName));

    [Fact]
    public void LocalConfiguration_OverridesAndAddsEnginesAndChain()
    {
        string directory = Path.Combine(Path.GetTempPath(), "npc-llm-merge-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string configPath = Path.Combine(directory, LlmOptions.FileName);
            File.Copy(TestPaths.At(LlmOptions.ConfigFolder, LlmOptions.FileName), configPath);
            File.WriteAllText(Path.Combine(directory, LlmOptions.LocalFileName), """
                {
                  "preferred": ["ollama-qwen3-8b"],
                  "chains": { "t1": ["ollama-qwen3-8b"] },
                  "engines": [
                    { "id": "ollama-qwen3-8b", "kind": "LlamaCpp", "model": "custom:8b",
                      "endpoint": "http://localhost:11434/v1", "api_key_env": null,
                      "input_usd_per_m_tok": 0, "cached_input_usd_per_m_tok": 0,
                      "output_usd_per_m_tok": 0, "suffix_tag": "", "temperature": 0.4,
                      "max_output_tokens": 1024, "force_json_schema": false, "timeout_seconds": 900 },
                    { "id": "my-local", "kind": "LlamaCpp", "model": "my-model",
                      "endpoint": "http://localhost:1234/v1", "api_key_env": null,
                      "input_usd_per_m_tok": 0, "cached_input_usd_per_m_tok": 0,
                      "output_usd_per_m_tok": 0, "suffix_tag": "", "temperature": 0.4,
                      "max_output_tokens": 1024, "force_json_schema": false, "timeout_seconds": 900 }
                  ]
                }
                """);
            LlmOptions merged = LlmOptions.Load(configPath);
            Assert.Equal("custom:8b", merged.Engine("ollama-qwen3-8b").Model);
            Assert.Equal("my-model", merged.Engine("my-local").Model);
            Assert.Equal("ollama-qwen3-8b", merged.PreferredEngine().Id);
            Assert.Equal("ollama-qwen3-8b", Assert.Single(merged.Chain("t1")).Id);
            Assert.Equal(s_options.Engines.Length + 1, merged.Engines.Length);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Options_LoadEveryEngineFromConfiguration()
    {
        Assert.NotEmpty(s_options.Engines);
        Assert.Contains(s_options.Engines, e => e.Kind == LlmEngineKind.DotLlm);
        Assert.Contains(s_options.Engines, e => e.Kind == LlmEngineKind.LlamaCpp);
        Assert.Contains(s_options.Engines, e => e.Kind == LlmEngineKind.External);

        // 기본 엔진이 목록에 있어야 한다.
        Assert.NotNull(s_options.Engine());
    }

    [Fact]
    public void Options_SwitchLocalToExternalByConfigurationOnly()
    {
        // 같은 코드 경로가 로컬·외부를 다 만든다. 코드에 제공사 이름이 나오지 않는다.
        //
        // 키가 없는 외부 엔진까지 만들라고 요구하면 이 테스트가 기계의 환경변수에 매인다.
        // 대신 두 갈래를 다 단언한다 — 있으면 만들어지고, 없으면 어느 환경변수가 비었는지 말한다.
        foreach (LlmEngineOptions engine in s_options.Engines)
        {
            if (!ChatClientFactory.IsAvailable(engine))
            {
                var missing = Assert.Throws<InvalidOperationException>(() => ChatClientFactory.Create(engine));

                Assert.Contains(engine.ApiKeyEnv!, missing.Message, StringComparison.Ordinal);
                continue;
            }

            using IChatClient client = ChatClientFactory.Create(engine);

            Assert.NotNull(client);
        }

        // 로컬 엔진은 키가 필요 없으므로 어느 기계에서든 만들어져야 한다.
        Assert.All(
            s_options.Engines.Where(e => e.IsLocal),
            e => Assert.True(ChatClientFactory.IsAvailable(e), e.Id));

        Assert.True(s_options.Engine("dotllm-qwen2.5-7b").IsLocal);
        Assert.False(s_options.Engine("gemini-3.1-flash-lite").IsLocal);
    }

    [Fact]
    public void Options_KeepApiKeysOutOfTheFile()
    {
        string text = File.ReadAllText(TestPaths.At(LlmOptions.ConfigFolder, LlmOptions.FileName));

        // 설정 파일에는 환경변수 "이름"만 있어야 한다.
        Assert.Contains("GEMINI_API_KEY", text, StringComparison.Ordinal);
        Assert.DoesNotContain("AIza", text, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Options_DoNotForceJsonSchemaByDefault()
    {
        // W1(T0-09): 강제 디코딩은 유효 JSON 99/100 인데 어휘 검증 통과가 0 이었다.
        Assert.All(s_options.Engines, e => Assert.False(e.ForceJsonSchema));
    }

    [Fact]
    public void Options_UnknownEngineThrows() =>
        Assert.Throws<InvalidDataException>(() => s_options.Engine("no-such-engine"));

    [Fact]
    public void Engine_CostUsesCachedRateForCachedTokens()
    {
        LlmEngineOptions engine = s_options.Engine("gemini-3.1-flash-lite");

        // 12,000 입력 중 11,000 이 캐시 적중, 출력 400.
        double cost = engine.CostUsd(12_000, 11_000, 400);
        double expected = ((1_000 * 0.10) + (11_000 * 0.025) + (400 * 0.40)) / 1_000_000d;

        Assert.Equal(expected, cost, 12);

        // 로컬은 언제나 0 이다.
        Assert.Equal(0, s_options.Engine("dotllm-phi4-mini").CostUsd(12_000, 0, 400));
    }

    [Fact]
    public void Usage_ExposesCachedTokensFromAdditionalCounts()
    {
        var response = new ChatResponse(new ChatMessage(ChatRole.Assistant, "{}"))
        {
            Usage = new UsageDetails
            {
                InputTokenCount = 12_000,
                OutputTokenCount = 400,
                AdditionalCounts = new AdditionalPropertiesDictionary<long> { ["cached_tokens"] = 11_000 },
            },
        };

        Assert.Equal((12_000, 11_000, 400), ChatClientFactory.ReadUsage(response));
    }

    [Fact]
    public void Usage_ScrapesCachedTokensFromRawJson()
    {
        // dotLLM 처럼 AdditionalCounts 를 안 채우는 서버 대비 경로 (W1_env.md §4.4).
        var response = new ChatResponse(new ChatMessage(ChatRole.Assistant, "{}"))
        {
            Usage = new UsageDetails { InputTokenCount = 4_400, OutputTokenCount = 210 },
            RawRepresentation = BinaryData.FromString(
                """{"usage":{"prompt_tokens":4400,"prompt_tokens_details":{"cached_tokens":4079}}}"""),
        };

        Assert.Equal((4_400, 4_079, 210), ChatClientFactory.ReadUsage(response));
    }

    [Fact]
    public void Usage_ReturnsZeroCachedWhenServerDoesNotReport()
    {
        var response = new ChatResponse(new ChatMessage(ChatRole.Assistant, "{}"))
        {
            Usage = new UsageDetails { InputTokenCount = 4_400, OutputTokenCount = 210 },
        };

        Assert.Equal((4_400, 0, 210), ChatClientFactory.ReadUsage(response));
    }

    [Fact]
    public void Messages_PutEngineTagOnSuffixOnly()
    {
        LlmEngineOptions engine = s_options.Engine("llamacpp-qwen3-8b");

        Assert.Equal(" /no_think", engine.SuffixTag);

        List<ChatMessage> messages = ChatClientFactory.BuildMessages(engine, "PREFIX", "SUFFIX");

        Assert.Equal(2, messages.Count);
        Assert.Equal(ChatRole.System, messages[0].Role);
        Assert.Equal("PREFIX", messages[0].Text);
        Assert.Equal("SUFFIX /no_think", messages[1].Text);
    }

    [Fact]
    public void ChatOptions_RaiseTemperatureOnRetry()
    {
        MasterDataSet data = MasterDataLoader.Load(TestPaths.MasterData);
        SchemaProvider schema = SchemaProvider.Build(data);
        LlmEngineOptions engine = s_options.Engine("gemini-3.1-flash-lite");

        // docs/12 §6 — 시도 1은 0.4, 시도 2는 0.6.
        Assert.Equal(0.4f, ChatClientFactory.BuildChatOptions(engine, schema, 1).Temperature);
        Assert.Equal(0.6f, ChatClientFactory.BuildChatOptions(engine, schema, 2).Temperature);

        Assert.Null(ChatClientFactory.BuildChatOptions(engine, schema, 1).ResponseFormat);
        Assert.NotNull(ChatClientFactory
            .BuildChatOptions(engine with { ForceJsonSchema = true }, schema, 1).ResponseFormat);
    }

    [Fact]
    public void Options_LoadDefaultFindsTheFileByWalkingUp()
    {
        LlmOptions found = LlmOptions.LoadDefault(TestPaths.At("tests", "Npc.Tests"));

        Assert.Equal(s_options.Default, found.Default);
        Assert.Equal(s_options.Engines.Length, found.Engines.Length);
    }

    /// <summary>
    /// 배포 zip 은 설정을 <c>config/</c> 가 아니라 최상위에 둔다 (<c>tools/publish.ps1</c>).
    /// 저장소 배치만 찾게 되면 배포판에서만 LLM 티어가 조용히 꺼진다.
    /// </summary>
    [Fact]
    public void Options_LoadDefaultFindsThePackageLayout()
    {
        string package = Path.Combine(Path.GetTempPath(), "npc-llm-package-" + Guid.NewGuid().ToString("N"));
        string executables = Path.Combine(package, "bin", "host");
        Directory.CreateDirectory(executables);
        try
        {
            File.Copy(
                TestPaths.At(LlmOptions.ConfigFolder, LlmOptions.FileName),
                Path.Combine(package, LlmOptions.FileName));

            Assert.Equal(s_options.Default, LlmOptions.LoadDefault(executables).Default);
        }
        finally
        {
            Directory.Delete(package, recursive: true);
        }
    }

    /// <summary>
    /// v1 은 개인 설정을 저장소 최상위에 두었다. 설정 파일이 <c>config/</c> 로 옮겨 간 뒤 그 파일을 말없이
    /// 읽지 않아, 로컬로 돌려 둔 체인이 저장소의 외부 엔진으로 돌아갔다. 둘 다 있으면 바로 옆의 것이 이긴다.
    /// </summary>
    [Fact]
    public void LocalConfiguration_LeftAtTheRootIsStillRead()
    {
        string root = Path.Combine(Path.GetTempPath(), "npc-llm-root-" + Guid.NewGuid().ToString("N"));
        string config = Path.Combine(root, LlmOptions.ConfigFolder);
        Directory.CreateDirectory(config);
        try
        {
            File.Copy(TestPaths.At(LlmOptions.ConfigFolder, LlmOptions.FileName), Path.Combine(config, LlmOptions.FileName));
            File.WriteAllText(Path.Combine(root, LlmOptions.LocalFileName), """{ "chains": { "t2": ["llamacpp-gemma3-4b"] } }""");
            Assert.Equal("llamacpp-gemma3-4b", Assert.Single(LlmOptions.LoadDefault(root).Chain("t2")).Id);

            File.WriteAllText(Path.Combine(config, LlmOptions.LocalFileName), """{ "chains": { "t2": ["llamacpp-qwen3-8b"] } }""");
            Assert.Equal("llamacpp-qwen3-8b", Assert.Single(LlmOptions.LoadDefault(root).Chain("t2")).Id);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// 제공사 우선순위가 설정에 있고, 그 순서대로 <b>키가 있는 첫 엔진</b>이 골라진다.
    ///
    /// 사용자 지시는 "Poe 를 우선" 이다. 그것을 회차마다 사람이 <c>--model</c> 로
    /// 넣어 주면 키가 있는 날과 없는 날의 엔진이 달라져 실측치를 나란히 못 놓는다.
    /// 설정이 정하게 하고, 키가 없으면 조용히 다음으로 내려간다.
    /// </summary>
    [Fact]
    public void Options_PreferPoeThenOpenRouter()
    {
        Assert.NotEmpty(s_options.Preferred);
        Assert.Equal("poe-gemini-2.5-flash-lite", s_options.Preferred[0]);

        // 우선순위에 적힌 id 는 전부 실재해야 한다 — 오타는 조용히 건너뛰어진다.
        foreach (string id in s_options.Preferred)
        {
            Assert.Contains(s_options.Engines, e => string.Equals(e.Id, id, StringComparison.Ordinal));
        }

        LlmEngineOptions chosen = s_options.PreferredEngine();

        // 골라진 것은 반드시 쓸 수 있어야 하거나, 아무것도 못 쓸 때의 기본값이다.
        Assert.True(
            ChatClientFactory.IsAvailable(chosen) || chosen.Id == s_options.Engine().Id,
            chosen.Id);

        // 앞선 후보 중 키가 있는 것이 있었다면 그것이 골라졌어야 한다.
        foreach (string id in s_options.Preferred)
        {
            LlmEngineOptions candidate = s_options.Engine(id);

            if (ChatClientFactory.IsAvailable(candidate))
            {
                Assert.Equal(candidate.Id, chosen.Id);
                break;
            }
        }
    }
}
