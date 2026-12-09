using System;
using AISV.Core.Compat;
using AISV.Core.Config;
using AISV.Core.Social.Gossip;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Mod;

/// <summary>给其他 mod 用的接口：通过 SMAPI 的 <c>ModRegistry.GetApi</c> 取得。</summary>
public interface IAiStardewValleyApi
{
	/// <summary>
	/// 交一条今天发生的事，当晚整理八卦时一起考虑。只有房主端在存档里才收；玩家关掉“接受其他 mod 的八卦”或今天已满时也不收。
	/// </summary>
	/// <param name="text">发生了什么，一句话。</param>
	/// <param name="ownerModId">交这条素材的 mod 的 UniqueID。</param>
	/// <returns>收下了返回 true。</returns>
	bool AddRumorNote(string text, string ownerModId);

	/// <summary>注册一件由外部 Mod 提供的镇上拍卖会拍品。</summary>
	bool RegisterAuctionLot(string ownerModId, string itemQualifiedId, string title, int reservePrice, string? storyHint = null);

	/// <summary>注册一条镇民议事会议题供村民讨论。</summary>
	bool RegisterCouncilIssue(string ownerModId, string issueId, string title, string summary);

	/// <summary>为指定 NPC 注入临时上下文提示（持续 1 到 14 游戏日）。</summary>
	bool InjectTemporaryContext(string ownerModId, string npcName, string contextNote, int durationDays = 1);

	/// <summary>动态声明某位 NPC 暂不接受 AI 驱动。</summary>
	bool RegisterNpcOptOut(string ownerModId, string npcName, string? reason = null);

	/// <summary>查询某位 NPC 是否已通过开放 API 动态退出 AI 驱动。</summary>
	bool IsNpcOptedOut(string npcName);

	/// <summary>返回当前开放 API 版本号。</summary>
	string GetApiVersion();
}

public sealed class AiStardewValleyApi : IAiStardewValleyApi
{
	private const string CurrentApiVersion = "0.8.1";

	private readonly GossipBook? _gossip;
	private readonly OpenApiRegistry _registry;
	private readonly Func<ModConfig>? _getConfig;

	internal AiStardewValleyApi(GossipBook gossip)
		: this(gossip, null, null)
	{
	}

	internal AiStardewValleyApi(GossipBook? gossip, OpenApiRegistry? registry = null, Func<ModConfig>? config = null)
	{
		_gossip = gossip;
		_registry = registry ?? OpenApiRegistry.Shared;
		_getConfig = config;
	}

	private bool ExtensionsEnabled => _getConfig?.Invoke().OpenApiExtensionsOn ?? true;

	public bool AddRumorNote(string text, string ownerModId)
		=> _gossip != null && Context.IsWorldReady && Context.IsMainPlayer && _gossip.AddThirdPartyNote(text, ownerModId);

	public bool RegisterAuctionLot(string ownerModId, string itemQualifiedId, string title, int reservePrice, string? storyHint = null)
	{
		if (!ExtensionsEnabled
			|| string.IsNullOrWhiteSpace(ownerModId)
			|| string.IsNullOrWhiteSpace(itemQualifiedId)
			|| string.IsNullOrWhiteSpace(title))
		{
			return false;
		}
		return _registry.RegisterAuctionLot(ownerModId, itemQualifiedId, title, reservePrice, storyHint ?? "");
	}

	public bool RegisterCouncilIssue(string ownerModId, string issueId, string title, string summary)
	{
		if (!ExtensionsEnabled
			|| string.IsNullOrWhiteSpace(ownerModId)
			|| string.IsNullOrWhiteSpace(issueId)
			|| string.IsNullOrWhiteSpace(title))
		{
			return false;
		}
		return _registry.RegisterCouncilIssue(ownerModId, issueId, title, summary ?? "");
	}

	public bool InjectTemporaryContext(string ownerModId, string npcName, string contextNote, int durationDays = 1)
	{
		if (!Context.IsWorldReady
			|| Game1.Date == null
			|| !ExtensionsEnabled
			|| string.IsNullOrWhiteSpace(ownerModId)
			|| string.IsNullOrWhiteSpace(npcName)
			|| string.IsNullOrWhiteSpace(contextNote))
		{
			return false;
		}
		int clampedDays = Math.Clamp(durationDays, 1, 14);
		int today = Math.Max(0, Game1.Date.TotalDays);
		int expiresTotalDay = today + clampedDays - 1;
		return _registry.InjectTemporaryContext(ownerModId, npcName, contextNote, expiresTotalDay);
	}

	public bool RegisterNpcOptOut(string ownerModId, string npcName, string? reason = null)
	{
		if (!ExtensionsEnabled
			|| string.IsNullOrWhiteSpace(ownerModId)
			|| string.IsNullOrWhiteSpace(npcName))
		{
			return false;
		}
		return _registry.RegisterNpcOptOut(ownerModId, npcName, reason ?? "");
	}

	public bool IsNpcOptedOut(string npcName)
		=> !string.IsNullOrWhiteSpace(npcName) && _registry.IsOptedOut(npcName, out _);

	public string GetApiVersion() => CurrentApiVersion;
}
