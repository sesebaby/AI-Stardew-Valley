using System;
using System.Collections.Generic;
using AISV.Core.Config;
using AISV.Core.Dialogue;
using AISV.Core.Looks;
using AISV.Core.Messenger;
using AISV.Core.Romance;
using AISV.Core.Text;
using AISV.Core.World;
using AISV.Game.Dialogue;
using AISV.Game.Looks;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Game.Outings;

public sealed partial class FormalDateService
{
	private readonly Dictionary<string, DateDressRequest> _pendingDressRequests = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, int> _issuedDressRequestDay = new(StringComparer.OrdinalIgnoreCase);
	private bool _activeDateDressBonusApplied;
	private string? _beachLockedPartnerName;

	/// <summary>海滩/姜岛约会期间锁定伴侣原版 <c>_Beach</c> 外观的零耦合回调（注入自 <see cref="ResortAttireService"/>）。</summary>
	public Action<string, bool>? SetBeachAttireLock { get; set; }

	/// <summary>沙漠节换装元数据提供者（可选，供约会穿搭采样复用）。</summary>
	public Func<long, (bool FromDesert, string Theme, int Day)>? DesertMakeoverMetaProvider { get; set; }

	/// <summary>当前进行中的正式约会所对应的穿搭心愿。</summary>
	public DateDressRequest? ActiveDateDressRequest { get; private set; }

	/// <summary>当前进行中的正式约会中，玩家穿搭是否命中伴侣心愿。</summary>
	public bool IsActiveDateDressMatched { get; private set; }

	/// <summary>当前约会因情侣装/主题穿搭匹配获得的实际评分加成值。</summary>
	public int ActiveDateDressBonusDelta { get; private set; }

	/// <summary>查询某位村民当前有效的约会穿搭心愿（供 <see cref="MaterialFactory.ActiveDressRequestProvider"/> 注入）。</summary>
	public DateDressRequest? GetActiveDressRequest(string? npcName)
	{
		if (string.IsNullOrWhiteSpace(npcName))
		{
			return null;
		}
		string key = npcName.Trim();
		if (ActiveDateDressRequest != null && string.Equals(ActiveDateDressRequest.NpcName, key, StringComparison.OrdinalIgnoreCase))
		{
			return ActiveDateDressRequest;
		}
		if (!_pendingDressRequests.TryGetValue(key, out DateDressRequest? req) || req == null)
		{
			return null;
		}
		int today = Context.IsWorldReady ? GameState.Today.TotalDays : 0;
		if (today > 0 && req.TargetDay > 0 && req.TargetDay < today)
		{
			_pendingDressRequests.Remove(key);
			return null;
		}
		return req;
	}

	/// <summary>检查当前本地农夫穿戴是否已满足指定约会穿搭心愿（供出游面板预览与开场判定复用）。</summary>
	public bool DoesCurrentOutfitMatchDressRequest(DateDressRequest? request)
	{
		if (request == null || !Context.IsWorldReady || Game1.player == null)
		{
			return false;
		}
		Farmer player = Game1.player;
		(bool FromDesert, string Theme, int Day) meta = DesertMakeoverMetaProvider?.Invoke(player.UniqueMultiplayerID) ?? (false, "", 0);
		OutfitSnapshot outfit = ResortAttireService.SamplePlayerOutfit(player, meta.FromDesert, meta.Theme, meta.Day);
		return request.Matches(outfit);
	}

	/// <summary>
	/// 为指定恋人与约会场地生成约会穿搭心愿，并通过信使消息或轻提示通知玩家（每日每位伙伴幂等只发 1 次）。
	/// 可在出游界面预览选人、预约约会确认或直接发起正式约会时调用。
	/// </summary>
	public DateDressRequest? IssueDressRequest(string npcName, FormalVenueId venue, int? targetDay = null, bool sendMessenger = true)
	{
		if (string.IsNullOrWhiteSpace(npcName) || !Context.IsWorldReady)
		{
			return null;
		}
		ModConfig cfg = _config();
		if (!cfg.ModOn || !cfg.FormalDatesOn || !cfg.EnableFashionEcosystem)
		{
			return null;
		}

		string cleanNpc = npcName.Trim();
		int day = targetDay ?? GameState.Today.TotalDays;
		if (_pendingDressRequests.TryGetValue(cleanNpc, out DateDressRequest? existing)
			&& existing != null
			&& existing.TargetDay == day)
		{
			if (!existing.Sent)
			{
				DeliverDressRequestNotice(cleanNpc, existing, sendMessenger, day);
			}
			return existing;
		}

		int seed = unchecked((int)Game1.uniqueIDForThisGame + day * 53 + (int)venue * 17);
		DateDressRequest request = FormalDateRules.PickDressRequest(cleanNpc, venue, seed, day);
		_pendingDressRequests[cleanNpc] = request;
		DeliverDressRequestNotice(cleanNpc, request, sendMessenger, day);
		return request;
	}

	private void DeliverDressRequestNotice(string npcName, DateDressRequest request, bool sendMessenger, int day)
	{
		if (request.Sent || string.IsNullOrWhiteSpace(request.DisplayPrompt))
		{
			return;
		}
		if (_issuedDressRequestDay.TryGetValue(npcName, out int lastDay) && lastDay == day)
		{
			request.Sent = true;
			return;
		}
		bool sentSms = false;
		if (sendMessenger && Messenger != null && MessengerRules.HasPhone(npcName))
		{
			try
			{
				if (Messenger.RecordTextedFirst(npcName, request.DisplayPrompt, TextKind.SmallTalk))
				{
					Messenger.Arrived(npcName, request.DisplayPrompt);
					sentSms = true;
				}
			}
			catch (Exception ex)
			{
				_log.Debug($"发送约会穿搭心愿短信跳过（{npcName}）：{ex.Message}");
			}
		}
		request.Sent = true;
		_issuedDressRequestDay[npcName] = day;
		// 发送信使短信后不再重复弹完整长心愿 Toast，仅在未走短信（sendMessenger == false 或无手机兜底）时轻提示。
		if (!sentSms)
		{
			string display = _npcs.Names.Display(npcName);
			string toast = Tr.Get("date.dress.wishHint", "{{name}}的约会穿搭心愿：{{wish}}", ("name", display), ("wish", request.DisplayPrompt));
			OnShowHudToast?.Invoke(toast);
		}
	}

	private void OnFormalDateStartedDressHook(NPC npc, FormalVenueId venue, FormalDateSession session)
	{
		LockPartnerBeachAttire(npc.Name, venue);

		ActiveDateDressRequest = null;
		IsActiveDateDressMatched = false;
		ActiveDateDressBonusDelta = 0;
		_activeDateDressBonusApplied = false;

		ModConfig cfg = _config();
		if (!cfg.ModOn || !cfg.EnableFashionEcosystem || Game1.player == null)
		{
			return;
		}

		int today = GameState.Today.TotalDays;
		DateDressRequest? request = GetActiveDressRequest(npc.Name)
			?? IssueDressRequest(npc.Name, venue, today, sendMessenger: true);
		if (request == null)
		{
			return;
		}

		bool matched = DoesCurrentOutfitMatchDressRequest(request);

		ActiveDateDressRequest = request;
		IsActiveDateDressMatched = matched;

		if (matched)
		{
			string matchedNote = "\n情侣装默契: 农夫特意穿了约定好的衣服赴约，开场与拍立得题字请点出这份心意。";
			session.MemoryBrief = AppendMemoryNote(session.MemoryBrief, matchedNote);
			npc.doEmote(20);
			OnShowHudToast?.Invoke(Tr.Get("date.dress.matchedToast", "{{name}}一眼看出你特意穿了约定好的衣服！（约会评分 +15%）", ("name", session.NpcDisplay)));
			_log.Info($"正式约会情侣装命中：{session.NpcDisplay}（心愿={request.ColorTag}/{request.Keyword}/{request.AccessoryHint}）。");
		}
		else
		{
			string wishNote = $"\n穿搭心愿: {request.ColorTag}/{request.Keyword}";
			session.MemoryBrief = AppendMemoryNote(session.MemoryBrief, wishNote);
		}
	}

	private void OnFormalDateCompletingDressHook(FormalDateSession session)
	{
		if (!IsActiveDateDressMatched || _activeDateDressBonusApplied)
		{
			return;
		}
		int baseScore = session.Score;
		int bonusDelta = FormalDateRules.ComputeDressBonusDelta(baseScore, matched: true);
		session.Score = FormalDateRules.ApplyDressBonus(baseScore, matched: true);
		ActiveDateDressBonusDelta = bonusDelta;
		_activeDateDressBonusApplied = true;

		string defaultVenueCaption = FormalDateRules.DefaultVenueCaption(session.Venue);
		string currentCaption = (session.AiCaption ?? "").Trim();
		if (currentCaption.Length == 0 || string.Equals(currentCaption, defaultVenueCaption, StringComparison.OrdinalIgnoreCase))
		{
			session.AiCaption = Tr.Get("date.dress.polaroidCaption", "特意穿了约定好的衣服");
		}
		else if (!MentionsOutfit(currentCaption))
		{
			string tag = Tr.Get("date.dress.polaroidTag", "·约定穿搭");
			if (currentCaption.Length + tag.Length <= FormalDateRules.MaxPolaroidCaptionChars)
			{
				session.AiCaption = currentCaption + tag;
			}
			else if (tag.Length < FormalDateRules.MaxPolaroidCaptionChars)
			{
				string prefix = FormalDateRules.SafeSlice(currentCaption, Math.Max(1, FormalDateRules.MaxPolaroidCaptionChars - tag.Length)).TrimEnd();
				session.AiCaption = prefix + tag;
			}
			else
			{
				session.AiCaption = FormalDateRules.SafeSlice(tag.TrimStart(' ', '·', '-', '—'), FormalDateRules.MaxPolaroidCaptionChars);
			}
		}
		_log.Info($"正式约会情侣装加成已生效：{session.NpcDisplay}，评分 {baseScore} → {session.Score}（+{bonusDelta}）。");
	}

	private void OnFormalDateCompletedDressHook(FormalDateSession session, PolaroidEntry entry, GameDate today)
	{
		_pendingDressRequests.Remove(session.NpcName);
		if (!IsActiveDateDressMatched)
		{
			return;
		}
		string note = Tr.Get(
			"date.dress.ledgerNote",
			"约会时农夫特意穿了约定好的衣服，{{name}}十分开心（情侣装加成 +{{bonus}} 分，留念《{{caption}}》）。",
			("name", session.NpcDisplay),
			("bonus", ActiveDateDressBonusDelta),
			("caption", entry.Caption));
		Social?.Feelings.AddKeyMemory(session.NpcName, note, today);
	}

	private void OnProposalStartedDressHook(NPC npc, FormalVenueId venue)
	{
		LockPartnerBeachAttire(npc.Name, venue);
	}

	private void OnFormalDateEndedDressHook()
	{
		if (!string.IsNullOrEmpty(_beachLockedPartnerName))
		{
			string lockedName = _beachLockedPartnerName;
			_beachLockedPartnerName = null;
			try
			{
				SetBeachAttireLock?.Invoke(lockedName, false);
			}
			catch (Exception ex)
			{
				_log.Debug($"解除 {lockedName} 约会海滩装锁定跳过：{ex.Message}");
			}
		}
		ActiveDateDressRequest = null;
		IsActiveDateDressMatched = false;
		ActiveDateDressBonusDelta = 0;
		_activeDateDressBonusApplied = false;
	}

	private void OnDayStartedDressHook()
	{
		if (!Context.IsWorldReady)
		{
			return;
		}
		int today = GameState.Today.TotalDays;
		if (_pendingDressRequests.Count > 0)
		{
			List<string>? expired = null;
			foreach (KeyValuePair<string, DateDressRequest> kv in _pendingDressRequests)
			{
				if (kv.Value == null || (kv.Value.TargetDay > 0 && kv.Value.TargetDay < today))
				{
					expired ??= new List<string>();
					expired.Add(kv.Key);
				}
			}
			if (expired != null)
			{
				for (int i = 0; i < expired.Count; i++)
				{
					_pendingDressRequests.Remove(expired[i]);
				}
			}
		}
		if (_issuedDressRequestDay.Count > 0)
		{
			List<string>? oldIssued = null;
			foreach (KeyValuePair<string, int> kv in _issuedDressRequestDay)
			{
				if (kv.Value < today)
				{
					oldIssued ??= new List<string>();
					oldIssued.Add(kv.Key);
				}
			}
			if (oldIssued != null)
			{
				for (int i = 0; i < oldIssued.Count; i++)
				{
					_issuedDressRequestDay.Remove(oldIssued[i]);
				}
			}
		}
	}

	private void OnReturnedToTitleDressHook()
	{
		_pendingDressRequests.Clear();
		_issuedDressRequestDay.Clear();
		OnFormalDateEndedDressHook();
	}

	private void LockPartnerBeachAttire(string npcName, FormalVenueId venue)
	{
		if (!IsBeachVenue(venue) || string.IsNullOrWhiteSpace(npcName))
		{
			return;
		}
		_beachLockedPartnerName = npcName;
		try
		{
			SetBeachAttireLock?.Invoke(npcName, true);
		}
		catch (Exception ex)
		{
			_log.Debug($"锁定 {npcName} 约会海滩装跳过：{ex.Message}");
		}
	}

	private static bool IsBeachVenue(FormalVenueId venue) =>
		venue is FormalVenueId.BeachSunset or FormalVenueId.IslandGetaway;

	private static string AppendMemoryNote(string? existing, string note)
	{
		string baseText = (existing ?? "").Trim();
		if (string.IsNullOrWhiteSpace(note))
		{
			return baseText;
		}
		int cap = FormalDateRules.MaxMemoryBriefChars;
		if (baseText.Length + note.Length <= cap)
		{
			return baseText + note;
		}
		int keep = Math.Max(0, cap - note.Length);
		if (keep == 0)
		{
			return note.Length <= cap ? note.TrimStart() : note.TrimStart()[..cap];
		}
		return baseText[..keep].TrimEnd() + note;
	}

	private static bool MentionsOutfit(string caption)
	{
		return caption.Contains("衣", StringComparison.Ordinal)
			|| caption.Contains("装", StringComparison.Ordinal)
			|| caption.Contains("穿", StringComparison.Ordinal)
			|| caption.Contains("约定", StringComparison.Ordinal)
			|| caption.Contains("搭", StringComparison.Ordinal)
			|| caption.Contains("帽", StringComparison.Ordinal)
			|| caption.Contains("outfit", StringComparison.OrdinalIgnoreCase)
			|| caption.Contains("dress", StringComparison.OrdinalIgnoreCase);
	}
}
