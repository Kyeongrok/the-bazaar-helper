using System.Text.Json;
using BazaarAdvisor.Main.Models;

namespace BazaarAdvisor.Main.Services;

/// <summary>한 번의 시뮬레이션 결과(30초 동안 내 보드가 낸 양).</summary>
public sealed class BattleResult
{
    public static readonly BattleResult Empty = new();

    /// <summary>한글 이름 → 양. 시간 효과(빙결·감속·가속)는 초.</summary>
    public IReadOnlyDictionary<string, double> Totals { get; init; } = new Dictionary<string, double>();

    /// <summary>상대에게 들어간 피해 합계(직접 피해 + 독 피해 + 화상 피해).</summary>
    public double TotalDamage { get; init; }

    /// <summary>내가 버틴 양(보호막 + 회복 + 재생 회복 − 자해 독).</summary>
    public double Sustain { get; init; }

    /// <summary>상대를 묶은 시간(빙결 + 감속/2), 초.</summary>
    public double Control { get; init; }

    /// <summary>
    /// 이기는 힘을 한 숫자로: 피해 + 버틴 양 × 0.5 + 묶은 시간 × 25.
    /// 가중치는 어림이다(1초 묶으면 상대 아이템 한 개가 피해 25쯤 못 낸다고 본다).
    /// </summary>
    public double Power => TotalDamage + Sustain * 0.5 + Control * 25;

    /// <summary>초마다 누적 피해(인덱스 = 경과 초, 0초 = 0).</summary>
    public IReadOnlyList<double> DamageBySecond { get; init; } = Array.Empty<double>();

    /// <summary>초마다 누적 버티기(보호막 + 회복 + 재생 − 자해 독).</summary>
    public IReadOnlyList<double> SustainBySecond { get; init; } = Array.Empty<double>();

    /// <summary>카드별 직접 피해(30초).</summary>
    public IReadOnlyDictionary<string, double> DamageByCard { get; init; } = new Dictionary<string, double>();

    /// <summary>카드별 피해 횟수(30초).</summary>
    public IReadOnlyDictionary<string, int> HitsByCard { get; init; } = new Dictionary<string, int>();

    /// <summary>초마다 누적 묶은 시간(빙결 + 감속/2).</summary>
    public IReadOnlyList<double> ControlBySecond { get; init; } = Array.Empty<double>();

    public double DamageAt(double seconds) => At(DamageBySecond, seconds);
    public double SustainAt(double seconds) => At(SustainBySecond, seconds);
    public double ControlAt(double seconds) => At(ControlBySecond, seconds);

    private static double At(IReadOnlyList<double> list, double seconds) =>
        list.Count == 0 ? 0 : list[Math.Clamp((int)Math.Floor(seconds), 0, list.Count - 1)];

    /// <summary>계산하지 못한 효과 이름(시뮬레이션에서 빠진 것).</summary>
    public IReadOnlyList<string> Unsupported { get; init; } = Array.Empty<string>();
}

/// <summary>
/// 게임 카드 데이터(능력·지속 효과·조건)를 그대로 따라 30초 전투를 돌려 본다. 상대 보드는 없다고 보고
/// 내 보드가 무엇을 얼마나 하는지만 센다: 쿨다운·멀티캐스트·탄약, 발동 시 효과, "~할 때마다" 효과(시너지),
/// 지속 효과(패시브·스킬: +피해, +독, 쿨다운 감소, 치명타 …), 가속·충전·재장전, 독/화상/재생 틱.
/// 상대 행동, 치명타 운, 무작위 대상은 기대값이나 고정 순서로 대신한다.
/// </summary>
public sealed class BattleSimulator
{
    public const double Seconds = 30;
    private const double Step = 0.05;
    private const int MaxDepth = 4;

    private readonly ICardDatabase _db;

    public BattleSimulator(ICardDatabase db)
    {
        _db = db;
    }

    public ICardDatabase Database => _db;

    [ThreadStatic] private static IReadOnlyDictionary<string, int>? t_player;

    /// <summary>
    /// 이 스레드에서 Run 이 기본으로 쓸 내 플레이어 능력치(재생·최대 체력·레벨 …). 추천 계산 동안 지금 상태로 맞춰 둔다.
    /// 플레이어 재생은 1초마다 회복으로 세고, "내 재생만큼" 같은 참조 값도 이것으로 푼다.
    /// </summary>
    public static IReadOnlyDictionary<string, int>? AmbientPlayer
    {
        get => t_player;
        set => t_player = value;
    }

    /// <param name="board">보드 아이템(왼쪽부터 순서대로).</param>
    /// <param name="skills">보유 스킬.</param>
    /// <param name="player">플레이어 능력치. null 이면 <see cref="AmbientPlayer"/>.</param>
    public BattleResult Run(IEnumerable<CardInfo> board, IEnumerable<CardInfo> skills, double seconds = Seconds, CardInfo? upgrade = null,
        IReadOnlyDictionary<string, int>? player = null)
    {
        try
        {
            var run = new Simulation(_db, board.Where(c => c.IsItem || c.Type is null).ToList(), skills.ToList(), upgrade,
                player ?? t_player);
            return run.Execute(seconds);
        }
        catch
        {
            // 데이터 형식이 예상과 다른 카드가 있어도 추천 전체가 멈추지 않게 한다.
            return BattleResult.Empty;
        }
    }

    /// <summary>
    /// 게임에 놓인 그대로의 보드(소켓 순)로 오라까지 계산한 뒤, 게임이 보낸 카드 수치와의 차이를 LiveBonus 로 붙인다.
    /// 이렇게 하면 "지금 자리 덕분에 받는 효과"는 빼고 런 중 영구 강화만 남는다.
    /// </summary>
    public void Calibrate(IEnumerable<CardInfo> gameBoard, IEnumerable<CardInfo> skills, IReadOnlyDictionary<string, int>? player = null)
    {
        try
        {
            var board = gameBoard.Where(c => c.IsItem || c.Type is null).OrderBy(c => c.Socket ?? 99).ToList();
            if (board.All(c => c.Attributes.Count == 0))
                return;
            new Simulation(_db, board, skills.ToList(), null, player ?? t_player).CalibrateLive();
        }
        catch
        {
            // 보정은 덤이다.
        }
    }

    /// <summary>고르면 아이템을 영구 강화하는 이벤트 선택지인지(예: "방어막 아이템 +20 방어막").</summary>
    public bool IsUpgrade(CardInfo card)
    {
        var entry = _db.FindById(card.TemplateId) ?? _db.Find(card.DisplayName);
        if (entry?.Abilities is not { ValueKind: JsonValueKind.Object } abilities)
            return false;
        return abilities.EnumerateObject().Any(p => Simulation.IsUpgradeAbility(p.Value));
    }

    /// <summary>카드 한 장(보드 아이템 또는 스킬)의 전투 중 상태.</summary>
    private sealed class Unit
    {
        public required CardInfo Info { get; init; }
        public required CardEntry Entry { get; init; }
        public required bool IsSkill { get; init; }
        public int Index { get; init; }
        public required Dictionary<string, double> Attrs { get; init; }
        public List<JsonElement> Abilities { get; } = new();
        public List<JsonElement> Auras { get; } = new();
        public HashSet<string> Tags { get; } = new(StringComparer.OrdinalIgnoreCase);
        public double Charge;
        public double HasteLeft;
        public double SlowLeft;
        public double Ammo;

        /// <summary>쌓인 극대화 확률. 1(100%)이 찰 때마다 "극대화에 성공할 때" 효과를 한 번 발동한다.</summary>
        public double CritAccumulated;

        public double Attr(string name) => Attrs.TryGetValue(name, out var v) ? v : 0;

        public double Cooldown
        {
            get
            {
                var cd = Attr("CooldownMax");
                if (cd <= 0)
                    return 0;
                cd -= Attr("FlatCooldownReduction");
                cd *= 1 - Math.Clamp(Attr("PercentCooldownReduction"), 0, 90) / 100.0;
                // 0 이하로 줄어도 아이템은 계속 쓰인다(한 프레임에 CooldownMax/20 까지만 차므로 최소 1초에 한 번).
                return Math.Max(Step * 1000, cd);
            }
        }
    }

    private sealed class Simulation
    {
        private readonly List<Unit> _board = new();
        private readonly List<Unit> _all = new();
        private readonly HashSet<string> _unsupported = new();
        private readonly Dictionary<string, double> _totals = new();
        private double _oppPoison, _oppBurn, _selfRegen, _selfPoison, _playerRegen;
        private int _random;

        private readonly Unit? _upgrade;

        public static bool IsUpgradeAbility(JsonElement ability) =>
            ability.ValueKind == JsonValueKind.Object && TriggerType(ability) == "TTriggerOnCardSelected" &&
            ability.TryGetProperty("Action", out var a) && Str(a, "$type") == "TActionCardModifyAttribute";

        private readonly IReadOnlyDictionary<string, int> _player;

        public Simulation(ICardDatabase db, List<CardInfo> board, List<CardInfo> skills, CardInfo? upgrade = null,
            IReadOnlyDictionary<string, int>? player = null)
        {
            _player = player ?? new Dictionary<string, int>();
            _playerRegen = _player.TryGetValue("HealthRegen", out var regen) ? regen : 0;
            if (upgrade is not null)
                _upgrade = Make(db, upgrade, false, -1);
            foreach (var card in board)
            {
                var unit = Make(db, card, false, _board.Count);
                if (unit is not null)
                    _board.Add(unit);
            }
            _all.AddRange(_board);
            foreach (var skill in skills)
            {
                var unit = Make(db, skill, true, -1);
                if (unit is not null)
                    _all.Add(unit);
            }
        }

        private static Unit? Make(ICardDatabase db, CardInfo card, bool isSkill, int index)
        {
            var entry = db.FindById(card.TemplateId) ?? db.Find(card.DisplayName) ?? db.Find(card.InternalName);
            if (entry is null)
                return null;
            var unit = new Unit
            {
                Info = card,
                Entry = entry,
                IsSkill = isSkill,
                Index = index,
                Attrs = entry.Attributes(card.Tier, card.Enchantment),
            };
            unit.Tags.UnionWith(card.Tags);
            unit.Tags.UnionWith(entry.AllTags);
            AddObjects(unit.Abilities, entry.Abilities);
            AddObjects(unit.Auras, entry.Auras);
            if (card.Enchantment is not null && entry.EnchantmentData is { } enchants &&
                enchants.TryGetProperty(card.Enchantment, out var ench) && ench.ValueKind == JsonValueKind.Object)
            {
                if (ench.TryGetProperty("Abilities", out var a)) AddObjects(unit.Abilities, a);
                if (ench.TryGetProperty("Auras", out var u)) AddObjects(unit.Auras, u);
                if (ench.TryGetProperty("Tags", out var t) && t.ValueKind == JsonValueKind.Array)
                    unit.Tags.UnionWith(t.EnumerateArray().Select(x => x.GetString() ?? ""));
                if (ench.TryGetProperty("HiddenTags", out var h) && h.ValueKind == JsonValueKind.Array)
                    unit.Tags.UnionWith(h.EnumerateArray().Select(x => x.GetString() ?? ""));
            }
            // 끝낸 퀘스트 보상(능력치 · 능력). 진행은 카드 속성 Quest_N 으로 온다.
            foreach (var quest in ItemQuests.Of(entry).Where(q => q.Done(card)))
            {
                if (quest.Reward.ValueKind != JsonValueKind.Object)
                    continue;
                if (quest.Reward.TryGetProperty("Tiers", out var rt) && rt.ValueKind == JsonValueKind.Object &&
                    rt.TryGetProperty(card.Tier ?? entry.StartingTier ?? "Bronze", out var tierReward) &&
                    tierReward.TryGetProperty("Attributes", out var ra) && ra.ValueKind == JsonValueKind.Object)
                    foreach (var p in ra.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Number))
                        unit.Attrs[p.Name] = p.Value.GetDouble();
                if (quest.Reward.TryGetProperty("Abilities", out var qa)) AddObjects(unit.Abilities, qa);
                if (quest.Reward.TryGetProperty("Auras", out var qu)) AddObjects(unit.Auras, qu);
                if (quest.Reward.TryGetProperty("HiddenTags", out var qh) && qh.ValueKind == JsonValueKind.Array)
                    unit.Tags.UnionWith(qh.EnumerateArray().Select(x => x.GetString() ?? ""));
            }
            unit.Ammo = unit.Attr("AmmoMax");
            return unit;
        }

        private static void AddObjects(List<JsonElement> list, JsonElement? owner)
        {
            if (owner is { ValueKind: JsonValueKind.Object } o)
                list.AddRange(o.EnumerateObject().Select(p => p.Value).Where(v => v.ValueKind == JsonValueKind.Object));
        }

        public BattleResult Execute(double seconds)
        {
            if (_board.Count == 0 && _all.Count == 0)
                return BattleResult.Empty;

            // 고르는 순간 적용되는 영구 강화(이벤트 선택지).
            if (_upgrade is not null)
                foreach (var ability in _upgrade.Abilities.Where(IsUpgradeAbility))
                    Execute(ability, _upgrade, _upgrade, 0);

            ApplyAuras();
            ApplyLiveAttributes();
            foreach (var unit in _board)
                unit.Ammo = unit.Attr("AmmoMax");

            // 전투 시작 효과.
            foreach (var unit in _all)
                foreach (var ability in unit.Abilities)
                    if (TriggerType(ability) == "TTriggerOnFightStarted" && Prerequisites(ability, unit))
                        Execute(ability, unit, unit, 0);

            var damageCurve = new List<double> { 0 };
            var sustainCurve = new List<double> { 0 };
            var controlCurve = new List<double> { 0 };
            double nextPoison = 1, nextBurn = 0.5, nextSample = 1;
            for (var time = Step; time <= seconds + 1e-9; time += Step)
            {
                foreach (var unit in _board)
                {
                    var cooldown = unit.Cooldown;
                    if (cooldown <= 0 || unit.Attr("CooldownDisabled") > 0)
                        continue;
                    var rate = unit.SlowLeft > 0 ? 0.5 : 1.0;
                    if (unit.HasteLeft > 0)
                        rate *= 2;
                    unit.HasteLeft = Math.Max(0, unit.HasteLeft - Step);
                    unit.SlowLeft = Math.Max(0, unit.SlowLeft - Step);
                    // 게임 규칙(BazaarCardDealer.CalculateCooldownAdjustmentAmountPerCombatSimFrame):
                    // 50ms 프레임마다 50 × 가속2 × 감속0.5 만큼 차되, 한 프레임에 CooldownMax/20 을 넘지 않는다
                    // → 가속을 받아도, 대기시간을 아무리 줄여도 한 아이템은 1초에 한 번까지만 쓰인다.
                    unit.Charge += Math.Min(Step * 1000 * rate, cooldown / 20);
                    if (unit.Charge < cooldown - 1e-6)
                        continue;
                    if (unit.Attr("AmmoMax") > 0 && unit.Ammo < 1)
                    {
                        unit.Charge = cooldown;
                        continue;
                    }
                    // 쓰이면 대기시간을 처음부터 다시 잰다(넘친 만큼은 버려진다).
                    unit.Charge = 0;
                    if (unit.Attr("AmmoMax") > 0)
                        unit.Ammo -= 1;
                    Fire(unit, Math.Max(1, (int)Math.Round(unit.Attr("Multicast"))));
                }

                if (time + 1e-9 >= nextPoison)
                {
                    nextPoison += 1;
                    Add("독 피해", _oppPoison);
                    Add("재생 회복", _selfRegen + _playerRegen);
                    Add("자해 독", _selfPoison);
                }
                if (time + 1e-9 >= nextBurn)
                {
                    nextBurn += 0.5;
                    Add("화상 피해", _oppBurn);
                    _oppBurn = Math.Max(0, _oppBurn - 1);
                }
                if (time + 1e-9 >= nextSample)
                {
                    nextSample += 1;
                    damageCurve.Add(Get("피해") + Get("독 피해") + Get("화상 피해"));
                    sustainCurve.Add(Get("보호막") + Get("회복") + Get("재생 회복") - Get("자해 독"));
                    controlCurve.Add(Get("빙결") + Get("감속") / 2);
                }
            }

            var damage = Get("피해") + Get("독 피해") + Get("화상 피해");
            return new BattleResult
            {
                Totals = new Dictionary<string, double>(_totals),
                DamageByCard = new Dictionary<string, double>(_byCard),
                HitsByCard = new Dictionary<string, int>(_hits),
                TotalDamage = damage,
                // 버티기는 최대 체력까지만 친다: 흡혈처럼 큰 회복도 받은 피해 이상은 쓸모가 없다(체력은 최대치를 못 넘는다).
                Sustain = Math.Min(Get("보호막") + Get("회복") + Get("재생 회복") - Get("자해 독"), SustainCap),
                Control = Get("빙결") + Get("감속") / 2,
                Unsupported = _unsupported.OrderBy(x => x).ToList(),
                DamageBySecond = damageCurve,
                SustainBySecond = sustainCurve,
                ControlBySecond = controlCurve,
            };
        }

        /// <summary>극대화 기대 배율: 극대화하면 2배(GameRules.CritPercentMultiplier 200%)이므로 1 + 확률.</summary>
        private static double CritFactor(Unit owner, bool use) =>
            use ? 1 + Math.Clamp(owner.Attr("CritChance"), 0, 100) / 100.0 : 1;

        private double Get(string key) => _totals.TryGetValue(key, out var v) ? v : 0;

        /// <summary>카드별 직접 피해(설명·디버그용).</summary>
        private readonly Dictionary<string, double> _byCard = new();
        private readonly Dictionary<string, int> _hits = new();

        /// <summary>버티기 상한: 내 최대 체력(모르면 500).</summary>
        private double SustainCap => _player.TryGetValue("HealthMax", out var hp) && hp > 0 ? hp : 500;

        private void Add(string key, double value)
        {
            if (value != 0)
                _totals[key] = Get(key) + value;
        }

        // ───────────────────────── 지속 효과(패시브·스킬) ─────────────────────────

        /// <summary>지속 효과를 전투 전에 한 번 적용한다. 원래 수치로 모두 계산한 뒤 더하고(Add), 그다음 곱한다(Multiply).</summary>
        private static readonly string[] LiveHigher =
        {
            "DamageAmount", "PoisonApplyAmount", "BurnApplyAmount", "ShieldApplyAmount", "HealAmount", "RegenApplyAmount",
            "CritChance", "Multicast", "AmmoMax", "HasteAmount", "SlowAmount", "FreezeAmount", "ChargeAmount", "Lifesteal",
        };

        /// <summary>
        /// 런 중 얻은 영구 강화(Calibrate 가 구한 LiveBonus)를 더한다. 자리 효과는 이 배치의 오라로 이미 계산됐다.
        /// </summary>
        private void ApplyLiveAttributes()
        {
            foreach (var unit in _all)
            {
                if (unit.Info.LiveBonus is not { Count: > 0 } bonus)
                    continue;
                foreach (var (key, value) in bonus)
                    unit.Attrs[key] = unit.Attr(key) + value;
            }
        }

        /// <summary>게임 배치 그대로 오라를 계산하고, 게임 수치와 다른 만큼을 카드의 LiveBonus 로 남긴다.</summary>
        public void CalibrateLive()
        {
            ApplyAuras();
            foreach (var unit in _all)
            {
                var live = unit.Info.Attributes;
                if (live is null || live.Count == 0)
                    continue;
                var bonus = new Dictionary<string, double>();
                foreach (var key in LiveHigher)
                {
                    // 다중 발동은 게임 기본값이 1(데이터에 없으면 0으로 읽힌다): 0과 1의 차이는 강화가 아니다.
                    var sim = key == "Multicast" ? Math.Max(1, unit.Attr(key)) : unit.Attr(key);
                    if (live.TryGetValue(key, out var v) && v - sim > 0.5)
                        bonus[key] = v - sim;
                }
                if (live.TryGetValue("CooldownMax", out var cd) && cd > 0 && unit.Attr("CooldownMax") > 0 && cd < unit.Attr("CooldownMax") - 0.5)
                    bonus["CooldownMax"] = cd - unit.Attr("CooldownMax");
                unit.Info.LiveBonus = bonus;
            }
        }

        private void ApplyAuras()
        {
            var adds = new List<(Unit Target, string Attr, double Value)>();
            var multiplies = new List<(Unit Target, string Attr, double Value)>();
            foreach (var owner in _all)
            {
                foreach (var aura in owner.Auras)
                {
                    if (!aura.TryGetProperty("Action", out var action) || action.ValueKind != JsonValueKind.Object || !Prerequisites(aura, owner))
                        continue;
                    var type = Str(action, "$type");
                    if (type == "TAuraActionPlayerModifyAttribute")
                    {
                        if (Str(action, "AttributeType") == "HealthRegen")
                            _playerRegen += Value(action, owner, owner);
                        continue;
                    }
                    if (type != "TAuraActionCardModifyAttribute")
                    {
                        _unsupported.Add(Name(owner, aura));
                        continue;
                    }
                    var attr = Str(action, "AttributeType");
                    if (attr is null || attr is "SellPrice" or "BuyPrice")
                        continue;
                    var value = Value(action, owner, owner);
                    var multiply = Str(action, "Operation") == "Multiply";
                    // "비행 중인 아이템" 오라(올리: 극대화 +20%)는 전투 중 비행이 바뀔 때마다 다시 계산한다.
                    if (!multiply && action.TryGetProperty("Target", out var auraTarget) && auraTarget.GetRawText().Contains("\"Flying\""))
                    {
                        _flyingAuras.Add((owner, action, attr, value, new HashSet<Unit>()));
                        continue;
                    }
                    foreach (var target in Targets(action, owner, owner))
                        (multiply ? multiplies : adds).Add((target, attr, value));
                }
            }
            foreach (var (target, attr, value) in adds)
                target.Attrs[attr] = target.Attr(attr) + value;
            foreach (var (target, attr, value) in multiplies)
                target.Attrs[attr] = target.Attr(attr) * value;
            RefreshFlyingAuras();
        }

        private readonly List<(Unit Owner, JsonElement Action, string Attr, double Value, HashSet<Unit> Applied)> _flyingAuras = new();

        /// <summary>비행 상태에 따라 붙는 오라를 지금 비행 중인 카드에 맞춘다(새로 날면 더하고, 내려오면 뺀다).</summary>
        private void RefreshFlyingAuras()
        {
            foreach (var (owner, action, attr, value, applied) in _flyingAuras)
            {
                var now = Targets(action, owner, owner).ToHashSet();
                foreach (var unit in now.Where(u => !applied.Contains(u)))
                    unit.Attrs[attr] = unit.Attr(attr) + value;
                foreach (var unit in applied.Where(u => !now.Contains(u)).ToList())
                    unit.Attrs[attr] = unit.Attr(attr) - value;
                applied.Clear();
                applied.UnionWith(now);
            }
        }

        // ───────────────────────── 발동 ─────────────────────────

        /// <summary>
        /// 아이템을 한 번 썼다. 게임 규칙(BazaarCardDealer.InvokeCombatCardEffects):
        /// 극대화는 쓸 때 한 번 굴리고 그 아이템 자신의 효과에만 붙는다(다른 카드가 "쓸 때마다" 발동한 효과는 극대화하지 않는다).
        /// 다중 시전은 자기 효과만 여러 번 하고, "아이템을 쓸 때"·"극대화할 때" 반응은 한 번만 일어난다.
        /// </summary>
        private void Fire(Unit source, int casts = 1)
        {
            // 조건은 모두 먼저 본 뒤 실행한다("처음 한 번만" 카운터가 같은 발동에서 먼저 올라가 버리지 않도록).
            var ready = new List<(JsonElement Ability, Unit Unit)>();
            foreach (var unit in _all)
            {
                foreach (var ability in unit.Abilities)
                {
                    var trigger = TriggerType(ability);
                    if (trigger is not ("TTriggerOnCardFired" or "TTriggerOnItemUsed"))
                        continue;
                    if (!SubjectMatches(ability, unit, source, defaultSelf: trigger == "TTriggerOnCardFired") ||
                        !Prerequisites(ability, unit))
                        continue;
                    ready.Add((ability, unit));
                }
            }
            foreach (var (ability, unit) in ready)
            {
                var own = ReferenceEquals(unit, source) && TriggerType(ability) == "TTriggerOnCardFired";
                for (var i = 0; i < (own ? casts : 1); i++)
                    Execute(ability, unit, source, 0, use: own);
            }

            // 극대화 성공 효과(예: 마법 융단 "극대화할 때 재사용 대기 −1초"): 쓸 때마다 확률을 쌓아 100%마다 한 번.
            var crit = Math.Clamp(source.Attr("CritChance"), 0, 100) / 100.0;
            if (crit > 0 && CanCrit(source))
            {
                source.CritAccumulated += crit;
                while (source.CritAccumulated >= 1 - 1e-9)
                {
                    source.CritAccumulated -= 1;
                    FireTrigger("TTriggerOnCardCritted", source, 0);
                }
            }
        }

        /// <summary>극대화할 수 있는 아이템: 쓸 때 피해 · 회복 · 보호막처럼 수치가 있는 효과를 낸다.</summary>
        private static bool CanCrit(Unit unit) => unit.Abilities.Any(a =>
            TriggerType(a) == "TTriggerOnCardFired" && a.TryGetProperty("Action", out var act) && act.ValueKind == JsonValueKind.Object &&
            Str(act, "$type") is "TActionPlayerDamage" or "TActionPlayerHeal" or "TActionPlayerShieldApply"
                or "TActionPlayerBurnApply" or "TActionPlayerPoisonApply" or "TActionPlayerRegenApply");

        /// <summary>"~할 때마다" 효과: 내 카드가 독·빙결 … 을 했을 때.</summary>
        /// <param name="onSelf">효과를 받은 쪽이 나면 true, 상대면 false, 모르면 null.
        /// 트리거의 Target(Self/Opponent)과 맞아야 발동한다("나에게 독을 걸 때"는 상대에게 건 독으로 발동하지 않는다).</param>
        private void Performed(Unit performer, string kind, int depth, bool? onSelf = null) =>
            FireTrigger("TTriggerOnCardPerformed" + kind, performer, depth, onSelf);

        /// <summary>카드가 한 일(피해 · 독 · 극대화 …)에 반응하는 능력을 모두 발동한다. Subject 가 그 카드를 가리켜야 한다.</summary>
        private void FireTrigger(string triggerName, Unit performer, int depth, bool? onSelf = null)
        {
            if (depth >= MaxDepth)
                return;
            var ready = new List<(JsonElement Ability, Unit Unit)>();
            foreach (var unit in _all)
            {
                foreach (var ability in unit.Abilities)
                {
                    if (TriggerType(ability) != triggerName)
                        continue;
                    if (!SubjectMatches(ability, unit, performer, defaultSelf: false) || !Prerequisites(ability, unit))
                        continue;
                    if (onSelf is { } self && ability.TryGetProperty("Trigger", out var trig) &&
                        trig.TryGetProperty("Target", out var who) && who.ValueKind == JsonValueKind.Object &&
                        Str(who, "TargetMode") is { } mode &&
                        (mode == "Self" && !self || mode == "Opponent" && self))
                        continue;
                    ready.Add((ability, unit));
                }
            }
            foreach (var (ability, unit) in ready)
                Execute(ability, unit, performer, depth + 1);
        }

        /// <param name="use">아이템 자신을 써서 나온 효과면 true(극대화가 붙는다).</param>
        private void Execute(JsonElement ability, Unit owner, Unit source, int depth, bool use = false)
        {
            if (!ability.TryGetProperty("Action", out var action) || action.ValueKind != JsonValueKind.Object)
                return;
            var type = Str(action, "$type") ?? "";
            switch (type)
            {
                case "TActionPlayerDamage":
                {
                    if (!TargetsOpponent(action))
                        return;
                    var dealt = Value(action, owner, source) * CritFactor(owner, use);
                    Add("피해", dealt);
                    var who = owner.Info.DisplayName ?? "?";
                    _byCard[who] = _byCard.GetValueOrDefault(who) + dealt;
                    _hits[who] = _hits.GetValueOrDefault(who) + 1;
                    // 흡혈: 준 피해만큼 내 체력을 회복한다(막자사발이 오른쪽 무기에 준다).
                    if (owner.Attr("Lifesteal") > 0)
                        Add("회복", dealt * Math.Min(1, owner.Attr("Lifesteal") / 100.0));
                    Performed(owner, "Damage", depth);
                    return;
                }
                case "TActionPlayerPoisonApply":
                {
                    var v = Value(action, owner, source);
                    var toOpponent = TargetsOpponent(action);
                    if (toOpponent)
                    {
                        _oppPoison += v;
                        Add("독", v);
                    }
                    else
                    {
                        _selfPoison += v;
                    }
                    Performed(owner, "Poison", depth, onSelf: !toOpponent);
                    return;
                }
                case "TActionPlayerBurnApply":
                {
                    var v = Value(action, owner, source);
                    _oppBurn += v;
                    Add("화상", v);
                    Performed(owner, "Burn", depth);
                    return;
                }
                case "TActionPlayerRegenApply":
                {
                    var v = Value(action, owner, source);
                    _selfRegen += v;
                    Add("재생", v);
                    Performed(owner, "Regen", depth);
                    return;
                }
                case "TActionPlayerShieldApply":
                    Add("보호막", Value(action, owner, source) * CritFactor(owner, use));
                    Performed(owner, "Shield", depth);
                    return;
                case "TActionPlayerHeal":
                    Add("회복", Value(action, owner, source) * CritFactor(owner, use));
                    Performed(owner, "Heal", depth);
                    return;
                case "TActionCardFreeze":
                case "TActionCardSlow":
                {
                    var freeze = type == "TActionCardFreeze";
                    var seconds = Value(action, owner, source) / 1000.0;
                    if (TargetsOpponentCards(action))
                    {
                        var count = Math.Max(1, owner.Attr(freeze ? "FreezeTargets" : "SlowTargets"));
                        Add(freeze ? "빙결" : "감속", seconds * count);
                    }
                    else
                    {
                        foreach (var target in Targets(action, owner, source))
                            target.SlowLeft += freeze ? 0 : seconds;
                    }
                    Performed(owner, freeze ? "Freeze" : "Slow", depth);
                    return;
                }
                case "TActionCardHaste":
                {
                    var seconds = Value(action, owner, source) / 1000.0;
                    foreach (var target in Targets(action, owner, source, owner.Attr("HasteTargets")))
                    {
                        target.HasteLeft += seconds;
                        Add("가속", seconds);
                    }
                    Performed(owner, "Haste", depth);
                    return;
                }
                case "TActionCardCharge":
                {
                    var ms = Value(action, owner, source);
                    foreach (var target in Targets(action, owner, source, owner.Attr("ChargeTargets")))
                    {
                        target.Charge += ms;
                        Add("충전", ms / 1000.0);
                    }
                    Performed(owner, "Charge", depth);
                    return;
                }
                case "TActionCardFlyingStart":
                case "TActionCardFlyingStop":
                {
                    // 비행 시작/종료(올리 · 마법 융단 …): 상태를 바꾸고, "날기 시작할 때" 효과와 비행 오라를 다시 본다.
                    var start = type == "TActionCardFlyingStart";
                    var changed = Targets(action, owner, source, Math.Max(1, owner.Attr("FlyingTargets")))
                        .Where(t => (t.Attr("Flying") > 0) != start).ToList();
                    foreach (var target in changed)
                        target.Attrs["Flying"] = start ? 1 : 0;
                    if (changed.Count == 0)
                        return;
                    RefreshFlyingAuras();
                    foreach (var target in changed)
                        FireTrigger(start ? "TTriggerOnCardStartedFlying" : "TTriggerOnCardStoppedFlying", target, depth);
                    return;
                }
                case "TActionCardReload":
                    foreach (var target in Targets(action, owner, source, owner.Attr("ReloadTargets")))
                        target.Ammo = target.Attr("AmmoMax");
                    Performed(owner, "Reload", depth);
                    return;
                case "TActionCardModifyAttribute":
                {
                    var attr = Str(action, "AttributeType");
                    if (attr is null)
                        return;
                    var value = Value(action, owner, source);
                    var multiply = Str(action, "Operation") == "Multiply";
                    foreach (var target in Targets(action, owner, source))
                        target.Attrs[attr] = multiply ? target.Attr(attr) * value : target.Attr(attr) + value;
                    return;
                }
                default:
                    _unsupported.Add(Name(owner, ability));
                    return;
            }
        }

        // ───────────────────────── 값 · 대상 · 조건 ─────────────────────────

        private static readonly Dictionary<string, string> ActionAttribute = new()
        {
            ["TActionPlayerDamage"] = "DamageAmount",
            ["TActionPlayerHeal"] = "HealAmount",
            ["TActionPlayerShieldApply"] = "ShieldApplyAmount",
            ["TActionPlayerPoisonApply"] = "PoisonApplyAmount",
            ["TActionPlayerBurnApply"] = "BurnApplyAmount",
            ["TActionPlayerRegenApply"] = "RegenApplyAmount",
            ["TActionCardFreeze"] = "FreezeAmount",
            ["TActionCardSlow"] = "SlowAmount",
            ["TActionCardHaste"] = "HasteAmount",
            ["TActionCardCharge"] = "ChargeAmount",
            ["TActionCardReload"] = "ReloadAmount",
        };

        private double Value(JsonElement action, Unit owner, Unit source)
        {
            foreach (var prop in new[] { "Value", "ReferenceValue" })
            {
                if (action.TryGetProperty(prop, out var value) && value.ValueKind == JsonValueKind.Object)
                    return Resolve(value, owner, source);
            }
            var type = Str(action, "$type") ?? "";
            return ActionAttribute.TryGetValue(type, out var attr) ? owner.Attr(attr) : 0;
        }

        private double Resolve(JsonElement value, Unit owner, Unit source)
        {
            var type = Str(value, "$type");
            double result;
            switch (type)
            {
                case "TFixedValue":
                    result = Num(value, "Value");
                    break;
                case "TReferenceValueCardAttribute":
                case "TReferenceValueCardAttributeUnscaled":
                {
                    var attr = Str(value, "AttributeType") ?? "";
                    var target = value.TryGetProperty("Target", out var t) && t.ValueKind == JsonValueKind.Object ? Targets(t, owner, source).FirstOrDefault() : owner;
                    result = (target ?? owner).Attr(attr);
                    if (result == 0)
                        result = Num(value, "DefaultValue");
                    break;
                }
                case "TReferenceValuePlayerAttribute":
                case "TReferenceValuePlayerAttributeUnscaled":
                {
                    // 상대 능력치는 모른다(기본값). 내 것은 지금 상태에서.
                    var opponent = value.TryGetProperty("Target", out var pt) && pt.ValueKind == JsonValueKind.Object &&
                                   Str(pt, "TargetMode") is "Opponent";
                    result = !opponent && _player.TryGetValue(Str(value, "AttributeType") ?? "", out var pv)
                        ? pv
                        : Num(value, "DefaultValue");
                    break;
                }
                default:
                    _unsupported.Add($"값 {type}");
                    return 0;
            }
            if (value.TryGetProperty("Modifier", out var mod) && mod.ValueKind == JsonValueKind.Object &&
                mod.TryGetProperty("Value", out var mv) && mv.ValueKind == JsonValueKind.Object)
            {
                var m = Resolve(mv, owner, source);
                result = Str(mod, "ModifyMode") switch
                {
                    "Multiply" => result * m,
                    "Add" => result + m,
                    "Divide" when m != 0 => result / m,
                    _ => result,
                };
            }
            return result;
        }

        private static bool TargetsOpponent(JsonElement action) =>
            !action.TryGetProperty("Target", out var t) || t.ValueKind != JsonValueKind.Object ||
            Str(t, "TargetMode") is not "Self";

        private static bool TargetsOpponentCards(JsonElement action) =>
            action.TryGetProperty("Target", out var t) && t.ValueKind == JsonValueKind.Object &&
            (Str(t, "TargetSection") ?? "").Contains("Opponent");

        /// <summary>대상 카드들. JSON의 Target 하나(또는 Action의 Target)를 내 보드 기준으로 푼다.</summary>
        private IEnumerable<Unit> Targets(JsonElement holder, Unit owner, Unit source, double count = 0)
        {
            if (holder.ValueKind != JsonValueKind.Object)
                return new[] { owner };
            var target = holder;
            if (holder.TryGetProperty("Target", out var inner) && inner.ValueKind == JsonValueKind.Object &&
                Str(holder, "$type") is { } ht && !ht.StartsWith("TTarget"))
                target = inner;
            var type = Str(target, "$type");
            var section = Str(target, "TargetSection") ?? "";
            var mode = Str(target, "TargetMode") ?? "";
            var excludeSelf = target.TryGetProperty("ExcludeSelf", out var ex) && ex.ValueKind == JsonValueKind.True;

            switch (type)
            {
                case "TTargetCardSelf":
                    return Matches(target, owner, owner) ? new[] { owner } : Array.Empty<Unit>();
                case "TTargetCardTriggerSource":
                    return new[] { source };
                case "TTargetCardPositional":
                {
                    if (owner.Index < 0)
                        return Array.Empty<Unit>();
                    var left = _board.ElementAtOrDefault(owner.Index - 1);
                    var right = _board.ElementAtOrDefault(owner.Index + 1);
                    IEnumerable<Unit?> picked = mode switch
                    {
                        "LeftCard" => new[] { left },
                        "RightCard" => new[] { right },
                        _ => new[] { left, right },
                    };
                    return picked.OfType<Unit>().Where(u => Matches(target, u, owner)).ToList();
                }
            }

            if (section.Contains("Opponent") || section is "SelectionSet")
                return Array.Empty<Unit>();
            var pool = _board.Where(u => !(excludeSelf && u == owner) && Matches(target, u, owner)).ToList();
            if (section == "SelfNeighbors" && owner.Index >= 0)
                pool = pool.Where(u => Math.Abs(u.Index - owner.Index) == 1).ToList();

            switch (type)
            {
                case "TTargetCardRandom":
                {
                    if (pool.Count == 0)
                        return pool;
                    var n = Math.Max(1, (int)Math.Round(count));
                    var result = new List<Unit>();
                    for (var i = 0; i < Math.Min(n, pool.Count); i++)
                        result.Add(pool[(_random++ + i) % pool.Count]);
                    return result.Distinct().ToList();
                }
                case "TTargetCardXMost":
                    if (pool.Count == 0)
                        return pool;
                    return new[] { mode.StartsWith("Left") ? pool.First() : pool.Last() };
                default:
                    return pool;
            }
        }

        private static bool Matches(JsonElement target, Unit unit, Unit owner) =>
            !target.TryGetProperty("Conditions", out var c) || c.ValueKind != JsonValueKind.Object || Condition(c, unit, owner);

        private static bool Condition(JsonElement c, Unit unit, Unit owner)
        {
            var isNot = c.TryGetProperty("IsNot", out var n) && n.ValueKind == JsonValueKind.True;
            bool result;
            switch (Str(c, "$type"))
            {
                case "TCardConditionalAnd":
                    return Items(c, "Conditions").All(x => Condition(x, unit, owner));
                case "TCardConditionalOr":
                    return Items(c, "Conditions").Any(x => Condition(x, unit, owner));
                case "TCardConditionalTag":
                case "TCardConditionalHiddenTag":
                {
                    var tags = Items(c, "Tags").Select(x => x.GetString() ?? "").ToList();
                    result = Str(c, "Operator") == "All" ? tags.All(unit.Tags.Contains) : tags.Any(unit.Tags.Contains);
                    break;
                }
                case "TCardConditionalSize":
                    result = Items(c, "Sizes").Any(x => x.GetString() == (unit.Info.Size ?? unit.Entry.Size));
                    break;
                case "TCardConditionalType":
                    result = Str(c, "CardType") == (unit.IsSkill ? "Skill" : "Item");
                    break;
                case "TCardConditionalTier":
                    result = Items(c, "Tiers").Any(x => x.GetString() == unit.Info.Tier);
                    break;
                case "TCardConditionalId":
                    result = Str(c, "Id") == unit.Entry.Id;
                    break;
                case "TCardConditionalHasEnchantment":
                {
                    var wanted = Str(c, "Enchantment");
                    result = wanted is null ? unit.Info.Enchantment is not null : unit.Info.Enchantment == wanted;
                    break;
                }
                case "TCardConditionalCanCrit":
                    result = unit.Attr("DamageAmount") > 0 || unit.Attr("HealAmount") > 0 || unit.Attr("ShieldApplyAmount") > 0 ||
                             unit.Attr("PoisonApplyAmount") > 0 || unit.Attr("BurnApplyAmount") > 0;
                    break;
                case "TCardConditionalAttribute":
                {
                    var attr = Str(c, "Attribute") ?? "";
                    var compare = c.TryGetProperty("ComparisonValue", out var cv) && cv.ValueKind == JsonValueKind.Object
                        ? (Str(cv, "$type") == "TFixedValue" ? Num(cv, "Value") : owner.Attr(Str(cv, "AttributeType") ?? ""))
                        : 0;
                    result = Compare(unit.Attr(attr), Str(c, "ComparisonOperator"), compare);
                    break;
                }
                default:
                    // 모르는 조건(무작위 판정, 상대 상태 등)은 맞는다고 본다.
                    result = true;
                    break;
            }
            return isNot ? !result : result;
        }

        /// <summary>능력의 전제 조건(예: "무기가 하나도 없으면"). 보드 기준으로 센다. 모르는 종류는 맞는다고 본다.</summary>
        private bool Prerequisites(JsonElement ability, Unit owner)
        {
            if (!ability.TryGetProperty("Prerequisites", out var pres) || pres.ValueKind != JsonValueKind.Array)
                return true;
            foreach (var pre in pres.EnumerateArray())
            {
                if (Str(pre, "$type") != "TPrerequisiteCardCount")
                    continue;
                var count = pre.TryGetProperty("Subject", out var subject) && subject.ValueKind == JsonValueKind.Object
                    ? Targets(subject, owner, owner, 99).Count()
                    : 0;
                if (!Compare(count, Str(pre, "Comparison"), Num(pre, "Amount")))
                    return false;
            }
            return true;
        }

        /// <summary>트리거의 Subject(누가 그 행동을 했을 때인지)가 이 카드와 맞는지.</summary>
        private bool SubjectMatches(JsonElement ability, Unit owner, Unit performer, bool defaultSelf)
        {
            if (!ability.TryGetProperty("Trigger", out var trigger) || trigger.ValueKind != JsonValueKind.Object ||
                !trigger.TryGetProperty("Subject", out var subject) || subject.ValueKind != JsonValueKind.Object)
                return defaultSelf ? performer == owner : !performer.IsSkill;
            if (Str(subject, "$type") == "TTargetCardSelf")
                return performer == owner;
            if ((Str(subject, "TargetSection") ?? "").Contains("Opponent"))
                return false;
            return Targets(subject, owner, performer, 99).Contains(performer);
        }

        private static bool Compare(double a, string? op, double b) => op switch
        {
            "Equal" => Math.Abs(a - b) < 1e-9,
            "NotEqual" => Math.Abs(a - b) >= 1e-9,
            "GreaterThan" => a > b,
            "GreaterThanOrEqual" => a >= b,
            "LessThan" => a < b,
            "LessThanOrEqual" => a <= b,
            _ => true,
        };

        private static string? TriggerType(JsonElement ability) =>
            ability.TryGetProperty("Trigger", out var t) && t.ValueKind == JsonValueKind.Object ? Str(t, "$type") : null;

        private static string Name(Unit owner, JsonElement ability) =>
            $"{owner.Info.DisplayName}: {Str(ability, "InternalName") ?? "?"}";

        private static string? Str(JsonElement e, string property) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString()
                : null;

        private static double Num(JsonElement e, string property) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.Number
                ? v.GetDouble()
                : 0;

        private static IEnumerable<JsonElement> Items(JsonElement e, string property) =>
            e.TryGetProperty(property, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : Enumerable.Empty<JsonElement>();
    }
}
