using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using AISV.Core.Group;
using AISV.Game.Approach;
using AISV.Game.Dialogue;
using AISV.Game.Net;
using AISV.Game.Npcs;
using HarmonyLib;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Menus;

namespace AISV.Game.Group;

/// <summary>
/// ChatBox.textBoxEnter 的后缀：本地玩家在游戏自带的聊天框里说了一句话（不是 / 命令），交给群聊流程，让身边的村民听见。
/// 只有自己打的字走这里，别的玩家发来的消息走 receiveChatMessage，不经过这个方法。
/// </summary>
public static class SayAloudPatch
{
	private static readonly Regex Emoji = new Regex("\\[\\d+\\]", RegexOptions.CultureInvariant);

	// 用过 /color 换了字色的玩家，游戏会在每句末尾加上“ [blue]”这样的颜色名。
	private static readonly Regex ColorTag = new Regex("\\s\\[[a-z_]+\\]$", RegexOptions.CultureInvariant);

	/// <summary>说出口的话（已去掉表情）。</summary>
	public static Action<string>? Handler { get; set; }

	private static ILog _log = NullLog.Instance;

	public static void Apply(Harmony harmony, ILog log)
	{
		_log = log;
		harmony.Patch(AccessTools.Method(typeof(ChatBox), nameof(ChatBox.textBoxEnter), new[] { typeof(string) }), postfix: new HarmonyMethod(typeof(SayAloudPatch), nameof(Postfix)));
	}

	/// <summary>能让村民听见的那部分：命令、只有表情的消息返回空；去掉表情和末尾的颜色名。</summary>
	public static string Spoken(string? text)
	{
		string t = (text ?? "").Trim();
		if (t.Length == 0 || t[0] == '/')
		{
			return "";
		}
		return Emoji.Replace(ColorTag.Replace(t, ""), " ").Trim();
	}

	private static void Postfix(string text_to_send)
	{
		try
		{
			string spoken = Spoken(text_to_send);
			if (spoken.Length > 0)
			{
				Handler?.Invoke(spoken);
			}
		}
		catch (Exception ex)
		{
			_log.Error("聊天框补丁出错：" + ex.Message);
		}
	}
}

public sealed record MapSyncLine(string Speaker, string Text, string Emotion = "neutral");

public sealed record MapSyncPayload(
	string LocationName,
	bool Active,
	string? SpeakerName,
	string? Text,
	List<string> MemberNames,
	string? Topic,
	List<MapSyncLine>? Lines = null,
	int RepliesLeft = 0,
	bool Thinking = false);

public sealed record MapSayPayload(
	long FarmerId,
	string FarmerName,
	string LocationName,
	float TileX,
	float TileY,
	string Text,
	string? TargetNpc = null);

/// <summary>联机地图群聊同步与异图（房主与农场帮手不在同一张地图时）的远端群聊托管。</summary>
public sealed class GroupMapNet
{
	public const string MapSyncOp = "group.map.sync";
	public const string MapSayOp = "group.map.say";

	private sealed class RemoteSession
	{
		public RemoteSession(GameLocation location, List<NPC> npcs, int replies, string shared)
		{
			Location = location;
			Npcs = npcs;
			RepliesLeft = replies;
			Shared = shared;
			LastActivityUtc = DateTime.UtcNow;
		}

		public GameLocation Location { get; }
		public List<NPC> Npcs { get; }
		public string Shared { get; }
		public int RepliesLeft { get; set; }
		public bool RoundInFlight { get; set; }
		public DateTime LastActivityUtc { get; set; }
		public DateTime? CloseAfterUtc { get; set; }
		public List<GroupLine> Transcript { get; } = new List<GroupLine>();
		public CancellationTokenSource Cancel { get; } = new CancellationTokenSource();
	}

	private readonly Func<ModConfig> _config;
	private readonly GroupChatAi _chat;
	private readonly GroupMaterial _material;
	private readonly Func<NPC, bool> _isEligible;
	private readonly ILog _log;
	private readonly Dictionary<string, RemoteSession> _sessions = new Dictionary<string, RemoteSession>(StringComparer.OrdinalIgnoreCase);

	public GroupMapNet(Func<ModConfig> config, GroupChatAi chat, GroupMaterial material, Func<NPC, bool> isEligible, ILog log)
	{
		_config = config;
		_chat = chat;
		_material = material;
		_isEligible = isEligible;
		_log = log;
	}

	public NetSync? Net { get; set; }

	public void Broadcast(string locationName, bool active, string? speakerName, string? text, IReadOnlyList<NPC> members, string? topic, IReadOnlyList<GroupLine>? lines = null, int repliesLeft = 0, bool thinking = false)
	{
		if (!Context.IsMainPlayer || Net == null || Net.Peers.Count == 0)
		{
			return;
		}
		List<string> memberNames = members.Select(n => n.Name).ToList();
		List<MapSyncLine>? payloadLines = lines is { Count: > 0 } ? lines.Select(l => new MapSyncLine(l.Speaker, l.Text, l.Emotion)).ToList() : null;
		Net.Broadcast(MapSyncOp, new MapSyncPayload(locationName, active, speakerName, text, memberNames, topic, payloadLines, repliesLeft, thinking));
	}

	public void ForwardSay(string text, string? targetNpc = null)
	{
		Farmer? player = Game1.player;
		GameLocation? loc = Game1.currentLocation;
		if (player == null || loc == null || Net is not { Linked: true } net)
		{
			return;
		}
		net.ToHost(MapSayOp, new MapSayPayload(player.UniqueMultiplayerID, player.Name ?? "", loc.NameOrUniqueName, player.Tile.X, player.Tile.Y, text.Trim(), targetNpc));
		_log.Debug($"群聊：已转发地图发言给房主（{loc.NameOrUniqueName}）。");
	}

	public List<NPC> FindNear(GameLocation loc, Vector2 tile, string? targetNpc)
	{
		int max = GroupRules.MaxMembers(_config().GroupTalkSize);
		List<NPC> result = new List<NPC>();
		if (!string.IsNullOrWhiteSpace(targetNpc) && Find(loc, targetNpc) is NPC target && _isEligible(target) && Vector2.Distance(target.Tile, tile) <= GroupRules.HearTiles)
		{
			result.Add(target);
		}
		Vector2 anchor = result.Count > 0 ? result[0].Tile : tile;
		float radius = result.Count > 0 ? GroupRules.PairTiles : GroupRules.SayTiles;
		foreach (NPC n in loc.characters.Where(n => !result.Contains(n) && _isEligible(n) && Vector2.Distance(n.Tile, anchor) <= radius).OrderBy(n => Vector2.Distance(n.Tile, anchor)))
		{
			if (result.Count >= max)
			{
				break;
			}
			result.Add(n);
		}
		return result;
	}

	public void HandleRemoteLocationSay(GameLocation loc, long farmerId, string farmerName, Vector2 tile, string text, string? targetNpc)
	{
		if (_sessions.TryGetValue(loc.NameOrUniqueName, out RemoteSession? existing))
		{
			if (existing.RoundInFlight || existing.RepliesLeft <= 0 || text.Length == 0)
			{
				return;
			}
			StartTurn(existing, farmerId, farmerName, text, saidAloud: false);
			return;
		}
		List<NPC> near = FindNear(loc, tile, targetNpc);
		if (near.Count < 2 && (near.Count == 0 || string.IsNullOrWhiteSpace(targetNpc)))
		{
			return;
		}
		RemoteSession rs = new RemoteSession(loc, near, GroupRules.Replies(_config().RepliesPerTalk), _material.Shared(farmerName));
		_sessions[loc.NameOrUniqueName] = rs;
		foreach (NPC n in near)
		{
			n.Halt();
		}
		StartTurn(rs, farmerId, farmerName, text, saidAloud: text.Length > 0 && string.IsNullOrWhiteSpace(targetNpc));
	}

	public void Tick()
	{
		if (_sessions.Count == 0)
		{
			return;
		}
		DateTime now = DateTime.UtcNow;
		List<RemoteSession>? toClose = null;
		foreach (RemoteSession rs in _sessions.Values)
		{
			if (rs.RoundInFlight)
			{
				foreach (NPC n in rs.Npcs)
				{
					if (n.currentLocation == rs.Location)
					{
						n.movementPause = Math.Max(n.movementPause, 400);
					}
				}
			}
			if ((rs.CloseAfterUtc.HasValue && now >= rs.CloseAfterUtc.Value) || (!rs.RoundInFlight && (now - rs.LastActivityUtc).TotalSeconds > 90))
			{
				(toClose ??= new List<RemoteSession>()).Add(rs);
			}
		}
		if (toClose != null)
		{
			foreach (RemoteSession rs in toClose)
			{
				Close(rs);
			}
		}
	}

	public void Reset()
	{
		foreach (RemoteSession rs in _sessions.Values)
		{
			rs.Cancel.Cancel();
			Broadcast(rs.Location.NameOrUniqueName, false, null, null, Array.Empty<NPC>(), null);
		}
		_sessions.Clear();
	}

	private void StartTurn(RemoteSession rs, long farmerId, string farmerName, string text, bool saidAloud)
	{
		bool opening = text.Length == 0;
		bool final = !opening && rs.RepliesLeft <= 1;
		if (!opening)
		{
			rs.Transcript.Add(new GroupLine(farmerName, text));
		}
		rs.RoundInFlight = true;
		rs.LastActivityUtc = DateTime.UtcNow;
		rs.CloseAfterUtc = null;
		Broadcast(rs.Location.NameOrUniqueName, true, opening ? null : farmerName, opening ? null : text, rs.Npcs, "player", null, rs.RepliesLeft, thinking: true);
		GroupRequest request = _material.Request(rs.Npcs, rs.Location, GroupSetting.OnMap, rs.Transcript, opening ? null : text, final, rs.Shared, farmerId, farmerName) with
		{
			AmongThemselves = true,
			FarmerDistance = 2,
			FarmerJoined = true,
			Addressed = opening ? new List<string>() : GroupRules.Addressed(text, rs.Npcs.Select(n => (n.Name, _material.Display(n.Name)))),
			SaidAloud = saidAloud && rs.Transcript.Count == 1
		};
		Dictionary<string, string> display = rs.Npcs.ToDictionary(n => n.Name, n => _material.Display(n.Name), StringComparer.OrdinalIgnoreCase);
		CancellationToken ct = rs.Cancel.Token;
		Task.Run(async () =>
		{
			GroupTurn? turn = null;
			try
			{
				turn = await _chat.TurnAsync(request, n => display.TryGetValue(n, out string? d) ? d : null, ct).ConfigureAwait(false);
			}
			catch (OperationCanceledException)
			{
			}
			catch (Exception ex)
			{
				_log.Warn("联机地图群聊生成台词出错：" + ex.Message);
			}
			MainThread.Run(() => OnReply(rs, farmerId, farmerName, text, turn));
		});
	}

	private void OnReply(RemoteSession rs, long farmerId, string farmerName, string text, GroupTurn? turn)
	{
		if (!_sessions.TryGetValue(rs.Location.NameOrUniqueName, out RemoteSession? current) || current != rs)
		{
			return;
		}
		rs.RoundInFlight = false;
		rs.LastActivityUtc = DateTime.UtcNow;
		if (turn == null || turn.Lines.Count == 0)
		{
			Close(rs);
			return;
		}
		rs.Transcript.AddRange(turn.Lines);
		if (text.Length > 0)
		{
			rs.RepliesLeft = Math.Max(0, rs.RepliesLeft - 1);
			GameDate today = GameState.Today;
			Farmer? remoteTarget = farmerId != 0 && farmerId != (Game1.player?.UniqueMultiplayerID ?? 0) ? Game1.GetPlayer(farmerId) : null;
			foreach (NPC npc in rs.Npcs)
			{
				List<GroupLine> own = turn.Lines.Where(l => string.Equals(l.Speaker, npc.Name, StringComparison.OrdinalIgnoreCase)).ToList();
				turn.Friendship.TryGetValue(npc.Name, out int raw);
				int points = _material.Relationships.ClampInteraction(raw);
				_material.Log.Add(npc.Name, new ConversationEntry
				{
					Day = today.Day,
					Season = today.Season,
					Year = today.Year,
					Farmer = farmerName,
					Setting = "group",
					FarmerReply = text,
					Comeback = string.Join(" ", own.Select(l => l.Text)),
					Face = own.LastOrDefault()?.Emotion ?? "neutral",
					HeartPoints = points,
					Company = rs.Npcs.Where(o => o != npc).Select(o => o.Name).ToList()
				});
				if (points != 0 && remoteTarget != null && remoteTarget.friendshipData != null && remoteTarget.friendshipData.ContainsKey(npc.Name))
				{
					Relationships.ChangeFriendship(remoteTarget, npc.Name, points);
				}
			}
		}
		Broadcast(rs.Location.NameOrUniqueName, true, turn.Lines[0].Speaker, turn.Lines[0].Text, rs.Npcs, "reply", turn.Lines, rs.RepliesLeft);
		if (Game1.currentLocation == rs.Location)
		{
			foreach (GroupLine line in turn.Lines)
			{
				if (Find(rs.Location, line.Speaker) is NPC npc)
				{
					NpcSpeech.Say(npc, line.Text);
				}
			}
		}
		if (rs.RepliesLeft <= 0)
		{
			bool cjk = LocalizedContentManager.CurrentLanguageCode is LocalizedContentManager.LanguageCode.zh or LocalizedContentManager.LanguageCode.ja or LocalizedContentManager.LanguageCode.ko;
			double totalMs = turn.Lines.Sum(l => GroupRules.ReadingMs(l.Text, cjk)) + 3000;
			rs.CloseAfterUtc = DateTime.UtcNow.AddMilliseconds(totalMs);
		}
	}

	private void Close(RemoteSession rs)
	{
		if (_sessions.Remove(rs.Location.NameOrUniqueName))
		{
			rs.Cancel.Cancel();
			Broadcast(rs.Location.NameOrUniqueName, false, null, null, Array.Empty<NPC>(), null);
		}
	}

	private static NPC? Find(GameLocation location, string name) => location.characters.FirstOrDefault(n => ApproachCoordinator.IsVillager(n) && string.Equals(n.Name, name, StringComparison.OrdinalIgnoreCase));
}
