using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using AISV.Core.Config;
using AISV.Core.Dialogue;
using AISV.Core.Persona;
using AISV.Core.Prompts;
using AISV.Core.Storage;

namespace AISV.Core.Social.Personality;

/// <summary>
/// 性格演变和关系图（bonds/temperament.json）。
/// 聊天后读出性格信号慢慢改性格；农夫示好时可能引出私下的心动；村民之间的事改他们的关系。只在主线程用。
/// </summary>
public sealed class PersonalityBook
{
	public const string Path = "bonds/temperament.json";

	private static readonly DocumentType<PersonalityData> Doc = new DocumentType<PersonalityData>("性格演变", 2, () => new PersonalityData(), UpgradeData);

	private readonly Func<DocumentStore?> _store;

	private readonly Func<ModConfig> _config;

	private readonly Func<string, bool> _npcEnabled;

	private readonly Func<string, string> _display;

	private DocumentStore? _normalizedFor;

	public PersonalityBook(Func<DocumentStore?> store, Func<ModConfig> config, Func<string, bool> npcEnabled, Func<string, string> display)
	{
		_store = store;
		_config = config;
		_npcEnabled = npcEnabled;
		_display = display;
	}

	private bool Enabled => _config().TemperamentShifts;

	public NpcPersonalityState? Find(string npc) => Data().Villagers.FirstOrDefault(s => string.Equals(s.Npc, npc, StringComparison.OrdinalIgnoreCase));

	public IReadOnlyList<RelationshipEdgeState> Edges => Data().Ties;

	/// <summary>村民人生改两人的关系：取出这条边（没有就建），改完调 <see cref="Changed"/>。</summary>
	public RelationshipEdgeState Tie(string a, string b) => RelationshipGraph.GetOrCreate(Data().Ties, a, b);

	public void Changed() => Dirty();

	/// <summary>聊完一轮：读信号、改性格；示好时再看私下的心动。</summary>
	public void AfterExchange(string npc, string playerText, string? proposedAction, string npcLine, NpcReaction reaction, int hearts, bool isAdult, int today)
	{
		if (!Enabled || string.IsNullOrWhiteSpace(npc))
		{
			return;
		}
		PersonalityData d = Data();
		InteractionSignal signal = InteractionSignals.Extract(npc, playerText, proposedAction, npcLine, reaction, hearts, today);
		NpcPersonalityState state = GetOrCreate(d, npc);
		bool changed = PersonalityEvolution.Apply(npc, state, signal);
		RelationshipEdgeState farmer = RelationshipGraph.GetOrCreate(d.Ties, npc, RelationshipGraph.Farmer);
		if (changed | RomanceDiscovery.Apply(state, farmer, signal, _config(), hearts, isAdult, _display(npc)))
		{
			PersonalityEvolution.UpdateSummary(state);
		}
		// 关系边可能新建了：不管性格变没变都写回。
		Dirty();
	}

	/// <summary>村民之间的一件事改两人的关系（两人都开着 AI 时）。</summary>
	public bool AfterMoment(SocialMomentEffect m)
	{
		if (!Enabled || !_npcEnabled(m.Npc1) || !_npcEnabled(m.Npc2))
		{
			return false;
		}
		bool changed = RelationshipGraph.ApplyMoment(Data().Ties, m, _config(), _display);
		if (changed)
		{
			Dirty();
		}
		return changed;
	}

	public void AdvanceDay(GameDate today) => AdvanceDay(today.TotalDays);

	public void AdvanceDay(int totalDay)
	{
		if (!Enabled)
		{
			return;
		}
		bool changed = false;
		foreach (NpcPersonalityState s in Data().Villagers)
		{
			changed |= PersonalityEvolution.AdvanceDay(s.Npc, s, totalDay);
		}
		if (changed)
		{
			Dirty();
		}
	}

	/// <summary>记录一次重大的性格转折点（如深聊、心事件）：永久微调该维度的有效基准线（单次 ±0.15，累计 ±0.30）。</summary>
	public bool RecordTurningPoint(string npc, string traitKey, float shift, string reason, GameDate today, bool isPrivate = false)
		=> RecordTurningPoint(npc, traitKey, shift, reason, today.TotalDays, isPrivate);

	public bool RecordTurningPoint(string npc, string traitKey, float shift, string reason, int totalDay, bool isPrivate = false)
	{
		if (!Enabled || string.IsNullOrWhiteSpace(npc) || string.IsNullOrWhiteSpace(traitKey))
		{
			return false;
		}
		float clampedShift = Math.Clamp(shift, -PersonalityEvolution.MaxTurningPointShift, PersonalityEvolution.MaxTurningPointShift);
		if (Math.Abs(clampedShift) < 0.0001f && string.IsNullOrWhiteSpace(reason))
		{
			return false;
		}
		PersonalityData d = Data();
		NpcPersonalityState state = GetOrCreate(d, npc);
		TraitAnchor anchor = PersonalityAnchors.For(npc, traitKey);
		PersonalityTraitState trait = PersonalityEvolution.Trait(state, traitKey, anchor);
		trait.BaselineShift = Math.Clamp(trait.BaselineShift + clampedShift, -PersonalityEvolution.MaxBaselineShift, PersonalityEvolution.MaxBaselineShift);
		float effectiveBaseline = Math.Clamp(anchor.Baseline + trait.BaselineShift, anchor.MinCap, anchor.MaxCap);
		float diff = effectiveBaseline - trait.Level;
		float nudge = Math.Abs(diff) <= 0.001f ? 0f : Math.Sign(diff) * Math.Min(Math.Abs(diff), Math.Max(0.03f, Math.Abs(clampedShift) * 0.5f));
		trait.Level = Math.Clamp(trait.Level + nudge, anchor.MinCap, anchor.MaxCap);
		trait.ChangedOn = totalDay;
		if (!string.IsNullOrWhiteSpace(reason))
		{
			trait.Why = reason.Trim();
		}
		state.UpdatedOn = totalDay;
		if (state.LastDriftDay <= 0 && totalDay > 0)
		{
			state.LastDriftDay = totalDay;
		}
		string text = string.IsNullOrWhiteSpace(reason) ? $"{PersonalityEvolution.TraitName(traitKey)}发生了转变。" : reason.Trim();
		state.TurningPoints.Insert(0, new PersonalityMilestone
		{
			Id = $"tp_{traitKey.Trim().ToLowerInvariant()}_{totalDay}_{state.TurningPoints.Count}",
			OnDay = totalDay,
			Text = text,
			Private = isPrivate
		});
		state.TurningPoints = state.TurningPoints.OrderByDescending(m => m.OnDay).Take(8).ToList();
		PersonalityEvolution.UpdateSummary(state);
		Dirty();
		return true;
	}

	/// <summary>返回这位村民 7 个性格维度的当前值、先天基准、当前有效基准与软上下限（按固定顺序，供界面绘制漂移条）。</summary>
	public IReadOnlyList<PersonalityBarSnapshot> GetDriftBars(string npc)
	{
		NpcPersonalityState? state = string.IsNullOrWhiteSpace(npc) ? null : Find(npc) ?? Find(BuiltInPersonas.Canonical(npc));
		List<PersonalityBarSnapshot> bars = new List<PersonalityBarSnapshot>(PersonalityAnchors.TraitKeys.Count);
		foreach (string key in PersonalityAnchors.TraitKeys)
		{
			TraitAnchor anchor = PersonalityAnchors.For(npc, key);
			float effectiveBaseline = anchor.Baseline;
			float level = anchor.Baseline;
			if (state != null && state.Traits.TryGetValue(key, out PersonalityTraitState? trait))
			{
				float shift = Math.Clamp(trait.BaselineShift, -PersonalityEvolution.MaxBaselineShift, PersonalityEvolution.MaxBaselineShift);
				effectiveBaseline = Math.Clamp(anchor.Baseline + shift, anchor.MinCap, anchor.MaxCap);
				level = Math.Clamp(trait.Level, anchor.MinCap, anchor.MaxCap);
			}
			bars.Add(new PersonalityBarSnapshot(key, PersonalityEvolution.TraitName(key), level, anchor.Baseline, effectiveBaseline, anchor.MinCap, anchor.MaxCap));
		}
		return bars;
	}

	/// <summary>对话提示词里的性格演变块（包在资料标记里：里面有玩家触发的文字）。</summary>
	public string PromptBlock(string npc)
	{
		if (!Enabled)
		{
			return "";
		}
		string self = SelfBlock(Find(npc), _display(npc));
		string graph = RelationshipGraph.PromptBlock(Data().Ties, npc, _npcEnabled, _display);
		string joined = string.Join("\n", new[] { self, graph }.Where(b => b.Length > 0));
		return joined.Length == 0 ? "" : PromptText.Wrap("PERSONALITY_EVOLUTION", joined, 2400);
	}

	internal static string SelfBlock(NpcPersonalityState? s, string display)
	{
		if (s == null)
		{
			return "";
		}
		List<(string Key, float Delta)> driftedTraits = s.Traits
			.Select(p => (Key: p.Key, Delta: p.Value.Level - PersonalityAnchors.For(s.Npc, p.Key).Baseline))
			.Where(x => Math.Abs(x.Delta) >= 0.08f)
			.OrderByDescending(x => Math.Abs(x.Delta))
			.ToList();
		bool traits = driftedTraits.Count > 0;
		bool identity = s.Identity.Stage is not ("" or "unexplored") || s.Identity.QuietMoments.Count > 0;
		if (!traits && s.Pressures.Count == 0 && s.TurningPoints.Count == 0 && !identity)
		{
			return "";
		}
		if (string.IsNullOrWhiteSpace(s.SelfPortrait))
		{
			PersonalityEvolution.UpdateSummary(s);
		}
		StringBuilder sb = new StringBuilder();
		sb.AppendLine($"{display}在这个存档里慢慢起的变化（只作潜台词）：");
		if (!string.IsNullOrWhiteSpace(s.SelfPortrait))
		{
			sb.AppendLine("- 现在的情绪走向：" + s.SelfPortrait);
		}
		foreach ((string key, float delta) in driftedTraits.Take(2))
		{
			float a = Math.Abs(delta);
			string how = a >= 0.55f ? "大幅" : a >= 0.28f ? "明显" : "稍微";
			sb.AppendLine($"- {PersonalityEvolution.TraitName(key)}{how}{(delta >= 0 ? "上升" : "下降")}了。");
		}
		foreach (PersonalityModifier m in s.Pressures.OrderByDescending(m => m.Strength).Take(1))
		{
			sb.AppendLine("- 最近的情绪压力：" + m.Text);
		}
		PersonalityMilestone? turn = s.TurningPoints.OrderByDescending(m => m.OnDay).FirstOrDefault();
		if (turn != null)
		{
			sb.AppendLine("- 重要的转折：" + turn.Text);
		}
		if (identity)
		{
			sb.AppendLine($"- 私下的感情探索（只做连续性）：阶段={s.Identity.Stage}，标签={s.Identity.RomanticLabel}。");
			foreach (string note in s.Identity.QuietMoments.Take(2))
			{
				sb.AppendLine("- 私下的心事：" + note);
			}
			sb.AppendLine("- 除非上下文明确说这位村民自己选择说出来，否则不要公开、贴标签或透露这些私下的想法。");
		}
		sb.AppendLine("这些只是慢慢的人物成长：通过语气、分寸、在意什么、怎么选择表现出来。");
		sb.AppendLine("不要提到这段说明，不要引用里面的说法，也别把它们变成聊天话题。");
		return sb.ToString().Trim();
	}

	public void Reset() => _normalizedFor = null;

	private static NpcPersonalityState GetOrCreate(PersonalityData d, string npc)
	{
		NpcPersonalityState? s = d.Villagers.FirstOrDefault(x => string.Equals(x.Npc, npc, StringComparison.OrdinalIgnoreCase));
		if (s == null)
		{
			s = new NpcPersonalityState { Npc = npc };
			d.Villagers.Add(s);
		}
		return s;
	}

	private PersonalityData Data()
	{
		DocumentStore? store = _store();
		if (store == null)
		{
			return new PersonalityData();
		}
		PersonalityData d = store.Get(Path, Doc);
		if (!ReferenceEquals(_normalizedFor, store))
		{
			_normalizedFor = store;
			d.Villagers = (d.Villagers ?? new List<NpcPersonalityState>()).Where(s => !string.IsNullOrWhiteSpace(s.Npc)).ToList();
			foreach (NpcPersonalityState s in d.Villagers)
			{
				Normalize(s);
			}
			d.Ties ??= new List<RelationshipEdgeState>();
			foreach (RelationshipEdgeState e in d.Ties)
			{
				RelationshipGraph.Normalize(e);
			}
		}
		return d;
	}

	private static void Normalize(NpcPersonalityState s)
	{
		s.Traits = new Dictionary<string, PersonalityTraitState>(s.Traits ?? new Dictionary<string, PersonalityTraitState>(), StringComparer.OrdinalIgnoreCase);
		foreach ((string key, PersonalityTraitState t) in s.Traits)
		{
			TraitAnchor anchor = PersonalityAnchors.For(s.Npc, key);
			t.BaselineShift = Math.Clamp(t.BaselineShift, -PersonalityEvolution.MaxBaselineShift, PersonalityEvolution.MaxBaselineShift);
			t.Level = Math.Clamp(t.Level, anchor.MinCap, anchor.MaxCap);
		}
		if (s.LastDriftDay <= 0 && s.UpdatedOn > 0)
		{
			s.LastDriftDay = s.UpdatedOn;
		}
		s.Pressures ??= new List<PersonalityModifier>();
		s.TurningPoints ??= new List<PersonalityMilestone>();
		s.Identity ??= new NpcIdentityProfile();
		s.Identity.ConfidedIn = new HashSet<string>(s.Identity.ConfidedIn ?? new HashSet<string>(), StringComparer.OrdinalIgnoreCase);
		s.Identity.QuietMoments ??= new List<string>();
		s.Identity.Stage = string.IsNullOrWhiteSpace(s.Identity.Stage) ? "unexplored" : s.Identity.Stage;
		s.Identity.RomanticLabel = string.IsNullOrWhiteSpace(s.Identity.RomanticLabel) ? "unknown" : s.Identity.RomanticLabel;
		s.Identity.SexualLabel = string.IsNullOrWhiteSpace(s.Identity.SexualLabel) ? "unknown" : s.Identity.SexualLabel;
		s.Identity.RomanticSignals = Math.Max(0, s.Identity.RomanticSignals);
		s.SelfPortrait ??= "";
		s.InnerConflict ??= "";
	}

	internal static JsonNode UpgradeData(JsonNode node, int fromVersion)
	{
		if (fromVersion < 2 && node is JsonObject root && root["villagers"] is JsonArray villagers)
		{
			foreach (JsonNode? item in villagers)
			{
				if (item is not JsonObject v)
				{
					continue;
				}
				if (!v.ContainsKey("last_drift_day"))
				{
					int updated = v["updated_on"]?.GetValue<int>() ?? 0;
					v["last_drift_day"] = updated;
				}
				if (v["traits"] is JsonObject traits)
				{
					foreach (KeyValuePair<string, JsonNode?> kv in traits)
					{
						if (kv.Value is JsonObject t && !t.ContainsKey("baseline_shift"))
						{
							t["baseline_shift"] = 0f;
						}
					}
				}
			}
		}
		return node;
	}

	private void Dirty() => _store()?.MarkDirty(Path);
}
