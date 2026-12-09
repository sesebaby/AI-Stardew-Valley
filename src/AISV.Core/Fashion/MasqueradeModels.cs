using System;
using System.Collections.Generic;
using AISV.Core.Storage;

namespace AISV.Core.Fashion;

/// <summary>星落餐吧换装舞会阶段常量（与联机快照 <see cref="FashionStateSnapshot.MasqueradePhase"/> 共享）。</summary>
public static class MasqueradePhase
{
	public const string Scheduled = "Scheduled";

	public const string Gathering = "Gathering";

	public const string Runway = "Runway";

	public const string Judging = "Judging";

	public const string Awarded = "Awarded";

	public const string Closed = "Closed";

	public static string Normalize(string? phase)
	{
		if (string.IsNullOrWhiteSpace(phase))
		{
			return Closed;
		}
		return phase.Trim().ToLowerInvariant() switch
		{
			"scheduled" => Scheduled,
			"gathering" => Gathering,
			"runway" => Runway,
			"judging" => Judging,
			"awarded" => Awarded,
			_ => Closed
		};
	}

	public static bool IsLivePhase(string? phase)
	{
		string norm = Normalize(phase);
		return norm is Gathering or Runway or Judging or Awarded;
	}

	public static bool CanAcceptEntries(string? phase)
	{
		string norm = Normalize(phase);
		return norm is Gathering or Runway;
	}
}

/// <summary>单套换装舞会主题定义（纯 Core，包含真实校验过的原版 (H) 帽饰 ID）。</summary>
public sealed record MasqueradeThemeSpec(
	string Id,
	string Title,
	string Hint,
	string[] Keywords,
	string[] SuggestedHatIds);

/// <summary>单名舞会走秀参赛者（农夫或居民）的穿搭与评分记录。</summary>
public sealed class MasqueradeEntryRecord
{
	public string ActorId { get; set; } = "";

	public string DisplayName { get; set; } = "";

	public bool IsFarmer { get; set; }

	public long FarmerId { get; set; }

	public string OutfitSummary { get; set; } = "";

	public string HatId { get; set; } = "";

	public string ShirtId { get; set; } = "";

	public string ShirtName { get; set; } = "";

	public string ShirtColorHex { get; set; } = "";

	public string PantsId { get; set; } = "";

	public string PantsName { get; set; } = "";

	public string PantsColorHex { get; set; } = "";

	public int QueueOrder { get; set; }

	public int Score { get; set; }

	public int Rank { get; set; }

	public string JudgeComment { get; set; } = "";
}

/// <summary>单晚星落餐吧换装舞会完整档期、走秀队列、评奖与大合影记录。</summary>
public sealed class MasqueradeNightRecord
{
	public string NightId { get; set; } = "";

	public int TotalDay { get; set; }

	public int Year { get; set; } = 1;

	public string Season { get; set; } = "spring";

	public int Day { get; set; } = 1;

	public string ThemeId { get; set; } = "";

	public string ThemeTitle { get; set; } = "";

	public string Venue { get; set; } = "Saloon";

	public int AnchorX { get; set; } = 24;

	public int AnchorY { get; set; } = 19;

	public string Phase { get; set; } = MasqueradePhase.Scheduled;

	public List<MasqueradeEntryRecord> Entries { get; set; } = new();

	public string WinnerId { get; set; } = "";

	public string WinnerName { get; set; } = "";

	public string GroupPhotoKey { get; set; } = "";

	public bool Awarded { get; set; }

	public string SettlementId { get; set; } = "";
}

/// <summary>换装舞会全镇持久化档案（<c>world/masquerade.json</c>，由房主权威写盘并随村级文档同步）。</summary>
public sealed class MasqueradeBook
{
	public const string Path = "world/masquerade.json";

	public const int MaxHistory = 24;

	public const int MaxAwardedSettlementIds = 64;

	public static readonly DocumentType<MasqueradeBook> Doc = new("换装舞会档案", 1, () => new MasqueradeBook());

	public int LastNightDay { get; set; }

	public MasqueradeNightRecord? CurrentNight { get; set; }

	public List<MasqueradeNightRecord> History { get; set; } = new();

	public List<string> AwardedSettlementIds { get; set; } = new();
}

/// <summary>跨模块共享的星落餐吧换装舞会实时横幅与评分榜 DTO（供 UI / 手机应用只读渲染）。</summary>
public sealed class MasqueradeBannerDto
{
	public bool IsLive { get; init; }

	public bool IsTonight { get; init; }

	public string ThemeTitle { get; init; } = "";

	public string PhaseLabel { get; init; } = "";

	public string VenueLabel { get; init; } = "";

	public string StatusLine { get; init; } = "";

	public string ActionLabel { get; init; } = "";

	public bool CanEnterRunway { get; init; }

	public string WinnerSummary { get; init; } = "";

	public IReadOnlyList<MasqueradeScoreDto> Leaderboard { get; init; } = Array.Empty<MasqueradeScoreDto>();

	public static readonly MasqueradeBannerDto Empty = new();
}
