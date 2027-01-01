using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using BazaarGameShared.Domain.Core;
using BazaarGameShared.Domain.Core.Types;
using TheBazaar;
using ClientCard = BazaarGameClient.Domain.Models.Cards.Card;
using ClientItemCard = BazaarGameClient.Domain.Models.Cards.ItemCard;

namespace BazaarAdvisor.Plugin;

/// <summary>
/// TheBazaar.Data(게임 클라이언트가 들고 있는 현재 런 상태)를 앱이 읽을 JSON으로 바꾼다.
/// 외부 JSON 라이브러리 없이 직접 쓴다(게임의 Newtonsoft 버전에 묶이지 않도록).
///
/// 읽는 곳:
///  - Data.Run            : Day/Hour/승패, Player(Hero, Attributes, Hand, Stash, Skills)
///  - Data.CurrentState   : StateName(Choice/Encounter/LevelUp/Loot/Pedestal...), 리롤 비용,
///                          SelectionSet(지금 고를 수 있는 카드들의 InstanceId)
///  - Data.Entities       : InstanceId → Card (SelectionSet의 카드 내용을 찾는 데 씀)
/// </summary>
internal static class StateSerializer
{
    private static Action<string?>? _onArtKey;

    // 앱이 표시하거나 추천에 쓰는 플레이어 속성만 골라 보낸다.
    private static readonly EPlayerAttributeType[] PlayerAttributes =
    {
        EPlayerAttributeType.Gold, EPlayerAttributeType.Income, EPlayerAttributeType.Level,
        EPlayerAttributeType.Experience, EPlayerAttributeType.Health, EPlayerAttributeType.HealthMax,
        EPlayerAttributeType.HealthRegen, EPlayerAttributeType.Prestige, EPlayerAttributeType.Shield,
        // 카르녹 분노: 영웅마다 최대치 · 격노 시간이 달라 시뮬에 넘긴다.
        EPlayerAttributeType.RageMax, EPlayerAttributeType.EnragedDurationMax,
    };

    /// <param name="onArtKey">상태에 나온 카드마다 ArtKey를 넘겨 그림 내보내기를 예약한다.</param>
    public static string Serialize(Action<string?>? onArtKey = null)
    {
        _onArtKey = onArtKey;
        var w = new JsonWriter();
        w.BeginObject();
        w.Prop("schema", 1);

        // 첫 화면에서는 끝난 런이 Data.Run 에 남아 있다(1일차로 보임): 런이 아니라 고른 캐릭터만 보낸다.
        var menu = HeroPick.AtMenu();
        var run = menu ? null : Data.Run;
        var state = menu ? null : Data.CurrentState;
        var player = run?.Player;
        w.Prop("inRun", run != null && player != null);
        w.Prop("atMenu", menu);
        if (menu && HeroPick.Selected() is { } picked)
            w.Prop("hero", picked);
        w.Prop("heroName", HeroPick.Name(run != null && player != null ? player.Hero.ToString() : null));

        if (run != null && player != null)
        {
            w.Prop("hero", player.Hero.ToString());
            w.Prop("day", (long)run.Day);
            w.Prop("hour", (long)run.Hour);
            w.Prop("victories", (long)run.Victories);
            w.Prop("losses", (long)run.Losses);

            w.Key("attributes");
            w.BeginObject();
            var attrs = player.Attributes;
            if (attrs != null)
            {
                foreach (var type in PlayerAttributes)
                {
                    if (attrs.TryGetValue(type, out var value))
                        w.Prop(type.ToString(), value);
                }
            }
            w.EndObject();

            w.Key("board");
            WriteCards(w, player.Hand?.GetItems(), BazaarGameShared.Domain.Core.Types.EInventorySection.Hand);

            // 레벨에 따라 열린 보드 칸. 게임은 칸마다 열림 여부(0/1) 10개를 준다(Lv2 = [0,0,1,1,1,1,1,1,0,0]).
            w.Key("unlockedSockets");
            w.BeginArray();
            try
            {
                if (player.Hand?.Container is BazaarGameShared.Domain.Cards.SocketedContainer container)
                {
                    foreach (var socket in container.GetUnlockedSockets())
                        w.Number(Convert.ToInt32(socket));
                }
            }
            catch
            {
                // 옛 게임 버전 등: 비워 두면 앱이 10칸으로 본다.
            }
            w.EndArray();

            w.Key("stash");
            WriteCards(w, player.Stash?.GetItems(), BazaarGameShared.Domain.Core.Types.EInventorySection.Stash);

            w.Key("skills");
            w.BeginArray();
            if (player.Skills != null)
            {
                foreach (var skill in player.Skills)
                    WriteCard(w, skill);
            }
            w.EndArray();

            // 전투 기록용: 지금(또는 방금) 싸우는 상대. NPC든 플레이어든 Run.Opponent에 보드가 들어 있다.
            w.Prop("inCombat", Data.IsInCombat);
            w.Prop("inPostCombat", Data.IsInPostCombat);
            var opponent = run.Opponent;
            if (opponent != null)
            {
                w.Key("opponent");
                w.BeginObject();
                try
                {
                    // NPC(Common) 전투엔 직전 PvP 상대가 남아 있으므로 이름을 쓰지 않는다.
                    var pvp = Data.SimPvpOpponent;
                    if (pvp != null && opponent.Hero.ToString() != "Common")
                    {
                        w.Prop("name", pvp.Name);
                        w.Prop("level", (long)pvp.Level);
                    }
                }
                catch
                {
                    // NPC 전투에는 없을 수 있다.
                }
                w.Prop("hero", opponent.Hero.ToString());
                w.Key("attributes");
                w.BeginObject();
                var oppAttrs = opponent.Attributes;
                if (oppAttrs != null)
                {
                    foreach (var type in PlayerAttributes)
                    {
                        if (oppAttrs.TryGetValue(type, out var value))
                            w.Prop(type.ToString(), value);
                    }
                }
                w.EndObject();
                w.Key("board");
                WriteCards(w, opponent.Hand?.GetItems());
                w.Key("skills");
                w.BeginArray();
                if (opponent.Skills != null)
                {
                    foreach (var skill in opponent.Skills)
                        WriteCard(w, skill);
                }
                w.EndArray();
                w.EndObject();
            }
        }

        if (state != null)
        {
            w.Prop("state", state.StateName.ToString());
            w.Prop("encounterId", state.CurrentEncounterId);
            if (state.RerollCost.HasValue)
                w.Prop("rerollCost", (long)state.RerollCost.Value);
            if (state.RerollsRemaining.HasValue)
                w.Prop("rerollsRemaining", (long)state.RerollsRemaining.Value);
            var rules = state.SelectionContextRules;
            if (rules != null)
            {
                w.Prop("canSelectMultiple", rules.CanSelectMultiple);
                w.Prop("selectionIsFree", rules.SelectionIsFree);
                w.Prop("canExit", rules.CanExit);
            }

            w.Key("selection");
            w.BeginArray();
            var entities = Data.Entities;
            if (state.SelectionSet != null && entities != null)
            {
                foreach (var id in state.SelectionSet)
                {
                    if (id != null && entities.TryGetValue(new InstanceId(id), out var card) && card != null)
                        WriteCard(w, card);
                }
            }
            w.EndArray();
        }

        w.Prop("autoOn", PickSource.AutoOn);
        w.Key("pickedBy");
        w.BeginObject();
        foreach (var pick in PickSource.Done(state?.SelectionSet))
            w.Prop(pick.Key, pick.Value);
        w.EndObject();

        w.EndObject();
        return w.ToString();
    }

    /// <param name="section">내 보드 · 보관함이면 그 줄. 이동이 꼬여 다른 줄로 간 카드가 목록에 남아 있으면 뺀다(같은 카드가 두 번 나와 추천이 틀어진다).</param>
    private static void WriteCards(JsonWriter w, IEnumerable<BazaarGameShared.Domain.Cards.ICard>? cards,
        BazaarGameShared.Domain.Core.Types.EInventorySection? section = null)
    {
        w.BeginArray();
        if (cards != null)
        {
            foreach (var c in cards)
            {
                if (section is not null && c is BazaarGameClient.Domain.Models.Cards.ItemCard { Section: { } actual } && actual != section)
                    continue;
                if (c is ClientCard card)
                    WriteCard(w, card);
            }
        }
        w.EndArray();
    }

    private static void WriteCard(JsonWriter w, ClientCard card)
    {
        w.BeginObject();
        w.Prop("id", card.InstanceId.Value);
        w.Prop("templateId", card.TemplateId.ToString());

        var template = card.Template;
        string? title = null;
        try
        {
            title = template?.Localization?.Title?.Text;
        }
        catch
        {
            // 일부 카드는 로컬라이즈 정보가 없다. 내부 이름으로 대신한다.
        }
        w.Prop("name", string.IsNullOrEmpty(title) ? template?.InternalName : title);
        w.Prop("internalName", template?.InternalName);
        var artKey = template?.ArtKey;
        w.Prop("artKey", artKey);
        _onArtKey?.Invoke(artKey);

        w.Prop("type", card.Type.ToString());
        w.Prop("tier", card.Tier.ToString());
        w.Prop("size", card.Size.ToString());
        if (card.LeftSocketId.HasValue)
            w.Prop("socket", (long)Convert.ToInt32(card.LeftSocketId.Value));
        if (card.Section.HasValue)
            w.Prop("section", card.Section.Value.ToString());
        if (card is ClientItemCard item && item.Enchantment.HasValue)
            w.Prop("enchantment", item.Enchantment.Value.ToString());

        var attrs = card.Attributes;
        if (attrs != null)
        {
            if (attrs.TryGetValue(ECardAttributeType.BuyPrice, out var buy))
                w.Prop("buyPrice", buy);
            if (attrs.TryGetValue(ECardAttributeType.SellPrice, out var sell))
                w.Prop("sellPrice", sell);

            // 카드의 지금 능력치 전부(퀘스트 진행 Quest_N, 이벤트로 받은 영구 강화 등).
            w.Key("attributes");
            w.BeginObject();
            foreach (var pair in attrs)
                w.Prop(pair.Key.ToString(), pair.Value);
            w.EndObject();
        }

        w.Key("heroes");
        w.BeginArray();
        if (card.Heroes != null)
        {
            foreach (var h in card.Heroes)
                w.Value(h.ToString());
        }
        w.EndArray();

        w.Key("tags");
        w.BeginArray();
        if (card.Tags != null)
        {
            foreach (var t in card.Tags)
                w.Value(t.ToString());
        }
        w.EndArray();

        w.EndObject();
    }

    /// <summary>쉼표 처리만 신경 쓰는 최소한의 JSON 작성기.</summary>
    private sealed class JsonWriter
    {
        private readonly StringBuilder _sb = new();
        private readonly Stack<bool> _first = new();

        public void BeginObject() { Separator(); _sb.Append('{'); _first.Push(true); }
        public void EndObject() { _sb.Append('}'); _first.Pop(); }
        public void BeginArray() { Separator(); _sb.Append('['); _first.Push(true); }
        public void EndArray() { _sb.Append(']'); _first.Pop(); }

        public void Key(string key)
        {
            Separator();
            WriteString(key);
            _sb.Append(':');
            // 키 다음 값에는 쉼표를 붙이지 않는다.
            _pendingValue = true;
        }

        public void Prop(string key, string? value) { Key(key); Value(value); }
        public void Prop(string key, long value) { Key(key); Raw(value.ToString(CultureInfo.InvariantCulture)); }
        public void Prop(string key, bool value) { Key(key); Raw(value ? "true" : "false"); }

        public void Number(long value) { Raw(value.ToString(CultureInfo.InvariantCulture)); }

        public void Value(string? value)
        {
            Separator();
            if (value == null)
                _sb.Append("null");
            else
                WriteString(value);
        }

        private void Raw(string text) { Separator(); _sb.Append(text); }

        private bool _pendingValue;

        private void Separator()
        {
            if (_pendingValue)
            {
                _pendingValue = false;
                return;
            }
            if (_first.Count == 0)
                return;
            if (_first.Peek())
            {
                _first.Pop();
                _first.Push(false);
            }
            else
            {
                _sb.Append(',');
            }
        }

        private void WriteString(string s)
        {
            _sb.Append('"');
            foreach (var ch in s)
            {
                switch (ch)
                {
                    case '"': _sb.Append("\\\""); break;
                    case '\\': _sb.Append("\\\\"); break;
                    case '\n': _sb.Append("\\n"); break;
                    case '\r': _sb.Append("\\r"); break;
                    case '\t': _sb.Append("\\t"); break;
                    default:
                        if (ch < 0x20)
                            _sb.Append("\\u").Append(((int)ch).ToString("x4"));
                        else
                            _sb.Append(ch);
                        break;
                }
            }
            _sb.Append('"');
        }

        public override string ToString() => _sb.ToString();
    }
}
