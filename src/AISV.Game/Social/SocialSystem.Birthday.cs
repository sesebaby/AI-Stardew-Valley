using AISV.Core.Outings;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AISV.Core.Ai;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using AISV.Core.Gifts;
using AISV.Core.Persona;
using AISV.Core.Prompts;
using AISV.Core.Social;
using AISV.Core.Social.Diary;
using AISV.Core.Social.Drama;
using AISV.Core.Social.Gossip;
using AISV.Core.Social.Letters;
using AISV.Core.Social.Personality;
using AISV.Core.Social.Web;
using AISV.Core.Storage;
using AISV.Core.Stories;
using AISV.Core.Text;
using AISV.Core.World;
using AISV.Game.Dialogue;
using AISV.Game.Npcs;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Game.Social;

/// <summary>农夫生日：村民的来信和短信、生日当天的开场白。</summary>
public sealed partial class SocialSystem
{
	private void PlayerBirthday(GameDate today)
	{
		PlayerProfile? sheet = _store()?.Get(PlayerProfile.Path, PlayerProfile.Doc);
		if (sheet == null || !sheet.HasBirthday || !BirthdayRules.IsBirthday(sheet.BornSeason, sheet.BornDay, today.Season, today.Day))
		{
			return;
		}
		List<BirthdayCandidate> candidates = BirthdayCandidates();
		if (candidates.Count == 0)
		{
			return;
		}
		List<string> letterSenders = BirthdayLetterSenders(candidates, today);
		PlanBirthdayTexts(candidates, letterSenders, today);
	}

	private List<string> BirthdayLetterSenders(List<BirthdayCandidate> candidates, GameDate today)
	{
		string trigger = BirthdayRules.LetterTrigger(today.Year);
		List<string> sent = Letters.Queued.Where(l => l.Cause == trigger).Select(l => l.From).ToList();
		if (sent.Count > 0 || !_config().MailOn)
		{
			return sent;
		}
		int count = BirthdayRules.SenderCount(_random.NextDouble());
		IReadOnlyList<BirthdayCandidate> senders = BirthdayRules.PickLetterSenders(candidates, count, Enumerable.Range(0, 3).Select(_ => _random.NextDouble()).ToList());
		string player = Player;
		foreach (BirthdayCandidate s in senders)
		{
			BirthdayTone tone = BirthdayRules.ToneOf(s.Spouse, s.Partner);
			string body = BirthdayLetters.Body(tone, BirthdayRules.VariantIndex(_random.NextDouble()), player);
			if (body.Length == 0 || !_npcs.IsEnabled(s.NpcName))
			{
				continue;
			}
			NPC? npc = GameState.FindNpc(s.NpcName);
			if (npc == null)
			{
				continue;
			}
			int gift = Safe("挑生日礼物", () => LetterGifts.Pick(npc, Letters.Queued, _config()), -1);
			QueuedLetter? letter = Letters.Add(s.NpcName, trigger, BirthdayLetters.Subject(player), body, gift, today);
			if (letter == null)
			{
				continue;
			}
			AttachAiGift(letter, $"{trigger}：{letter.Title}");
			string itemName = LetterGiftName(letter);
			Feelings.AddKeyMemory(s.NpcName, itemName.Length > 0 ? $"{Dates.Label(today)}，我给{player}寄了生日信，还附上了{itemName}。" : $"{Dates.Label(today)}，我给{player}寄了生日信。", today);
			_log.Info($"今天是 {player} 的生日：{s.NpcName} 寄来生日信。");
			sent.Add(s.NpcName);
		}
		return sent;
	}

	/// <summary>生日当天上午要发的祝福消息（信使取走后按时间发）。</summary>
	private void PlanBirthdayTexts(List<BirthdayCandidate> candidates, IEnumerable<string> letterSenders, GameDate today)
	{
		if (_birthdayTextDay == today.TotalDays)
		{
			return;
		}
		_birthdayTextDay = today.TotalDays;
		_birthdayTexts.Clear();
		IReadOnlyList<BirthdayCandidate> senders = BirthdayRules.PickTextSenders(candidates, letterSenders, BirthdayRules.SenderCount(_random.NextDouble()), Enumerable.Range(0, 3).Select(_ => _random.NextDouble()).ToList());
		IReadOnlyList<int> times = BirthdayRules.PlanTextTimes(senders.Count, senders.Select(_ => _random.NextDouble()).ToList());
		for (int i = 0; i < senders.Count; i++)
		{
			string text = BirthdayLetters.Text(BirthdayRules.ToneOf(senders[i].Spouse, senders[i].Partner), BirthdayRules.VariantIndex(_random.NextDouble()), Player);
			if (text.Length > 0)
			{
				_birthdayTexts.Add((senders[i].NpcName, text, times[i]));
			}
		}
		if (_birthdayTexts.Count > 0)
		{
			_log.Debug("生日祝福消息安排好了：" + string.Join("、", _birthdayTexts.Select(t => $"{t.Npc} {t.Time}")));
		}
	}

	/// <summary>取走今天的生日祝福消息安排（取过就清空）。</summary>
	public IReadOnlyList<(string Npc, string Text, int Time)>? TakeBirthdayTexts()
	{
		if (_birthdayTextDay != GameState.Today.TotalDays || _birthdayTexts.Count == 0)
		{
			return null;
		}
		List<(string, string, int)> plan = _birthdayTexts.ToList();
		_birthdayTexts.Clear();
		return plan;
	}

	public void RecordBirthdayTexted(string npc)
	{
		GameDate today = GameState.Today;
		if (_textedDay != today.TotalDays)
		{
			_textedDay = today.TotalDays;
			_textedToday.Clear();
		}
		_textedToday.Add(npc);
		Feelings.AddKeyMemory(npc, $"{Dates.Label(today)}，我用信使给{Player}发了生日祝福。", today);
	}

	private bool TextedToday(string npc) => _textedDay == GameState.Today.TotalDays && _textedToday.Contains(npc);

	private List<BirthdayCandidate> BirthdayCandidates()
	{
		Farmer player = Game1.player;
		Dictionary<string, BirthdayCandidate> found = new Dictionary<string, BirthdayCandidate>(StringComparer.OrdinalIgnoreCase);
		foreach (NPC n in Utility.getAllCharacters())
		{
			if (n == null || !n.IsVillager || string.IsNullOrWhiteSpace(n.Name) || found.ContainsKey(n.Name) || !player.friendshipData.TryGetValue(n.Name, out Friendship? f) || f == null || !_npcs.IsEnabled(n.Name))
			{
				continue;
			}
			bool spouse = f.IsMarried() && !f.IsRoommate() && string.Equals(player.spouse, n.Name, StringComparison.OrdinalIgnoreCase);
			bool partner = !spouse && (f.IsDating() || f.IsEngaged());
			found[n.Name] = new BirthdayCandidate(n.Name, player.getFriendshipHeartLevelForNPC(n.Name), AISV.Core.Messenger.MessengerRules.HasPhone(n.Name), partner, spouse);
		}
		return found.Values.ToList();
	}

	/// <summary>农夫生日当天，这位村民的开场白提示（寄过的信、附的礼物）。不是生日时为空。</summary>
	public string BirthdayOpening(string npc)
	{
		(bool Today, QueuedLetter? Letter) b = BirthdayState(npc);
		return b.Today ? BirthdayRules.OpeningBlock(Display(npc), Player, LetterGiftName(b.Letter), b.Letter != null, TextedToday(npc)) : "";
	}

	/// <summary>农夫生日当天，回复时额外的要求。不是生日时为空。</summary>
	public string BirthdayReply(string npc)
	{
		(bool Today, QueuedLetter? Letter) b = BirthdayState(npc);
		return b.Today ? BirthdayRules.ReplyBlock(Display(npc), Player, LetterGiftName(b.Letter), b.Letter != null, TextedToday(npc)) : "";
	}

	public bool IsPlayerBirthday()
	{
		PlayerProfile? sheet = _store()?.Get(PlayerProfile.Path, PlayerProfile.Doc);
		GameDate today = GameState.Today;
		return sheet != null && sheet.HasBirthday && BirthdayRules.IsBirthday(sheet.BornSeason, sheet.BornDay, today.Season, today.Day);
	}

	private (bool Today, QueuedLetter? Letter) BirthdayState(string npc)
	{
		if (string.IsNullOrWhiteSpace(npc) || !IsPlayerBirthday())
		{
			return (false, null);
		}
		return (true, Letters.Find(npc, BirthdayRules.LetterTrigger(Game1.year)));
	}
}
