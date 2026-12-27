using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Npc.WorldSpec.Diagnostics;
using Npc.WorldSpec.Spec;

namespace Npc.WorldSpec.Compile;

/// <summary>
/// 경제 선언 → 독립 세계의 규칙 <c>world.sim.json</c> (<c>npc.world.sim/1</c>, <c>docs/index.html#manual-design</c> §10.2).
///
/// <b>빠진 규칙을 지어내지 않는다.</b> 처음 재고와 돈, 들어오는 길, 값이 없으면 어디에 무엇을 적을지 말하고 멈춘다.
/// 채워 넣은 경제는 며칠 뒤에 조용히 마르고, 그때는 무엇이 빠졌는지 알 수 없다.
/// </summary>
internal sealed class EconomyCompiler
{
    /// <summary>형식 이름. 읽는 쪽(<c>Npc.World.WorldDefinition.Schema</c>)과 같아야 한다.</summary>
    public const string SchemaName = "npc.world.sim/1";

    /// <summary>원장에 올릴 수 있는 재화의 수. 통화를 합친 것이다.</summary>
    public const int MaxGoods = 64;

    private const string Example = "본보기는 `npc world init <폴더> --preset village-economy` 다.";

    private readonly WorldSource _source;
    private readonly WorldSpecDocument _doc;
    private readonly EconomySpec _economy;
    private readonly DiagnosticBag _bag;
    private readonly PlaceSpec[] _places;
    private readonly ImmutableArray<ResolvedRecipe> _recipes;
    private readonly HashSet<string> _items;
    private readonly HashSet<string> _goods = new(StringComparer.Ordinal);
    private readonly List<ResolvedRecipe> _tracked = [];

    private EconomyCompiler(WorldSource source, EconomySpec economy, ImmutableArray<ResolvedRecipe> recipes, DiagnosticBag bag)
    {
        _source = source;
        _doc = source.Document;
        _economy = economy;
        _bag = bag;
        _places = [.. _doc.Regions.SelectMany(r => r.Places)];
        _recipes = recipes;
        _items = [.. _doc.Items.Select(i => i.Id)];
    }

    /// <summary>옮긴다. 경제를 켜지 않았거나 규칙이 틀렸으면 null 이고 틀린 이유는 <paramref name="bag"/> 에 있다.</summary>
    /// <param name="source">원천.</param>
    /// <param name="recipes">결과 아이템을 푼 레시피. 풀지 못한 것은 이미 진단에 있다.</param>
    /// <param name="bag">진단.</param>
    public static JsonObject? Compile(WorldSource source, ImmutableArray<ResolvedRecipe> recipes, DiagnosticBag bag)
    {
        SimulationSpec simulation = source.Document.Simulation;

        if (!simulation.Economy)
        {
            if (source.Document.Economy is not null)
            {
                bag.Warn("W412", "/economy", "경제가 꺼져 있어 이 규칙은 쓰이지 않는다.",
                    "`simulation.economy` 를 `true` 로 한다. 잠시 꺼 둔 것이면 그대로 둔다.", source.LineOf("/economy"));
            }

            foreach ((bool on, string name, string what) in new[]
            {
                (simulation.Social, "social", "사이는 거래와 나눔과 대화에서 생긴다"),
                (simulation.History, "history", "역사는 원장에 남은 일의 색인이다"),
            })
            {
                if (on)
                {
                    bag.Error("W412", $"/simulation/{name}", $"`simulation.{name}` 만 켤 수 없다. {what}.",
                        $"`simulation.economy` 를 켜고 `economy` 에 규칙을 적거나, `simulation.{name}` 에 `false` 를 적는다. {Example}",
                        source.LineOf($"/simulation/{name}"));
                }
            }

            return null;
        }

        if (simulation.Mode is "embedded" or "sidecar")
        {
            bag.Error("W412", "/simulation/mode",
                $"`{simulation.Mode}` 에서는 재고와 거래를 연결한 게임이 정한다. 세계의 경제와 같이 켤 수 없다.",
                "`simulation.mode` 를 `standalone` 으로 하거나 지운다. 게임이 재고를 갖고 있으면 `simulation.economy` 를 `false` 로 한다.",
                source.LineOf("/simulation/mode"));
        }

        if (source.Document.Economy is not { } economy)
        {
            bag.Error("W412", "/simulation/economy", "경제를 켰는데 규칙이 없다.",
                "`economy` 에 돈으로 쓸 아이템(`currency`), 처음 재고와 돈(`accounts`), 물건이 들어오는 자리(`sources`), "
                + $"값(`markets`)을 적는다. {Example}",
                source.LineOf("/simulation/economy"));
            return null;
        }

        int before = Errors(bag);
        var compiler = new EconomyCompiler(source, economy, recipes, bag);
        compiler.Check();

        return Errors(bag) == before ? compiler.Render() : null;
    }

    private static int Errors(DiagnosticBag bag) => bag.Items.Count(d => d.Severity == DiagnosticSeverity.Error);

    // ---------------------------------------------------------------- 검사

    private void Check()
    {
        RequireItem(_economy.Currency, "/economy/currency");
        CheckAccounts();
        CheckSources();
        CheckRecipes();
        CheckMarkets();
        CheckTraders();
        CheckRoutes();
        CheckTransfers();
        CheckFidelity();

        if (_economy.Social is not null && !_doc.Simulation.Social)
        {
            _bag.Warn("W412", "/economy/social", "관계가 꺼져 있어 이 규칙은 쓰이지 않는다.",
                "`simulation.social` 을 `true` 로 한다. 잠시 꺼 둔 것이면 그대로 둔다.", _source.LineOf("/economy/social"));
        }

        for (int s = 0; s < _economy.Substitutes.Length; s++)
        {
            for (int i = 0; i < _economy.Substitutes[s].Length; i++)
            {
                Track(_economy.Substitutes[s][i], $"/economy/substitutes/{s}/{i}");
            }
        }

        if (_goods.Count + 1 > MaxGoods)
        {
            Error("W414", "/economy", $"재고를 따지는 아이템이 {_goods.Count}개다. 돈까지 합쳐 {MaxGoods}개까지다.",
                "덜 중요한 아이템을 `economy` 에서 뺀다. 이름이 나오지 않은 아이템은 재고를 따지지 않는다.");
        }

        CheckSupply();
    }

    private void CheckAccounts()
    {
        var owners = new Dictionary<string, string>(StringComparer.Ordinal);

        for (int a = 0; a < _economy.Accounts.Length; a++)
        {
            AccountSpec account = _economy.Accounts[a];
            string at = $"/economy/accounts/{a}";

            if (account.Coins is null && account.Role is "market" or "treasury")
            {
                Error("W412", at, $"계정 '{account.Id}' 에 처음 돈(`coins`)이 없다.",
                    "`coins` 를 적는다. 정말 빈손으로 시작하면 0 이라고 적는다 — 돈이 없는 시장은 아무것도 사들이지 못한다.");
            }

            if (account.Stock is null && account.Role is "market" or "workshop")
            {
                Error("W412", at, $"계정 '{account.Id}' 에 처음 재고(`stock`)가 없다.",
                    "`stock` 에 아이템과 개수를 적는다. 정말 비었으면 `{}` 라고 적는다.");
            }

            if (account.Places.IsEmpty && account.Role != "treasury")
            {
                Error("W412", at, $"계정 '{account.Id}' 이 맡는 장소(`places`)가 없다.",
                    "NPC 는 그 장소에 서서 사고팔고 재료를 꺼낸다. 장소의 이름이나 `type` 을 적는다.");
            }

            if (account.Role == "market" && !_economy.Markets.Any(m => m.Account == account.Id))
            {
                Error("W412", at, $"시장 '{account.Id}' 에 값이 없다.",
                    $"`markets` 에 `account` 가 `{account.Id}` 인 항목을 더하고 물건마다 `basePrice` 와 `targetStock` 을 적는다.");
            }

            foreach ((PlaceSpec place, string pointer) in PlacesOf(account.Places, $"{at}/places"))
            {
                if (!owners.TryAdd(place.Id, account.Id))
                {
                    Error("W414", pointer, $"장소 '{place.Id}' 을 계정 '{owners[place.Id]}' 과 '{account.Id}' 이 함께 맡는다.",
                        "한 장소는 한 계정만 맡는다. 거기서 산 것이 어느 재고에서 나가는지 정해져야 한다.");
                }
            }

            foreach (string item in account.Stock?.Keys ?? [])
            {
                Track(item, $"{at}/stock/{item}");
            }

            long stocked = account.Stock?.Values.Sum(v => (long)v) ?? 0;

            if (stocked > account.Capacity)
            {
                Error("W414", $"{at}/capacity", $"처음 재고 {stocked} 이 `capacity` {account.Capacity} 를 넘는다.",
                    "`capacity` 를 늘리거나 `stock` 을 줄인다.");
            }
        }
    }

    private void CheckSources()
    {
        var taken = new Dictionary<(string, string), string>();

        for (int s = 0; s < _economy.Sources.Length; s++)
        {
            SupplySpec source = _economy.Sources[s];
            string at = $"/economy/sources/{s}";
            Track(source.Item, $"{at}/item");

            foreach ((PlaceSpec place, string pointer) in PlacesOf(source.Places, $"{at}/places"))
            {
                if (!taken.TryAdd((place.Id, source.Item), source.Id))
                {
                    Error("W414", pointer,
                        $"장소 '{place.Id}' 의 '{source.Item}' 을 공급원 '{taken[(place.Id, source.Item)]}' 과 '{source.Id}' 이 함께 낸다.",
                        "둘을 합치거나 장소를 나눈다. 하나만 쓰이고 나머지는 거둘 수 없다.");
                }
            }

            if (source.Stock > source.Max)
            {
                Error("W414", $"{at}/stock", $"처음에 있는 {source.Stock} 이 한도 `max` {source.Max} 를 넘는다.",
                    "`max` 를 늘리거나 `stock` 을 줄인다.");
            }
        }
    }

    private void CheckRecipes()
    {
        for (int r = 0; r < _economy.Recipes.Length; r++)
        {
            string name = _economy.Recipes[r];
            string at = $"/economy/recipes/{r}";

            if (!_doc.Recipes.Any(recipe => recipe.Id == name))
            {
                Unknown("W203", at, "레시피", name, _doc.Recipes.Select(recipe => recipe.Id));
                continue;
            }

            // 선언에는 있는데 풀지 못한 레시피다. 이유는 레시피 쪽 진단이 말했다.
            if (_recipes.FirstOrDefault(recipe => recipe.Spec.Id == name) is not { } resolved)
            {
                continue;
            }

            _tracked.Add(resolved);
            _goods.UnionWith(resolved.Spec.Inputs.Keys.Append(resolved.Output).Where(i => i != _economy.Currency));

            int source = _economy.Sources.ToList().FindIndex(s => s.Item == resolved.Output);

            if (source >= 0)
            {
                Error("W414", $"/economy/sources/{source}/item",
                    $"'{resolved.Output}' 이 공급원 '{_economy.Sources[source].Id}' 과 레시피 '{name}' 양쪽에서 나온다. 레시피가 이겨 공급원은 쓰이지 않는다.",
                    "거두는 물건이면 `economy.recipes` 에서 그 레시피를 빼고, 만드는 물건이면 공급원을 뺀다.");
            }
        }
    }

    private void CheckMarkets()
    {
        var priced = new HashSet<(string, string)>();

        for (int m = 0; m < _economy.Markets.Length; m++)
        {
            MarketSpec market = _economy.Markets[m];
            string at = $"/economy/markets/{m}";

            if (AccountOf(market.Account, $"{at}/account") is { } account && account.Role != "market")
            {
                Error("W414", $"{at}/account", $"계정 '{account.Id}' 은 `{account.Role}` 이라 값을 매기지 않는다.",
                    "`role` 이 `market` 인 계정을 적는다.");
            }

            for (int g = 0; g < market.Goods.Length; g++)
            {
                MarketGoodSpec good = market.Goods[g];
                Track(good.Item, $"{at}/goods/{g}/item");

                if (!priced.Add((market.Account, good.Item)))
                {
                    Error("W414", $"{at}/goods/{g}/item", $"'{market.Account}' 에서 '{good.Item}' 의 값을 두 번 매겼다.",
                        "하나만 남긴다.");
                }

                if (good.MinPrice > good.BasePrice || good.MaxPrice < good.BasePrice)
                {
                    Error("W414", $"{at}/goods/{g}",
                        $"'{good.Item}' 의 값이 `minPrice` ≤ `basePrice` {good.BasePrice} ≤ `maxPrice` 가 아니다.",
                        "하한과 상한이 기준가를 사이에 두게 고친다.");
                }
            }
        }
    }

    private void CheckTraders()
    {
        for (int t = 0; t < _economy.Traders.Length; t++)
        {
            TraderSpec trader = _economy.Traders[t];
            RequireProfession(trader.Profession, $"/economy/traders/{t}/profession");

            for (int s = 0; s < trader.Sells.Length; s++)
            {
                string at = $"/economy/traders/{t}/sells/{s}";

                if (Track(trader.Sells[s], at) && !_economy.Markets.Any(m => m.Goods.Any(g => g.Item == trader.Sells[s])))
                {
                    Error("W412", at, $"'{trader.Sells[s]}' 을 파는데 사 줄 시장이 없다.",
                        "`markets` 의 `goods` 에 그 물건의 `basePrice` 와 `targetStock` 을 적는다.");
                }
            }
        }
    }

    private void CheckRoutes()
    {
        for (int r = 0; r < _economy.Routes.Length; r++)
        {
            RouteSpec route = _economy.Routes[r];
            string at = $"/economy/routes/{r}";

            AccountOf(route.From, $"{at}/from");
            AccountOf(route.To, $"{at}/to");
            Track(route.Item, $"{at}/item");

            if (route.From == route.To)
            {
                Error("W414", $"{at}/to", $"운송로 '{route.Id}' 의 보내는 곳과 받는 곳이 같다.", "서로 다른 두 계정을 적는다.");
            }
        }
    }

    private void CheckTransfers()
    {
        for (int t = 0; t < _economy.Transfers.Length; t++)
        {
            TransferSpec transfer = _economy.Transfers[t];
            string at = $"/economy/transfers/{t}";

            if (transfer.From is null == transfer.FromProfession is null || transfer.To is null == transfer.ToProfession is null)
            {
                Error("W414", at, $"이체 '{transfer.Id}' 의 보내는 쪽과 받는 쪽이 하나씩이 아니다.",
                    "`from` 과 `fromProfession` 가운데 하나, `to` 와 `toProfession` 가운데 하나만 적는다.");
            }
            else if (transfer.From is null && transfer.To is null)
            {
                Error("W414", at, $"이체 '{transfer.Id}' 이 NPC 끼리 돈을 옮긴다.",
                    "한쪽은 계정이어야 한다. NPC 끼리의 돈은 거래로만 오간다.");
            }

            if (transfer.From is { } from)
            {
                AccountOf(from, $"{at}/from");
            }

            if (transfer.To is { } to)
            {
                AccountOf(to, $"{at}/to");
            }

            if (transfer.FromProfession is { } payer)
            {
                RequireProfession(payer, $"{at}/fromProfession");
            }

            if (transfer.ToProfession is { } payee)
            {
                RequireProfession(payee, $"{at}/toProfession");

                if (transfer.Coins is null or 0)
                {
                    Error("W412", at, $"이체 '{transfer.Id}' 에 한 사람 몫(`coins`)이 없다.", "직업에게 줄 때는 `coins` 를 적는다.");
                }
            }
        }
    }

    /// <summary>
    /// 세계가 닫히는가. 따지기로 한 물건마다 들어오는 길이 있어야 하고, 그 물건을 쓰는 레시피도 같이 따져야 한다 —
    /// 빠뜨리면 원장에는 남아 있는 재료가 원장 밖에서 사라진다.
    /// </summary>
    private void CheckSupply()
    {
        foreach (ResolvedRecipe recipe in _recipes.Where(r => !_tracked.Contains(r)))
        {
            if (recipe.Spec.Inputs.Keys.FirstOrDefault(i => _goods.Contains(i) || i == _economy.Currency) is { } input)
            {
                Error("W414", $"/recipes/{_doc.Recipes.IndexOf(recipe.Spec)}/inputs/{input}",
                    $"레시피 '{recipe.Spec.Id}' 이 재고를 따지는 '{input}' 을 쓰는데 `economy.recipes` 에 없다.",
                    $"`economy.recipes` 에 `{recipe.Spec.Id}` 를 더한다. 그러면 그 재료와 결과도 모두 재고를 따진다.");
            }
        }

        foreach (string good in _goods.Where(_items.Contains).Order(StringComparer.Ordinal))
        {
            if (_economy.Sources.Any(s => s.Item == good) || _tracked.Exists(r => r.Output == good))
            {
                continue;
            }

            long initial = Held(good);
            string pointer = Mention(good);
            string maker = _recipes.FirstOrDefault(r => r.Output == good) is { } recipe
                ? $"만드는 물건이면 `economy.recipes` 에 `{recipe.Spec.Id}` 를, 거두는 물건이면 `sources` 에 자리를 더한다."
                : "`sources` 에 나는 자리를 더하거나, 만드는 레시피를 `recipes` 와 `economy.recipes` 에 더한다.";

            if (initial == 0)
            {
                Error("W413", pointer, $"'{good}' 이 들어오는 길이 없고 처음 재고도 없다.", maker);
            }
            else
            {
                _bag.Warn("W413", pointer, $"'{good}' 은 처음 재고 {initial}개가 전부다. 다 쓰면 다시 생기지 않는다.",
                    $"{maker} 정말 끝이 있는 물건이면 그대로 둔다.", _source.LineOf(pointer));
            }
        }

        if (_items.Contains(_economy.Currency)
            && Held(_economy.Currency) + _economy.Accounts.Sum(a => (long)(a.Coins ?? 0)) == 0)
        {
            Error("W413", "/economy/currency", $"세계에 돈(`{_economy.Currency}`)이 하나도 없다. 아무도 사고팔지 못한다.",
                "`accounts` 의 `coins` 나 직업의 `inventory` 에 처음 돈을 적는다. 돈은 새로 생기지 않고 돌기만 한다.");
        }
    }

    /// <summary>처음에 세계에 있는 수. 계정의 재고와 NPC 가 들고 시작하는 것이다.</summary>
    private long Held(string item) =>
        _economy.Accounts.Sum(a => (long)(a.Stock?.GetValueOrDefault(item) ?? 0))
        + _doc.Professions.Sum(p => (long)p.Count * p.Inventory.GetValueOrDefault(item));

    /// <summary>그 물건을 처음 말한 자리. 들어오는 길이 없다고 할 때 가리킬 곳이다.</summary>
    private string Mention(string good)
    {
        for (int m = 0; m < _economy.Markets.Length; m++)
        {
            for (int g = 0; g < _economy.Markets[m].Goods.Length; g++)
            {
                if (_economy.Markets[m].Goods[g].Item == good)
                {
                    return $"/economy/markets/{m}/goods/{g}/item";
                }
            }
        }

        int recipe = _doc.Recipes.ToList().FindIndex(r => _economy.Recipes.Contains(r.Id) && r.Inputs.ContainsKey(good));

        if (recipe >= 0)
        {
            return $"/recipes/{recipe}/inputs/{good}";
        }

        int account = _economy.Accounts.ToList().FindIndex(a => a.Stock?.ContainsKey(good) == true);

        return account >= 0 ? $"/economy/accounts/{account}/stock/{good}" : "/economy";
    }

    // ---------------------------------------------------------------- 쓰기

    /// <summary>
    /// 규칙 파일. 선언의 항목을 그대로 옮기고 이름만 v1 의 것으로 푼다 — 장소의 묶음은 장소들로, 레시피는 결과 아이템으로.
    /// </summary>
    private JsonObject Render()
    {
        JsonObject body = JsonSerializer.SerializeToNode(_economy, WorldSpecReader.Json)!.AsObject();
        body["recipes"] = Names(_tracked.Select(r => r.Output));

        for (int a = 0; a < _economy.Accounts.Length; a++)
        {
            JsonObject account = body["accounts"]![a]!.AsObject();
            account["places"] = Names(Expand(_economy.Accounts[a].Places));

            if (_economy.Accounts[a].Stock is { } stock)
            {
                account["stock"] = new JsonObject(
                    stock.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => KeyValuePair.Create(s.Key, (JsonNode?)s.Value)));
            }
        }

        for (int s = 0; s < _economy.Sources.Length; s++)
        {
            body["sources"]![s]!["places"] = Names(Expand(_economy.Sources[s].Places));
        }

        var file = new JsonObject
        {
            ["schema"] = SchemaName,
            ["worldId"] = _doc.World.Id,
            ["features"] = new JsonObject
            {
                ["economy"] = true,
                ["social"] = _doc.Simulation.Social,
                ["history"] = _doc.Simulation.History,
            },

            // 양은 선언한 인원에 맞춘 것이다. 인원을 바꿔 돌리면(`--npcs`) 그 비율로 늘고 준다.
            ["referencePopulation"] = _doc.Population,
            ["goods"] = Names(_doc.Items.Select(i => i.Id).Where(_goods.Contains)),
        };

        foreach ((string name, JsonNode? value) in body.ToArray())
        {
            body.Remove(name);
            file[name] = value;
        }

        return file;
    }

    private IEnumerable<string> Expand(ImmutableArray<string> names) =>
        names.SelectMany(name => _places.Where(p => p.Answers(name))).Select(p => p.Id).Distinct(StringComparer.Ordinal);

    private static JsonArray Names(IEnumerable<string> names) => new([.. names.Select(n => (JsonNode?)n)]);

    // ---------------------------------------------------------------- 헬퍼

    private void CheckFidelity()
    {
        if (_economy.Fidelity is not { } fidelity)
        {
            return;
        }

        for (int z = 0; z < fidelity.FocusZones.Length; z++)
        {
            if (!_doc.Regions.Any(r => r.Id == fidelity.FocusZones[z]))
            {
                Unknown("W206", $"/economy/fidelity/focusZones/{z}", "구역", fidelity.FocusZones[z], _doc.Regions.Select(r => r.Id));
            }
        }

        // 하나만 적으면 엔진의 기본값과 엇갈릴 수 있다. 기본값은 엔진에만 있어 여기서 견주지 못한다.
        if (fidelity.LocalHops.HasValue != fidelity.RemoteHops.HasValue)
        {
            Error("W412", "/economy/fidelity", "`localHops` 와 `remoteHops` 가운데 하나만 적었다.",
                "둘 다 적거나 둘 다 지운다. 한 사람씩 돌리는 구역의 바깥이 한 사람씩 셈하는 구역이라 둘은 짝이다.");
        }

        if (fidelity.RemoteHops < fidelity.LocalHops)
        {
            Error("W414", "/economy/fidelity/remoteHops", $"`remoteHops` {fidelity.RemoteHops} 가 `localHops` {fidelity.LocalHops} 보다 가깝다.",
                "`remoteHops` 를 `localHops` 와 같거나 크게 적는다. 같으면 한 사람씩 셈하는 구역이 없다.");
        }

        var supplied = _economy.Sources.Select(s => s.Item).ToHashSet(StringComparer.Ordinal);

        for (int t = 0; t < _economy.Traders.Length; t++)
        {
            TraderSpec trader = _economy.Traders[t];

            if (trader.OutputPerDay is null && trader.Sells.Any(supplied.Contains))
            {
                _bag.Warn("W414", $"/economy/traders/{t}", $"'{trader.Profession}' 은 먼 구역에서 아무것도 거두지 않는다.",
                    "`outputPerDay` 에 한 사람이 하루에 거두는 수를 적는다. 먼 구역은 하루 계획을 돌리지 않아 그 수를 알 길이 없다.",
                    _source.LineOf($"/economy/traders/{t}"));
            }
        }
    }

    private IEnumerable<(PlaceSpec Place, string Pointer)> PlacesOf(ImmutableArray<string> names, string pointer)
    {
        for (int n = 0; n < names.Length; n++)
        {
            PlaceSpec[] found = [.. _places.Where(p => p.Answers(names[n]))];

            if (found.Length == 0)
            {
                Unknown("W201", $"{pointer}/{n}", "장소", names[n],
                    _places.SelectMany(p => new[] { p.Id, p.Group }));
            }

            foreach (PlaceSpec place in found)
            {
                yield return (place, $"{pointer}/{n}");
            }
        }
    }

    /// <summary>이 아이템의 재고를 따진다. 없는 아이템이거나 돈이면 말하고 false 다.</summary>
    private bool Track(string item, string pointer)
    {
        if (!RequireItem(item, pointer))
        {
            return false;
        }

        if (item == _economy.Currency)
        {
            Error("W414", pointer, $"'{item}' 은 돈이다. 물건으로 적지 않는다.", "계정이 가진 돈은 `coins` 에 적는다.");
            return false;
        }

        _goods.Add(item);
        return true;
    }

    private bool RequireItem(string item, string pointer)
    {
        if (_items.Contains(item))
        {
            return true;
        }

        Unknown("W202", pointer, "아이템", item, _items);
        return false;
    }

    private void RequireProfession(string profession, string pointer)
    {
        if (!_doc.Professions.Any(p => p.Id == profession))
        {
            Error("W414", pointer, $"직업 '{profession}' 이 없다.",
                $"{Suggest.Phrase(profession, _doc.Professions.Select(p => p.Id))}`professions` 에 있는 직업을 적는다.");
        }
    }

    private AccountSpec? AccountOf(string id, string pointer)
    {
        if (_economy.Accounts.FirstOrDefault(a => a.Id == id) is { } account)
        {
            return account;
        }

        Error("W414", pointer, $"계정 '{id}' 이 없다.",
            $"{Suggest.Phrase(id, _economy.Accounts.Select(a => a.Id))}`accounts` 에 있는 이름을 적는다.");
        return null;
    }

    private void Unknown(string code, string pointer, string what, string name, IEnumerable<string> candidates)
    {
        string suggestion = Suggest.Phrase(name, candidates);

        Error(code, pointer, $"{what} '{name}' 이 없다.",
            suggestion.Length == 0 ? null : suggestion + DiagnosticCatalog.Get(code).Hint);
    }

    private void Error(string code, string pointer, string message, string? hint = null) =>
        _bag.Error(code, pointer, message, hint, _source.LineOf(pointer));
}
