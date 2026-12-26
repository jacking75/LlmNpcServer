using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Npc.Contracts;
using Npc.MasterData;

namespace Npc.World;

/// <summary>
/// <c>npc.world.sim/1</c> 을 읽는다. 모르는 항목·없는 이름·모순은 전부 문제로 모아 한 번에 던진다.
/// 파일은 부르는 쪽이 읽는다 — 이 프로젝트는 I/O 를 모른다.
/// </summary>
public static class WorldDefinitionParser
{
    /// <summary>정의를 읽는다.</summary>
    /// <param name="json">원문.</param>
    /// <param name="data">마스터데이터.</param>
    /// <param name="population">실제 주민 수. <c>referencePopulation</c> 이 있으면 절대 수량을 이 비율로 늘리고 줄인다.</param>
    /// <param name="timeScale">배속. 게임 분을 틱으로 바꾼다.</param>
    public static WorldDefinition Parse(string json, MasterDataSet data, int population, int timeScale)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(population);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timeScale);

        JsonDocument document;

        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException e)
        {
            throw new WorldDefinitionException([new DefinitionProblem("", e.Message)]);
        }

        using (document)
        {
            var reader = new Reader(data, population, timeScale);
            WorldDefinition? definition = reader.Read(
                document.RootElement, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json))));

            return definition is not null && reader.Problems.Count == 0
                ? definition
                : throw new WorldDefinitionException([.. reader.Problems]);
        }
    }

    private sealed class Reader(MasterDataSet data, int population, int timeScale)
    {
        private readonly Dictionary<string, int> _accounts = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _goods = new(StringComparer.Ordinal);
        private int _reference;

        public List<DefinitionProblem> Problems { get; } = [];

        public WorldDefinition? Read(JsonElement root, string sha)
        {
            Known(root, "", "schema", "worldId", "features", "referencePopulation", "currency", "goods",
                "periodMinutes", "accounts", "sources", "recipes", "markets", "traders", "substitutes", "routes",
                "transfers", "households", "social", "decisions", "fidelity");

            if (Text(root, "", "schema") is var schema && schema != WorldDefinition.Schema)
            {
                Fail("/schema", $"'{WorldDefinition.Schema}' 이어야 한다. 받은 값은 '{schema}' 다.");
                return null;
            }

            _reference = Int(root, "", "referencePopulation", population, 1);

            // ── 재화 ─────────────────────────────────────────────
            string currency = Text(root, "", "currency");
            var goods = ImmutableArray.CreateBuilder<ItemId>();

            if (!data.Items.TryGet(currency, out ItemDef coin))
            {
                Fail("/currency", $"items.json 에 없는 아이템 '{currency}'.");
                return null;
            }

            goods.Add(coin.Code);
            var tracked = new List<ItemDef>();

            foreach ((JsonElement element, string at) in Items(root, "", "goods", required: true))
            {
                string id = Str(element);

                if (!data.Items.TryGet(id, out ItemDef item))
                {
                    Fail(at, $"items.json 에 없는 아이템 '{id}'.");
                }
                else if (item.Code == coin.Code || tracked.Contains(item))
                {
                    Fail(at, $"'{id}' 가 두 번 나온다.");
                }
                else
                {
                    tracked.Add(item);
                }
            }

            tracked.Sort((a, b) => a.Code.Value.CompareTo(b.Code.Value));
            goods.AddRange(tracked.Select(i => i.Code));

            if (goods.Count > 64)
            {
                Fail("/goods", "추적 재화는 통화를 더해 64개까지다.");
            }

            for (int i = 0; i < goods.Count; i++)
            {
                _goods[data.Items[goods[i]].Id] = i;
            }

            // ── 계정 ─────────────────────────────────────────────
            int[] accountOfPoi = new int[data.Pois.Pois.Max(p => p.Code.Value) + 1];
            Array.Fill(accountOfPoi, -1);
            var accounts = ImmutableArray.CreateBuilder<AccountDef>();

            foreach ((JsonElement e, string at) in Items(root, "", "accounts", required: true))
            {
                Known(e, at, "id", "role", "places", "coins", "stock", "capacity");
                string id = Text(e, at, "id");

                if (!_accounts.TryAdd(id, accounts.Count))
                {
                    Fail($"{at}/id", $"계정 '{id}' 가 두 번 나온다.");
                }

                AccountRole role = Text(e, at, "role") switch
                {
                    "market" => AccountRole.Market,
                    "workshop" => AccountRole.Workshop,
                    "treasury" => AccountRole.Treasury,
                    var other => Bad<AccountRole>($"{at}/role", $"'{other}' 를 모른다. market · workshop · treasury 중 하나다."),
                };

                ImmutableArray<PoiId> places = Places(e, at, required: role != AccountRole.Treasury);

                foreach (PoiId place in places)
                {
                    if (accountOfPoi[place.Value] >= 0)
                    {
                        Fail($"{at}/places", $"'{data.Pois[place].Id}' 는 이미 다른 계정이 맡았다.");
                    }

                    accountOfPoi[place.Value] = accounts.Count;
                }

                int[] stock = new int[goods.Count];
                stock[WorldDefinition.Currency] = Scaled(Int(e, at, "coins", 0, 0));

                if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("stock", out JsonElement initial))
                {
                    foreach (JsonProperty p in initial.EnumerateObject())
                    {
                        if (Good(p.Name, $"{at}/stock/{p.Name}") is var good and > 0)
                        {
                            stock[good] = Scaled(p.Value.TryGetInt32(out int n) && n >= 0
                                ? n : Bad<int>($"{at}/stock/{p.Name}", "0 이상의 정수여야 한다."));
                        }
                    }
                }

                int capacity = Scaled(Int(e, at, "capacity", 1_000_000, 1));

                if (stock.Skip(1).Sum() > capacity)
                {
                    Fail($"{at}/stock", $"초기 재고 {stock.Skip(1).Sum()} 가 capacity {capacity} 를 넘는다.");
                }

                accounts.Add(new AccountDef(id, role, places, [.. stock], capacity));
            }

            // ── 공급원 · 레시피 ───────────────────────────────────
            var sources = ImmutableArray.CreateBuilder<SourceDef>();

            foreach ((JsonElement e, string at) in Items(root, "", "sources", required: true))
            {
                Known(e, at, "id", "item", "places", "stock", "max", "perDay");
                int max = Scaled(Int(e, at, "max", null, 1));
                sources.Add(new SourceDef(
                    Text(e, at, "id"), Good(Text(e, at, "item"), $"{at}/item"), Places(e, at, required: true),
                    Math.Min(max, Scaled(Int(e, at, "stock", 0, 0))), max, Scaled(Int(e, at, "perDay", null, 0))));
            }

            Unique(sources.Select(s => s.Id), "/sources");

            var recipes = ImmutableArray.CreateBuilder<WorldRecipe>();

            foreach ((JsonElement e, string at) in Items(root, "", "recipes", required: false))
            {
                string id = Str(e);

                if (!data.Items.TryGetRecipe(id, out RecipeDef recipe))
                {
                    Fail(at, $"items.json 에 없는 레시피 '{id}'.");
                    continue;
                }

                recipes.Add(new WorldRecipe(Good(id, at), Amounts(recipe.Inputs, at), Amounts(recipe.Outputs, at)));
            }

            // ── 시장 ─────────────────────────────────────────────
            var markets = ImmutableArray.CreateBuilder<MarketGoodDef>();

            foreach ((JsonElement e, string at) in Items(root, "", "markets", required: true))
            {
                Known(e, at, "account", "goods", "buyPercent");
                int account = Account(Text(e, at, "account"), $"{at}/account");
                int buyPercent = Int(e, at, "buyPercent", 75, 1);

                if (account >= 0 && accounts[account].Role != AccountRole.Market)
                {
                    Fail($"{at}/account", "역할이 market 인 계정만 값을 매긴다.");
                }

                if (buyPercent > 100)
                {
                    Fail($"{at}/buyPercent", "100 을 넘으면 되팔기로 통화가 시장에서 새어 나간다.");
                }

                foreach ((JsonElement g, string gat) in Items(e, at, "goods", required: true))
                {
                    Known(g, gat, "item", "basePrice", "minPrice", "maxPrice", "targetStock", "maxStepPercent");
                    int basePrice = Int(g, gat, "basePrice", null, 1);
                    int min = Int(g, gat, "minPrice", Math.Max(1, basePrice / 2), 1);
                    int max = Int(g, gat, "maxPrice", basePrice * 4, 1);

                    if (min > basePrice || max < basePrice)
                    {
                        Fail(gat, $"minPrice {min} ≤ basePrice {basePrice} ≤ maxPrice {max} 이어야 한다.");
                    }

                    markets.Add(new MarketGoodDef(
                        account, Good(Text(g, gat, "item"), $"{gat}/item"), basePrice, min, max,
                        Math.Max(1, Scaled(Int(g, gat, "targetStock", null, 1))),
                        Int(g, gat, "maxStepPercent", 15, 1), buyPercent));
                }
            }

            // ── 파는 직업 · 갈음 ──────────────────────────────────
            ulong[] sells = new ulong[data.Archetypes.Count];
            var coarse = new GoodAmount[data.Archetypes.Count];
            Array.Fill(coarse, new GoodAmount(-1, 0));

            foreach ((JsonElement e, string at) in Items(root, "", "traders", required: false))
            {
                Known(e, at, "profession", "sells", "outputPerDay");
                int profession = Profession(Text(e, at, "profession"), $"{at}/profession");

                foreach ((JsonElement s, string sat) in Items(e, at, "sells", required: true))
                {
                    int good = Good(Str(s), sat);

                    if (good == WorldDefinition.Currency)
                    {
                        Fail(sat, "통화는 파는 물건이 아니다.");
                    }
                    else if (good > 0 && profession >= 0)
                    {
                        sells[profession] |= 1UL << good;

                        if (coarse[profession].Good < 0)
                        {
                            coarse[profession] = new GoodAmount(good, Int(e, at, "outputPerDay", 0, 0));
                        }
                    }
                }
            }

            var substitutes = ImmutableArray.CreateBuilder<ImmutableArray<int>>();

            foreach ((JsonElement e, string at) in Items(root, "", "substitutes", required: false))
            {
                var set = ImmutableArray.CreateBuilder<int>();

                if (e.ValueKind != JsonValueKind.Array)
                {
                    Fail(at, "서로 갈음하는 아이템의 배열이어야 한다.");
                    continue;
                }

                foreach (JsonElement s in e.EnumerateArray())
                {
                    set.Add(Good(Str(s), at));
                }

                substitutes.Add(set.ToImmutable());
            }

            // ── 운송 · 이체 ───────────────────────────────────────
            var routes = ImmutableArray.CreateBuilder<RouteDef>();

            foreach ((JsonElement e, string at) in Items(root, "", "routes", required: false))
            {
                Known(e, at, "id", "from", "to", "item", "batch", "reorderBelow", "keep", "travelMinutes");

                if (Text(e, at, "from") == Text(e, at, "to"))
                {
                    Fail(at, "from 과 to 가 같다. 운송로는 서로 다른 두 계정을 잇는다.");
                }

                routes.Add(new RouteDef(
                    Text(e, at, "id"), Account(Text(e, at, "from"), $"{at}/from"), Account(Text(e, at, "to"), $"{at}/to"),
                    Good(Text(e, at, "item"), $"{at}/item"), Scaled(Int(e, at, "batch", null, 1)),
                    Scaled(Int(e, at, "reorderBelow", null, 1)), Scaled(Int(e, at, "keep", 0, 0)),
                    Ticks(Int(e, at, "travelMinutes", null, 1))));
            }

            Unique(routes.Select(r => r.Id), "/routes");
            var transfers = ImmutableArray.CreateBuilder<TransferDef>();

            foreach ((JsonElement e, string at) in Items(root, "", "transfers", required: false))
            {
                Known(e, at, "id", "from", "fromProfession", "to", "toProfession", "coins", "keep", "everyHours");

                if (e.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                bool fromAccount = e.TryGetProperty("from", out _), toAccount = e.TryGetProperty("to", out _);

                if (fromAccount == e.TryGetProperty("fromProfession", out _)
                    || toAccount == e.TryGetProperty("toProfession", out _))
                {
                    Fail(at, "from·fromProfession 중 하나, to·toProfession 중 하나만 적는다.");
                    continue;
                }

                if (!fromAccount && !toAccount)
                {
                    Fail(at, "주민끼리의 이체는 거래로만 일어난다. 한쪽은 계정이어야 한다.");
                    continue;
                }

                int coins = Int(e, at, "coins", 0, 0);

                if (coins == 0 && !toAccount)
                {
                    Fail($"{at}/coins", "직업에게 줄 때는 1인당 금액을 적는다.");
                }

                transfers.Add(new TransferDef(
                    Text(e, at, "id"),
                    fromAccount ? Account(Text(e, at, "from"), $"{at}/from") : -1,
                    fromAccount ? -1 : Profession(Text(e, at, "fromProfession"), $"{at}/fromProfession"),
                    toAccount ? Account(Text(e, at, "to"), $"{at}/to") : -1,
                    toAccount ? -1 : Profession(Text(e, at, "toProfession"), $"{at}/toProfession"),
                    fromAccount && toAccount ? Scaled(coins) : coins,
                    fromAccount ? Scaled(Int(e, at, "keep", 0, 0)) : Int(e, at, "keep", 0, 0),
                    Ticks(60L * Int(e, at, "everyHours", 24, 1))));
            }

            // ── 규칙의 수치 ───────────────────────────────────────
            (bool economy, bool social, bool history) = Features(root);

            if (!economy)
            {
                Fail("/features/economy", "경제를 끈 독립 세계는 없다. 끄려면 --world 를 빼고 돌린다.");
            }

            JsonElement house = Section(root, "households", "mealHours", "carryLimit");
            JsonElement soc = Section(root, "social", "maxRelations", "relationTtlDays", "memoryCapacity", "memoryTtlDays",
                "tradeDelta", "refusedDelta", "talkDelta", "helpDelta", "helpThreshold", "talkCooldownHours");
            JsonElement dec = Section(root, "decisions", "rationBelow", "rationUrgency", "panicPercent", "relationWeight");

            if (Problems.Count > 0)
            {
                return null;
            }

            return new WorldDefinition(data, goods.ToImmutable(), accountOfPoi)
            {
                WorldId = Text(root, "", "worldId"),
                Social = social,
                History = history,
                PeriodTicks = Ticks(Int(root, "", "periodMinutes", 60, 1)),
                DayTicks = Ticks(24 * 60),
                Accounts = accounts.ToImmutable(),
                Sources = sources.ToImmutable(),
                Recipes = recipes.ToImmutable(),
                Markets = markets.ToImmutable(),
                Sells = [.. sells],
                CoarseOutput = [.. coarse],
                Substitutes = substitutes.ToImmutable(),
                Routes = routes.ToImmutable(),
                Transfers = transfers.ToImmutable(),
                Household = new HouseholdDef(
                    Int(house, "/households", "mealHours", 12, 1), Int(house, "/households", "carryLimit", 60, 1)),
                SocialRules = new SocialDef(
                    Int(soc, "/social", "maxRelations", 12, 1), Int(soc, "/social", "relationTtlDays", 14, 1),
                    Int(soc, "/social", "memoryCapacity", 8, 1), Int(soc, "/social", "memoryTtlDays", 7, 1),
                    Int(soc, "/social", "tradeDelta", 3, 0), Int(soc, "/social", "refusedDelta", -2, -100),
                    Int(soc, "/social", "talkDelta", 2, 0), Int(soc, "/social", "helpDelta", 20, 0),
                    Int(soc, "/social", "helpThreshold", 10, 1), Int(soc, "/social", "talkCooldownHours", 6, 1)),
                Decisions = new DecisionDef(
                    Scaled(Int(dec, "/decisions", "rationBelow", 0, 0)), Int(dec, "/decisions", "rationUrgency", 50, 0),
                    Int(dec, "/decisions", "panicPercent", 1_000, 1), Int(dec, "/decisions", "relationWeight", 5, 0)),
                Fidelity = Tiers(root),
                SourceSha256 = sha,
            };
        }

        private FidelityDef? Tiers(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("fidelity", out JsonElement e))
            {
                return null;
            }

            Known(e, "/fidelity", "focusZones", "localHops", "remoteHops", "remoteStepMinutes", "aggregateStepMinutes");
            var focus = ImmutableArray.CreateBuilder<ZoneId>();

            foreach ((JsonElement z, string at) in Items(e, "/fidelity", "focusZones", required: true))
            {
                if (data.Zones.TryGet(Str(z), out ZoneDef zone))
                {
                    focus.Add(zone.Code);
                }
                else
                {
                    Fail(at, $"zones.json 에 없는 존 '{z}'.");
                }
            }

            int local = Int(e, "/fidelity", "localHops", 1, 0);
            int remote = Int(e, "/fidelity", "remoteHops", 2, 0);

            if (remote < local)
            {
                Fail("/fidelity/remoteHops", "localHops 보다 작을 수 없다.");
            }

            return new FidelityDef(
                focus.ToImmutable(), local, remote, Ticks(Int(e, "/fidelity", "remoteStepMinutes", 240, 1)),
                Ticks(Int(e, "/fidelity", "aggregateStepMinutes", 60, 1)));
        }

        private (bool Economy, bool Social, bool History) Features(JsonElement root)
        {
            JsonElement e = Section(root, "features", "economy", "social", "history");
            return (Bool(e, "economy", true), Bool(e, "social", false), Bool(e, "history", false));
        }

        private static bool Bool(JsonElement e, string name, bool fallback) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out JsonElement v)
                ? v.ValueKind == JsonValueKind.True : fallback;

        private JsonElement Section(JsonElement root, string name, params ReadOnlySpan<string> known)
        {
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out JsonElement e))
            {
                return default;
            }

            Known(e, "/" + name, known);
            return e;
        }

        private ImmutableArray<GoodAmount> Amounts(ImmutableArray<RecipeSlot> slots, string at) =>
            [.. slots.Select(s => new GoodAmount(Good(data.Items[s.Item].Id, at), s.Count))];

        private ImmutableArray<PoiId> Places(JsonElement e, string at, bool required)
        {
            var places = ImmutableArray.CreateBuilder<PoiId>();

            foreach ((JsonElement p, string pat) in Items(e, at, "places", required))
            {
                if (data.Pois.TryGet(Str(p), out PoiDef poi))
                {
                    places.Add(poi.Code);
                }
                else
                {
                    Fail(pat, $"pois.json 에 없는 장소 '{p}'.");
                }
            }

            return places.ToImmutable();
        }

        private IEnumerable<(JsonElement Element, string Pointer)> Items(
            JsonElement e, string at, string name, bool required)
        {
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out JsonElement array))
            {
                if (required)
                {
                    Fail($"{at}/{name}", "빠졌다. 독립 세계는 빠진 규칙을 지어내지 않는다.");
                }

                yield break;
            }

            if (array.ValueKind != JsonValueKind.Array)
            {
                Fail($"{at}/{name}", "배열이어야 한다.");
                yield break;
            }

            int i = 0;

            foreach (JsonElement item in array.EnumerateArray())
            {
                yield return (item, $"{at}/{name}/{i++}");
            }
        }

        private int Good(string id, string at) =>
            _goods.TryGetValue(id, out int good)
                ? good : Bad<int>(at, $"'{id}' 는 /goods 에 없다. 추적하지 않는 재화는 원장에 오를 수 없다.", -1);

        private int Account(string id, string at) =>
            _accounts.TryGetValue(id, out int account) ? account : Bad<int>(at, $"계정 '{id}' 가 없다.", -1);

        private int Profession(string id, string at) =>
            data.Archetypes.TryGet(id, out ArchetypeDef def)
                ? def.Code.Value : Bad<int>(at, $"archetypes.json 에 없는 직업 '{id}'.", -1);

        private void Unique(IEnumerable<string> ids, string at)
        {
            foreach (IGrouping<string, string> group in ids.GroupBy(i => i, StringComparer.Ordinal).Where(g => g.Count() > 1))
            {
                Fail(at, $"id '{group.Key}' 가 두 번 나온다.");
            }
        }

        private static string Str(JsonElement e) => e.ValueKind == JsonValueKind.String ? e.GetString()! : "";

        private string Text(JsonElement e, string at, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out JsonElement v)
            && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } text
                ? text : Bad<string>($"{at}/{name}", "빈 문자열이 아닌 값이 필요하다.", "");

        private int Int(JsonElement e, string at, string name, int? fallback, int min)
        {
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out JsonElement v))
            {
                return fallback ?? Bad<int>($"{at}/{name}", "빠졌다.", min);
            }

            return v.TryGetInt32(out int n) && n >= min && n <= 100_000_000
                ? n : Bad<int>($"{at}/{name}", $"{min} 이상 1억 이하의 정수여야 한다.", min);
        }

        private void Known(JsonElement e, string at, params ReadOnlySpan<string> names)
        {
            if (e.ValueKind != JsonValueKind.Object)
            {
                Fail(at, "객체여야 한다.");
                return;
            }

            foreach (JsonProperty p in e.EnumerateObject())
            {
                if (!names.Contains(p.Name) && p.Name != "_comment")
                {
                    Fail($"{at}/{p.Name}", "모르는 항목이다.");
                }
            }
        }

        /// <summary>기준 인구에 대한 비율로 늘린다. 올림이라 0 이 아닌 수량이 0 이 되지 않는다.</summary>
        private int Scaled(int value) => (int)(((long)value * population + _reference - 1) / _reference);

        private long Ticks(long gameMinutes) => Math.Max(1, gameMinutes * 60 * Tick.PerSecond / timeScale);

        private void Fail(string at, string message) => Problems.Add(new DefinitionProblem(at, message));

        private T Bad<T>(string at, string message, T? value = default)
        {
            Fail(at, message);
            return value!;
        }
    }
}
