using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AISV.Core.Ai;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Core.Dialogue;
using AISV.Core.Fashion;
using AISV.Core.Group;
using AISV.Core.Looks;
using AISV.Core.Persona;
using AISV.Core.Romance;
using AISV.Core.Storage;
using AISV.Core.Text;
using AISV.Game.Dialogue;
using AISV.Game.Fashion;
using AISV.Game.Group;
using AISV.Game.Net;
using AISV.Game.Npcs;
using AISV.Game.Outings;
using AISV.Game.Social;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Game.Looks;

/// <summary>
/// 小镇实景影像生态核心服务（M3）：
/// 1) 遵守 <see cref="NpcBusyPriority.Ambient"/>（20）每日自主编排 1–2 场居民拍照（自拍、海莉街拍、≥3 人大合影、配偶换装合影）；
/// 2) 同地图触发时播放相机快门声、闪光粒子与头顶气泡；跨地图时由 <see cref="PolaroidCapture"/> 纯 CPU 合成复古明信片；
/// 3) 挂载 <see cref="FashionNetService"/> 8 KB 单路限流 PNG 分片推送/按需拉取/上传与 SHA-256 原子落盘，断线清理残片；
/// 4) 提供海莉季度摄影展投票仲裁、单次合并 JSON 请求的双人 AI 评语缓存、一键钉选到农舍拍立得墙、统一照片纹理解析器与舞会合影入口。
/// </summary>
public sealed class TownPhotoService
{
	public const string PhotoBusyOwner = "town_photo";
	public const string TownPhotoPrefix = "townphoto:";
	public const string PolaroidPrefix = "polaroid:";
	public const string CaptionRequestName = "town_photo_caption";
	public const string ExhibitReviewRequestName = "haley_exhibit_review";

	private const int MaxPhotoChunksSafety = 64;
	private const int MaxPhotoBytesSafety = 512 * 1024;
	private const int MaxInFlightBuffers = 16;
	private const int BriefHoldTicks = 120;

	private static readonly TimeSpan ChunkReassemblyTimeout = TimeSpan.FromSeconds(60);
	private static readonly TimeSpan ClientRequestCooldown = TimeSpan.FromSeconds(10);
	private static readonly string[] GroupHotspotLocations = { "Saloon", "Town", "Beach", "IslandSouth", "IslandNorth", "CommunityCenter", "Desert", "SeedShop" };
	private static readonly Rectangle[] FlashStarRects = { new(338, 400, 8, 8), new(346, 400, 8, 8), new(346, 392, 8, 8) };

	private sealed class PlannedPhotoSlot { public int TriggerTime; public TownPhotoKind Kind; public bool Executed; }

	private sealed class ChunkReassemblyBuffer
	{
		public long PeerId;
		public string PhotoId = "";
		public string FileName = "";
		public int TotalChunks;
		public int TotalBytes;
		public string ExpectedSha256 = "";
		public byte[]?[] Chunks = Array.Empty<byte[]?>();
		public int ReceivedCount;
		public DateTime LastUpdatedUtc;
	}

	private readonly Func<ModConfig> _config;
	private readonly Func<DocumentStore?> _store;
	private readonly PolaroidCapture _capture;
	private readonly SocialSystem _social;
	private readonly ResidentsService? _residents;
	private readonly NpcWardrobeService? _wardrobe;
	private readonly FashionNetService? _fashionNet;
	private readonly NpcDirectory? _npcs;
	private readonly ILog _log;

	private readonly List<PlannedPhotoSlot> _dailySlots = new();
	private readonly Dictionary<string, ChunkReassemblyBuffer> _reassemblyBuffers = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, DateTime> _clientRequestedAtUtc = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, int> _remoteExhibitVotes = new(StringComparer.OrdinalIgnoreCase);
	private readonly SemaphoreSlim _exhibitAiGate = new(1, 1);
	private readonly SemaphoreSlim _captionAiGate = new(1, 1);

	private int _epoch;
	private int _photoSeq;
	private int _activeHoldExpireTick;
	private TownPhotoBook? _normalizedBookRef;
	private int _normalizedBookCount = -1;

	public TownPhotoService(
		Func<ModConfig> config, Func<DocumentStore?> store, PolaroidCapture capture, SocialSystem social,
		ResidentsService? residents, NpcWardrobeService? wardrobe, FashionNetService? fashionNet,
		NpcDirectory? npcs, ILog log, NetSync? net = null)
	{
		_config = config ?? throw new ArgumentNullException(nameof(config));
		_store = store ?? throw new ArgumentNullException(nameof(store));
		_capture = capture ?? throw new ArgumentNullException(nameof(capture));
		_social = social ?? throw new ArgumentNullException(nameof(social));
		_residents = residents;
		_wardrobe = wardrobe;
		_fashionNet = fashionNet;
		_npcs = npcs;
		_log = log ?? NullLog.Instance;
		Net = net;

		if (_fashionNet != null)
		{
			_fashionNet.OnHostPhotoUpload = HandleHostPhotoUpload;
			_fashionNet.OnHostPhotoChunkReq = HandleHostPhotoChunkReq;
			_fashionNet.OnClientPhotoChunkPush = HandleClientPhotoChunkPush;
			_fashionNet.OnHostExhibitVote = HandleHostExhibitVote;
			_fashionNet.OnPeerDisconnected += HandlePeerDisconnected;
		}
	}

	public IAiSender? Ai { get; set; }
	public Func<string>? Language { get; set; }
	public NetSync? Net { get; set; }

	/// <summary>新拍摄或入册小镇照片后触发。</summary>
	public event Action<TownPhotoEntry>? OnPhotoCaptured;

	/// <summary>联机分片收齐校验并原子落盘后触发（参数：文件名），供 UI 立即刷新缩略图。</summary>
	public event Action<string>? OnTownPhotoDiskUpdated;

	/// <summary>小镇相册票数/评语/条目变更时触发。</summary>
	public event Action? OnPhotoBookChanged;

	public bool IsEnabled => _config().ModOn && _config().EnableFashionEcosystem && _config().EnableNpcAutoPhotos;
	private bool IsHostAuthority => _fashionNet?.IsHostAuthority ?? Context.IsOnHostComputer;

	// ================= 生命周期 =================

	public void OnSaveLoaded()
	{
		if (IsHostAuthority && !Context.IsMainPlayer) return;
		_epoch++;
		ClearTransientState();
		_remoteExhibitVotes.Clear();
		if (!Context.IsWorldReady) return;
		if (IsHostAuthority)
		{
			if (LoadBook() is TownPhotoBook book) SyncExhibitVotesToHostSnapshot(book, broadcast: true);
		}
		else if (_fashionNet?.GetEffectiveSnapshot() is FashionStateSnapshot snap)
		{
			ApplyRemoteSnapshot(snap);
		}
	}

	public void OnDayStarted()
	{
		if (IsHostAuthority && !Context.IsMainPlayer) return;
		ClearTransientState();
		if (!Context.IsWorldReady || Game1.player == null) return;
		if (!IsHostAuthority)
		{
			if (_fashionNet?.GetEffectiveSnapshot() is FashionStateSnapshot snap) ApplyRemoteSnapshot(snap);
			return;
		}
		if (LoadBook() is TownPhotoBook book) SyncExhibitVotesToHostSnapshot(book, broadcast: true);
		if (IsEnabled) PlanDailyPhotoSessions(GameState.Today);
	}

	public void OnTimeChanged(int newTime)
	{
		if (!Context.IsWorldReady || !Context.IsMainPlayer || !IsEnabled || _dailySlots.Count == 0) return;
		if (Game1.eventUp || Game1.isFestival() || Game1.farmEvent != null || newTime >= 2230) return;
		for (int i = 0; i < _dailySlots.Count; i++)
		{
			PlannedPhotoSlot slot = _dailySlots[i];
			if (slot.Executed || newTime < slot.TriggerTime) continue;
			slot.Executed = true;
			TryCaptureAutonomousPhoto(slot.Kind, isDebug: false, out _);
			break;
		}
	}

	/// <summary>每帧绘制外调用：安全释放 LRU 延迟纹理、回收短暂 Ambient 租约与过期分片缓冲（稳态零堆分配）。</summary>
	public void OnUpdateTicked()
	{
		_capture.DrainDeferredDisposals();
		if (_activeHoldExpireTick > 0 && Game1.ticks >= _activeHoldExpireTick) ReleaseBriefAmbientHolds();
		if (_reassemblyBuffers.Count > 0 && Game1.ticks % 300 == 0) PruneStaleReassemblyBuffers();
	}

	public void OnDayEnding()
	{
		if (IsHostAuthority && !Context.IsMainPlayer) return;
		ClearTransientState();
	}

	public void OnReturnedToTitle()
	{
		_epoch++;
		_normalizedBookRef = null;
		_normalizedBookCount = -1;
		ClearTransientState();
		_remoteExhibitVotes.Clear();
		_capture.DisposeAll();
	}

	/// <summary>客机应用房主轻量快照中的展板实时票数，避免等待 DocumentStore 轮询。</summary>
	public void ApplyRemoteSnapshot(FashionStateSnapshot? snapshot)
	{
		if (snapshot == null || IsHostAuthority) return;
		_remoteExhibitVotes.Clear();
		if (snapshot.ExhibitVotes != null)
		{
			foreach (KeyValuePair<string, int> kv in snapshot.ExhibitVotes)
				if (!string.IsNullOrWhiteSpace(kv.Key) && kv.Value > 0) _remoteExhibitVotes[kv.Key.Trim()] = kv.Value;
		}
		OnPhotoBookChanged?.Invoke();
	}

	public Dictionary<string, int> ExportExhibitVotes()
	{
		Dictionary<string, int> map = new(StringComparer.OrdinalIgnoreCase);
		TownPhotoBook? book = LoadBook();
		if (book?.Entries == null) return map;
		for (int i = 0; i < book.Entries.Count; i++)
		{
			TownPhotoEntry e = book.Entries[i];
			if (e != null && !string.IsNullOrWhiteSpace(e.Id) && e.ExhibitVotes > 0) map[e.Id] = e.ExhibitVotes;
		}
		return map;
	}

	// ================= 查询与统一纹理解析 =================

	public TownPhotoBook? GetBook() => LoadBook();

	public IReadOnlyList<TownPhotoEntry> GetRecentPhotos(int maxCount = 30)
	{
		TownPhotoBook? book = LoadBook();
		if (book == null || book.Entries.Count == 0 || maxCount <= 0) return Array.Empty<TownPhotoEntry>();
		return book.Entries
			.Where(e => e != null && !string.IsNullOrWhiteSpace(e.FileName))
			.OrderByDescending(e => e.TotalDay)
			.ThenByDescending(e => GetEffectiveExhibitVotes(e) * 2 + e.Likes)
			.Take(maxCount)
			.ToList();
	}

	public IReadOnlyList<TownPhotoEntry> GetExhibitHighlights(int maxCount = 6)
		=> TownPhotoRules.PickExhibitHighlights(LoadBook(), maxCount);

	public TownPhotoEntry? PickWeeklyLeadPhoto(int windowDays = 7)
		=> Context.IsWorldReady ? TownPhotoRules.PickWeeklyLeadPhoto(LoadBook(), GameState.Today.TotalDays, windowDays) : null;

	public YearFashionFacts? BuildYearFashionFacts(int year)
	{
		DocumentStore? store = _store();
		if (store == null) return null;
		return TownPhotoRules.BuildYearFashionFacts(store.Get(TownPhotoBook.Path, TownPhotoBook.Doc), store.Get(NpcWardrobeBook.Path, NpcWardrobeBook.Doc), year);
	}

	public int GetEffectiveExhibitVotes(TownPhotoEntry? entry)
	{
		if (entry == null) return 0;
		int local = Math.Max(0, entry.ExhibitVotes);
		if (!IsHostAuthority && !string.IsNullOrWhiteSpace(entry.Id) && _remoteExhibitVotes.TryGetValue(entry.Id, out int remote))
			return Math.Max(local, remote);
		return local;
	}

	public bool HasCurrentFarmerVoted(string? photoId)
	{
		if (string.IsNullOrWhiteSpace(photoId) || !Context.IsWorldReady || Game1.player == null) return false;
		TownPhotoBook? book = LoadBook();
		if (book == null) return false;
		GameDate today = GameState.Today;
		return book.ExhibitVoteKeys.Contains(TownPhotoRules.VoteKey(today.Year, today.Season, photoId, Game1.player.UniqueMultiplayerID));
	}

	/// <summary>统一照片纹理解析器：支持 <c>"townphoto:"</c>（客机缺图自动按需拉取）与 <c>"polaroid:"</c>。</summary>
	public Texture2D? ResolvePhotoTexture(string? key)
	{
		if (string.IsNullOrWhiteSpace(key)) return null;
		if (key.StartsWith(TownPhotoPrefix, StringComparison.OrdinalIgnoreCase))
		{
			string fileName = key.Substring(TownPhotoPrefix.Length).Trim();
			if (fileName.Length == 0) return null;
			Texture2D? tex = _capture.GetTownPhotoTexture(fileName);
			if (tex == null && !IsHostAuthority && _fashionNet is { IsRemoteLinked: true }) RequestPhotoIfMissing(fileName);
			return tex;
		}
		if (key.StartsWith(PolaroidPrefix, StringComparison.OrdinalIgnoreCase))
		{
			string fileName = key.Substring(PolaroidPrefix.Length).Trim();
			return fileName.Length == 0 ? null : _capture.GetTexture(fileName);
		}
		return null;
	}

	// ================= 8 KB 单路限流 PNG 联机同步 =================

	/// <summary>客机发现本地缺少指定小镇照片 PNG 时，按冷却节流向房主请求 8 KB 分片补齐。</summary>
	public bool RequestPhotoIfMissing(string? fileName)
	{
		if (IsHostAuthority || string.IsNullOrWhiteSpace(fileName) || _fashionNet == null || !_fashionNet.IsRemoteLinked || !Context.IsWorldReady)
			return false;
		string cleanFile = Path.GetFileName(fileName.Trim());
		if (string.IsNullOrWhiteSpace(cleanFile) || _capture.HasTownPhotoFile(cleanFile)) return false;

		DateTime now = DateTime.UtcNow;
		if (_clientRequestedAtUtc.TryGetValue(cleanFile, out DateTime lastReq) && now - lastReq < ClientRequestCooldown) return false;
		_clientRequestedAtUtc[cleanFile] = now;

		TownPhotoEntry? matched = LoadBook()?.Entries.FirstOrDefault(e => e != null && string.Equals(e.FileName, cleanFile, StringComparison.OrdinalIgnoreCase));
		string photoId = !string.IsNullOrWhiteSpace(matched?.Id) ? matched!.Id : Path.GetFileNameWithoutExtension(cleanFile);
		int startChunk = _reassemblyBuffers.TryGetValue(MakeReassemblyKey(0, photoId, cleanFile), out ChunkReassemblyBuffer? partial)
			? FindFirstMissingChunkIndex(partial)
			: 0;
		return _fashionNet.RequestPhotoChunks(new PhotoChunkRequest(Game1.player?.UniqueMultiplayerID ?? 0, photoId, cleanFile, startChunk), out _);
	}

	/// <summary>房主将刚落盘的照片 PNG 字节通过 8 KB 单路限流队列推送给全部已连接远端同伴。</summary>
	public void PushPhotoToLinkedPeers(TownPhotoEntry entry, byte[] pngBytes)
	{
		if (!Context.IsMainPlayer || _fashionNet == null || entry == null || pngBytes == null || pngBytes.Length == 0) return;
		foreach (long peerId in ResolveLinkedPeers())
			_fashionNet.EnqueuePhotoPushToPeer(peerId, entry.Id, entry.FileName, pngBytes, startChunkIndex: 0);
	}

	private void HandleHostPhotoChunkReq(long fromFarmerId, PhotoChunkRequest req)
	{
		if (!Context.IsMainPlayer || _fashionNet == null || req == null || fromFarmerId == 0) return;
		string fileName = ResolveFileNameForChunkRequest(req);
		if (string.IsNullOrWhiteSpace(fileName)) return;
		if (!_capture.TryReadTownPhotoBytes(fileName, out byte[] pngBytes) || pngBytes.Length == 0)
		{
			_log.Debug($"小镇相册：客机 {fromFarmerId} 请求的照片 {fileName} 不存在。");
			return;
		}
		int queued = _fashionNet.EnqueuePhotoPushToPeer(fromFarmerId, req.PhotoId, fileName, pngBytes, Math.Max(0, req.StartChunkIndex));
		_log.Debug($"小镇相册：已向客机 {fromFarmerId} 入队照片 {fileName} 的 {queued} 个 8 KB 分片。");
	}

	private void HandleClientPhotoChunkPush(PhotoChunkPacket packet)
	{
		if (packet != null) ProcessIncomingPhotoChunk(peerId: 0, packet, isHostReceivingUpload: false);
	}

	private void HandleHostPhotoUpload(long fromFarmerId, PhotoChunkPacket packet)
	{
		if (Context.IsMainPlayer && packet != null) ProcessIncomingPhotoChunk(peerId: fromFarmerId, packet, isHostReceivingUpload: true);
	}

	private void HandlePeerDisconnected(long peerId)
	{
		if (peerId == 0 || _reassemblyBuffers.Count == 0) return;
		List<string> toDrop = _reassemblyBuffers.Where(kv => kv.Value.PeerId == peerId).Select(kv => kv.Key).ToList();
		for (int i = 0; i < toDrop.Count; i++) _reassemblyBuffers.Remove(toDrop[i]);
		if (toDrop.Count > 0) _log.Debug($"小镇相册：同伴 {peerId} 离线，已清理 {toDrop.Count} 个未完成照片分片缓冲。");
	}

	private void ProcessIncomingPhotoChunk(long peerId, PhotoChunkPacket packet, bool isHostReceivingUpload)
	{
		if (!FashionNetService.TryDecodePhotoChunk(packet, out byte[] rawBytes)) return;
		if (packet.TotalChunks <= 0
			|| packet.TotalChunks > MaxPhotoChunksSafety
			|| packet.TotalBytes <= 0
			|| packet.TotalBytes > MaxPhotoBytesSafety
			|| string.IsNullOrWhiteSpace(packet.Sha256))
		{
			_log.Warn($"小镇相册：忽略异常分片参数（photo={packet.PhotoId}, chunks={packet.TotalChunks}, bytes={packet.TotalBytes}）。");
			return;
		}

		string cleanFile = ResolveSafeFileName(packet.FileName, packet.PhotoId);
		string key = MakeReassemblyKey(peerId, packet.PhotoId, cleanFile);
		DateTime now = DateTime.UtcNow;

		if (!_reassemblyBuffers.TryGetValue(key, out ChunkReassemblyBuffer? buf)
			|| buf.TotalChunks != packet.TotalChunks
			|| buf.TotalBytes != packet.TotalBytes
			|| !string.Equals(buf.ExpectedSha256, packet.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
		{
			if (_reassemblyBuffers.Count >= MaxInFlightBuffers) PruneStaleReassemblyBuffers(forceEvictOldest: true);
			buf = new ChunkReassemblyBuffer
			{
				PeerId = peerId, PhotoId = packet.PhotoId.Trim(), FileName = cleanFile,
				TotalChunks = packet.TotalChunks, TotalBytes = packet.TotalBytes, ExpectedSha256 = packet.Sha256.Trim(),
				Chunks = new byte[]?[packet.TotalChunks], ReceivedCount = 0, LastUpdatedUtc = now
			};
			_reassemblyBuffers[key] = buf;
		}

		buf.LastUpdatedUtc = now;
		if (buf.Chunks[packet.ChunkIndex] == null)
		{
			buf.Chunks[packet.ChunkIndex] = rawBytes;
			buf.ReceivedCount++;
		}
		if (buf.ReceivedCount < buf.TotalChunks) return;

		_reassemblyBuffers.Remove(key);
		byte[]? assembled = AssembleChunks(buf);
		if (assembled == null || assembled.Length == 0 || buf.TotalBytes <= 0 || assembled.Length != buf.TotalBytes)
		{
			_log.Warn($"小镇相册：照片 {cleanFile} 拼装长度不匹配或缺失，已丢弃。");
			_clientRequestedAtUtc.Remove(cleanFile);
			return;
		}

		string actualSha = Convert.ToHexString(SHA256.HashData(assembled));
		if (string.IsNullOrWhiteSpace(buf.ExpectedSha256) || !string.Equals(actualSha, buf.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
		{
			_log.Warn($"小镇相册：照片 {cleanFile} SHA-256 校验失败或缺失摘要，已丢弃残片。");
			_clientRequestedAtUtc.Remove(cleanFile);
			return;
		}

		if (!_capture.SaveExternalTownPhotoAtomic(cleanFile, assembled))
		{
			_clientRequestedAtUtc.Remove(cleanFile);
			return;
		}

		_clientRequestedAtUtc.Remove(cleanFile);
		if (isHostReceivingUpload && Context.IsMainPlayer && _fashionNet != null)
		{
			TownPhotoEntry? existing = LoadBook()?.Entries.FirstOrDefault(e => e != null && (string.Equals(e.Id, buf.PhotoId, StringComparison.OrdinalIgnoreCase) || string.Equals(e.FileName, cleanFile, StringComparison.OrdinalIgnoreCase)));
			if (existing != null && string.IsNullOrWhiteSpace(existing.Sha256))
			{
				existing.Sha256 = actualSha;
				_store()?.MarkDirty(TownPhotoBook.Path);
			}
			foreach (long otherPeer in ResolveLinkedPeers())
				if (otherPeer != peerId) _fashionNet.EnqueuePhotoPushToPeer(otherPeer, buf.PhotoId, cleanFile, assembled, startChunkIndex: 0);
		}

		OnTownPhotoDiskUpdated?.Invoke(cleanFile);
		_log.Debug($"小镇相册：已校验并原子落盘同步照片 {cleanFile}（{assembled.Length} 字节）。");
	}

	// ================= 海莉展板投票与双人合并评语 =================

	/// <summary>海莉季度摄影展点赞投票：房主/分屏 P2 本地直调规则，远端客机走 FashionNetService RPC。</summary>
	public bool CastExhibitVote(string photoId, Action<ExhibitVoteReply>? onDone = null)
	{
		if (!Context.IsWorldReady || Game1.player == null || string.IsNullOrWhiteSpace(photoId))
		{
			onDone?.Invoke(new ExhibitVoteReply(false, false, 0, Tr.Get("fashion.photo.vote.notFound", "未找到这张摄影展作品。")));
			return false;
		}

		GameDate today = GameState.Today;
		string seasonKey = TownPhotoRules.SeasonKey(today.Year, today.Season);
		long farmerId = Game1.player.UniqueMultiplayerID;
		string cleanId = photoId.Trim();
		ExhibitVoteRequest req = new(farmerId, ResolveFarmerName(Game1.player), seasonKey, cleanId, $"exhibit_vote:{seasonKey}:{cleanId}:{farmerId}");

		void HandleReply(ExhibitVoteReply reply)
		{
			if (!IsHostAuthority && reply.TotalVotes > 0) _remoteExhibitVotes[cleanId] = reply.TotalVotes;
			if (reply.Ok && !reply.Duplicate) { try { Game1.playSound("coin"); } catch { } }
			OnPhotoBookChanged?.Invoke();
			onDone?.Invoke(reply);
		}

		if (_fashionNet != null) return _fashionNet.RequestExhibitVote(req, HandleReply);
		if (!Context.IsMainPlayer)
		{
			onDone?.Invoke(new ExhibitVoteReply(false, false, 0, Tr.Get("fashion.photo.vote.hostOnly", "当前未与房主同步，暂时无法提交展板投票。")));
			return false;
		}

		ExhibitVoteReply localReply = HandleHostExhibitVote(farmerId, req);
		HandleReply(localReply);
		return localReply.Ok;
	}

	/// <summary>房主权威处理海莉展板投票（供主机直调与 FashionNetService.OnHostExhibitVote 回调）。</summary>
	public ExhibitVoteReply HandleHostExhibitVote(long fromFarmerId, ExhibitVoteRequest req)
	{
		if (req == null || string.IsNullOrWhiteSpace(req.PhotoId) || !Context.IsWorldReady)
			return new ExhibitVoteReply(false, false, 0, Tr.Get("fashion.photo.vote.notFound", "未找到这张摄影展作品。"));

		TownPhotoBook? book = LoadBook();
		if (book == null) return new ExhibitVoteReply(false, false, 0, Tr.Get("fashion.photo.vote.notFound", "未找到这张摄影展作品。"));

		long farmerId = req.FarmerId != 0 ? req.FarmerId : fromFarmerId;
		(int year, string season) = ParseSeasonKeyOrToday(req.SeasonKey);
		bool ok = TownPhotoRules.TryCastExhibitVote(book, req.PhotoId, farmerId, year, season, out int newVotes, out bool alreadyVoted);

		if (alreadyVoted) return new ExhibitVoteReply(true, true, newVotes, Tr.Get("fashion.photo.vote.duplicate", "你本季已经给这张作品投过赞啦！"));
		if (!ok) return new ExhibitVoteReply(false, false, 0, Tr.Get("fashion.photo.vote.notFound", "未找到这张摄影展作品。"));

		_store()?.MarkDirty(TownPhotoBook.Path);
		Net?.PushNow(TownPhotoBook.Path);
		SyncExhibitVotesToHostSnapshot(book, broadcast: true);
		OnPhotoBookChanged?.Invoke();

		return new ExhibitVoteReply(true, false, newVotes, Tr.Get("fashion.photo.vote.ok", "已为这张摄影作品投上一票！（当前 {{votes}} 票）", ("votes", newVotes)));
	}

	/// <summary>
	/// 将海莉与艾米丽两人的摄影展评语合并为单次 <c>FastTierRequests</c>（<c>"haley_exhibit_review"</c>）JSON 请求，
	/// 带 <see cref="SemaphoreSlim"/>(1,1) 并发保护、按精选照片签名缓存至 <see cref="TownPhotoBook"/> 及完整离线性格兜底。
	/// </summary>
	public void RequestExhibitDualReviewAsync(Action<string, string> onReady)
	{
		ArgumentNullException.ThrowIfNull(onReady);
		if (!Context.IsWorldReady)
		{
			(string h, string e) = BuildOfflineExhibitReviews(Array.Empty<TownPhotoEntry>(), "spring");
			onReady(h, e);
			return;
		}

		TownPhotoBook? book = LoadBook();
		List<TownPhotoEntry> highlights = TownPhotoRules.PickExhibitHighlights(book, maxCount: 6);
		GameDate today = GameState.Today;
		string signature = ComputeExhibitReviewSignature(today.Year, today.Season, highlights);

		if (book != null && string.Equals(book.CachedExhibitReviewKey, signature, StringComparison.Ordinal)
			&& !string.IsNullOrWhiteSpace(book.CachedHaleyReview) && !string.IsNullOrWhiteSpace(book.CachedEmilyReview))
		{
			onReady(book.CachedHaleyReview, book.CachedEmilyReview);
			return;
		}

		(string fallbackHaley, string fallbackEmily) = BuildOfflineExhibitReviews(highlights, today.Season);
		if (!_config().AiOn || Ai == null || highlights.Count == 0)
		{
			onReady(fallbackHaley, fallbackEmily);
			return;
		}

		int epoch = _epoch;
		IAiSender ai = Ai;
		string language = Language?.Invoke() ?? "中文";
		(string sysPrompt, string userPrompt) = BuildExhibitDualReviewPrompt(language, today, highlights);

		_ = Task.Run(async () =>
		{
			string haleyLine = fallbackHaley;
			string emilyLine = fallbackEmily;
			bool entered = false;
			bool aiSucceeded = false;
			try
			{
				entered = await _exhibitAiGate.WaitAsync(0).ConfigureAwait(false);
				if (!entered)
				{
					MainThread.Run(() =>
					{
						if (epoch != _epoch || !Context.IsWorldReady) return;
						onReady(fallbackHaley, fallbackEmily);
					});
					return;
				}
				using CancellationTokenSource cts = new(TimeSpan.FromSeconds(16));
				AiResult result = await ai.SendAsync(new ChatRequest(ExhibitReviewRequestName, sysPrompt, userPrompt, 360, 0.8), cts.Token).ConfigureAwait(false);
				if (result.Ok && !string.IsNullOrWhiteSpace(result.Text) && TryParseDualReviewJson(result.Text, out string parsedHaley, out string parsedEmily))
				{
					haleyLine = parsedHaley;
					emilyLine = parsedEmily;
					aiSucceeded = true;
				}
			}
			catch (Exception ex) { _log.Debug($"海莉影展双人评语降级为离线性格台词：{ex.Message}"); }
			finally { if (entered) _exhibitAiGate.Release(); }

			MainThread.Run(() =>
			{
				if (epoch != _epoch || !Context.IsWorldReady) return;
				if (aiSucceeded)
				{
					CacheExhibitReview(LoadBook(), signature, haleyLine, emilyLine);
				}
				onReady(haleyLine, emilyLine);
			});
		});
	}

	// ================= 一键收藏小镇集体合影到农舍拍立得墙 =================

	/// <summary>将小镇相册中的实景照片复制到农舍拍立得墙目录、写入 PolaroidBook 并自动钉选上墙。</summary>
	public bool PinTownPhotoToWall(string photoId, out string message)
	{
		message = "";
		if (!Context.IsWorldReady || Game1.player == null || string.IsNullOrWhiteSpace(photoId))
		{
			message = Tr.Get("fashion.photo.pin.notFound", "未找到可收藏的小镇照片。");
			return false;
		}

		TownPhotoEntry? source = LoadBook()?.Entries.FirstOrDefault(e => e != null && string.Equals(e.Id, photoId.Trim(), StringComparison.OrdinalIgnoreCase));
		if (source == null || string.IsNullOrWhiteSpace(source.FileName))
		{
			message = Tr.Get("fashion.photo.pin.notFound", "未找到可收藏的小镇照片。");
			return false;
		}

		string polaroidId = "pol_town_" + SanitizeToken(source.Id, 24);
		string polaroidFile = polaroidId + ".png";
		if (!_capture.CopyTownPhotoToPolaroidWall(source.FileName, polaroidFile))
		{
			if (!IsHostAuthority && _fashionNet is { IsRemoteLinked: true })
			{
				RequestPhotoIfMissing(source.FileName);
				message = Tr.Get("fashion.photo.pin.syncing", "正在从房主同步原图，请稍候片刻再钉上农舍相片墙。");
			}
			else
			{
				message = Tr.Get("fashion.photo.pin.missingFile", "该照片的原图文件尚未就绪，暂时无法钉上农舍墙面。");
			}
			return false;
		}

		DocumentStore? store = _store();
		if (store == null)
		{
			message = Tr.Get("fashion.photo.pin.notFound", "未找到可收藏的小镇照片。");
			return false;
		}

		PolaroidArchiveData archive = store.Get(PolaroidBook.Path, PolaroidBook.Doc);
		PolaroidBook.Tidy(archive);
		PolaroidEntry? existing = archive.Entries.FirstOrDefault(e => string.Equals(e.Id, polaroidId, StringComparison.OrdinalIgnoreCase));
		if (existing == null)
		{
			existing = new PolaroidEntry
			{
				Id = polaroidId,
				NpcName = string.IsNullOrWhiteSpace(source.LeadNpc) ? "Haley" : source.LeadNpc,
				NpcDisplay = string.IsNullOrWhiteSpace(source.LeadDisplay) ? DisplayName(source.LeadNpc) : source.LeadDisplay,
				Venue = MapLocationToVenue(source.LocationName),
				Day = Math.Clamp(source.Day <= 0 ? 1 : source.Day, 1, 28),
				Season = string.IsNullOrWhiteSpace(source.Season) ? "spring" : source.Season,
				Year = Math.Max(1, source.Year),
				TotalDay = source.TotalDay > 0 ? source.TotalDay : GameState.Today.TotalDays,
				Caption = source.Caption,
				FileName = polaroidFile,
				Emotion = "happy",
				PinnedSlot = -1,
				Kind = source.Kind,
				Participants = source.Participants != null ? new List<string>(source.Participants) : new List<string>(),
				LocationName = source.LocationName ?? "",
				OutfitSummary = source.OutfitSummary ?? "",
				Photographer = source.Photographer ?? "",
				Likes = source.Likes + GetEffectiveExhibitVotes(source)
			};
			PolaroidBook.AddEntry(archive, existing);
		}
		else
		{
			existing.FileName = polaroidFile;
			existing.Likes = Math.Max(existing.Likes, source.Likes + GetEffectiveExhibitVotes(source));
		}

		if (existing.PinnedSlot < 0) PolaroidBook.TogglePin(archive, existing.Id);
		store.MarkDirty(PolaroidBook.Path);
		OnPhotoBookChanged?.Invoke();

		try { Game1.playSound("smallSelect"); } catch { }
		message = Tr.Get("fashion.photo.pin.success", "已将《{{caption}}》收藏并钉上农舍北墙回忆相框！", ("caption", string.IsNullOrWhiteSpace(existing.Caption) ? source.Caption : existing.Caption));
		return true;
	}

	// ================= 实机验收调试入口与 M4 舞会合影入口 =================

	/// <summary>供 <c>aisv_v110_photo</c> 稳定验收 4 类实景拍照（selfie / haley / group / spouse）。</summary>
	public string TriggerDebugPhoto(string kind)
	{
		if (!Context.IsWorldReady || Game1.player == null)
			return Tr.Get("fashion.photo.debug.noSave", "请先进入存档后再执行小镇实景拍照测试。");
		if (!_config().ModOn || !_config().EnableFashionEcosystem)
			return Tr.Get("fashion.photo.debug.disabled", "小镇风尚功能当前未开启。");
		if (!Context.IsMainPlayer)
			return Tr.Get("fashion.photo.debug.hostOnly", "仅房主可执行小镇实景拍照调试命令。");

		TownPhotoKind parsed = ParseDebugPhotoKind(kind);
		if (!TryCaptureAutonomousPhoto(parsed, isDebug: true, out TownPhotoEntry? entry) || entry == null)
			return Tr.Get("fashion.photo.debug.failed", "当前世界暂无符合条件的村民可完成拍照（类型：{{kind}}）。", ("kind", parsed.ToString()));

		string members = string.Join("、", entry.Participants.Select(DisplayName));
		string msg = Tr.Get("fashion.photo.debug.done", "已完成实景拍照 [{{kind}}]：《{{caption}}》（地点：{{place}}，出镜：{{members}}，文件：{{file}}）", ("kind", parsed.ToString()), ("caption", entry.Caption), ("place", entry.LocationDisplay), ("members", members), ("file", entry.FileName));
		Notices.QueueSilent(msg, Tr.Get("fashion.photo.noticeTitle", "小镇影像"));
		return msg;
	}

	/// <summary>预留给 M4 星落餐吧换装舞会直接调用的官方大合影抓拍入口。</summary>
	public TownPhotoEntry? CaptureMasqueradeGroupPhoto(
		GameLocation? location, Vector2 centerWorld, IReadOnlyList<NPC> participants,
		string themeLabel, string? customCaption = null, string? outfitSummary = null)
	{
		if (!Context.IsWorldReady || !IsHostAuthority) return null;
		List<NPC> cleanSubjects = (participants ?? Array.Empty<NPC>())
			.Where(n => n != null && !string.IsNullOrWhiteSpace(n.Name) && !NpcBusy.IsStandIn(n))
			.DistinctBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
			.Take(4)
			.ToList();

		string locName = location?.NameOrUniqueName ?? "Saloon";
		string locDisplay = ResolveLocationDisplay(locName);
		string cleanTheme = string.IsNullOrWhiteSpace(themeLabel) ? Tr.Get("fashion.photo.masquerade.defaultTheme", "换装舞会") : themeLabel.Trim();
		string caption = !string.IsNullOrWhiteSpace(customCaption) ? customCaption.Trim() : Tr.Get("fashion.photo.caption.masquerade", "星落餐吧「{{theme}}」大合影", ("theme", cleanTheme));
		string outfit = !string.IsNullOrWhiteSpace(outfitSummary) ? outfitSummary.Trim() : Tr.Get("fashion.photo.outfit.masquerade", "{{theme}}礼服造型", ("theme", cleanTheme));
		string leadNpc = cleanSubjects.Count > 0 ? cleanSubjects[0].Name : "Emily";
		string photographer = cleanSubjects.Any(n => n.Name.Equals("Haley", StringComparison.OrdinalIgnoreCase)) ? "Haley" : "Gus";

		return CommitCapturedPhoto(TownPhotoKind.MasqueradeBall, location, centerWorld, cleanSubjects, leadNpc, photographer, locName, locDisplay, caption, outfit, allowLiveWorldCapture: true, recordGossip: true, playLiveFeedback: true);
	}

	// ================= 居民自主拍照编排核心 =================

	private void PlanDailyPhotoSessions(GameDate today)
	{
		_dailySlots.Clear();
		ulong uid = Game1.uniqueIDForThisGame;
		uint hash = (uint)(unchecked((int)(uid ^ (uid >> 32)) * 397) ^ (today.TotalDays * 911));

		int firstTime = 1030 + (int)(hash % 4u) * 100;
		bool hasSpouse = !string.IsNullOrWhiteSpace(Game1.player?.spouse);
		TownPhotoKind firstKind = ((hash >> 4) % 10u) switch
		{
			< 3 when hasSpouse => TownPhotoKind.SpouseOutfit,
			< 6 => TownPhotoKind.HaleyStreetShot,
			_ => TownPhotoKind.TownSelfie
		};
		_dailySlots.Add(new PlannedPhotoSlot { TriggerTime = firstTime, Kind = firstKind });

		if (((hash >> 8) % 100u) < 65u || today.Day % 7 is 5 or 6)
		{
			int secondTime = 1630 + (int)((hash >> 12) % 4u) * 100;
			TownPhotoKind secondKind = ((hash >> 16) % 10u) < 7u ? TownPhotoKind.GroupPhoto : TownPhotoKind.HaleyStreetShot;
			_dailySlots.Add(new PlannedPhotoSlot { TriggerTime = secondTime, Kind = secondKind });
		}
	}

	private bool TryCaptureAutonomousPhoto(TownPhotoKind kind, bool isDebug, out TownPhotoEntry? created)
	{
		created = null;
		if (!Context.IsWorldReady || Game1.player == null) return false;
		return kind switch
		{
			TownPhotoKind.HaleyStreetShot => TryCaptureHaleyStreetShot(isDebug, out created),
			TownPhotoKind.GroupPhoto => TryCaptureGroupPhoto(isDebug, out created),
			TownPhotoKind.SpouseOutfit => TryCaptureSpouseOutfitPhoto(isDebug, out created),
			_ => TryCaptureTownSelfie(isDebug, out created)
		};
	}

	private bool TryCaptureTownSelfie(bool isDebug, out TownPhotoEntry? created)
	{
		created = null;
		NPC? lead = PickSelfieCandidate(isDebug);
		if (lead == null) return false;

		GameLocation? loc = isDebug && Game1.currentLocation != null && ReferenceEquals(lead.currentLocation, Game1.currentLocation)
			? Game1.currentLocation : lead.currentLocation ?? Game1.currentLocation;
		string locName = loc?.NameOrUniqueName ?? "Town";
		string locDisplay = ResolveLocationDisplay(locName);
		NpcDailyOutfitRecord? outfitRec = _wardrobe?.GetTodayOutfit(lead.Name);
		string outfitSummary = outfitRec != null
			? Tr.Get("fashion.photo.outfit.hat", "戴着「{{hat}}」", ("hat", outfitRec.HatDisplayName))
			: Tr.Get("fashion.photo.outfit.seasonal", "{{season}}休闲穿搭", ("season", SeasonDisplay(Game1.currentSeason)));
		string caption = outfitRec != null
			? Tr.Get("fashion.photo.caption.selfieHat", "{{name}}的「{{hat}}」自拍", ("name", DisplayName(lead.Name)), ("hat", outfitRec.HatDisplayName))
			: Tr.Get("fashion.photo.caption.selfie", "{{name}}在{{place}}的随手自拍", ("name", DisplayName(lead.Name)), ("place", locDisplay));

		created = CommitCapturedPhoto(TownPhotoKind.TownSelfie, loc, lead.Position + new Vector2(32f, 32f), new[] { lead }, lead.Name, lead.Name, locName, locDisplay, caption, outfitSummary, true, false, true);
		return created != null;
	}

	private bool TryCaptureHaleyStreetShot(bool isDebug, out TownPhotoEntry? created)
	{
		created = null;
		NPC? haley = GameState.FindNpc("Haley");
		if (!isDebug && haley != null && !IsNpcAvailableForAmbientPhoto(haley)) return false;

		NPC? subject = PickHaleyStreetSubject(haley, isDebug);
		if (subject == null) return false;

		GameLocation? loc = subject.currentLocation ?? haley?.currentLocation ?? Game1.currentLocation;
		string locName = loc?.NameOrUniqueName ?? "Town";
		string locDisplay = ResolveLocationDisplay(locName);
		NpcDailyOutfitRecord? outfitRec = _wardrobe?.GetTodayOutfit(subject.Name);
		string outfitSummary = outfitRec != null
			? Tr.Get("fashion.photo.outfit.hat", "戴着「{{hat}}」", ("hat", outfitRec.HatDisplayName))
			: Tr.Get("fashion.photo.outfit.street", "{{place}}街拍造型", ("place", locDisplay));
		string caption = outfitRec != null
			? Tr.Get("fashion.photo.caption.haleyHat", "海莉街拍：{{name}}与「{{hat}}」", ("name", DisplayName(subject.Name)), ("hat", outfitRec.HatDisplayName))
			: Tr.Get("fashion.photo.caption.haley", "海莉镜头下的{{name}}（{{place}}）", ("name", DisplayName(subject.Name)), ("place", locDisplay));

		List<NPC> subjects = new() { subject };
		if (haley != null && !string.Equals(haley.Name, subject.Name, StringComparison.OrdinalIgnoreCase) && ReferenceEquals(haley.currentLocation, loc))
			subjects.Add(haley);

		created = CommitCapturedPhoto(TownPhotoKind.HaleyStreetShot, loc, subject.Position + new Vector2(32f, 32f), subjects, subject.Name, "Haley", locName, locDisplay, caption, outfitSummary, true, true, true);
		return created != null;
	}

	private bool TryCaptureGroupPhoto(bool isDebug, out TownPhotoEntry? created)
	{
		created = null;
		(GameLocation? loc, List<NPC> crowd) = FindGroupPhotoCrowd(isDebug);
		if (crowd.Count < (isDebug ? 1 : 3)) return false;

		List<NPC> chosen = crowd.Take(4).ToList();
		string locName = loc?.NameOrUniqueName ?? chosen[0].currentLocation?.NameOrUniqueName ?? "Town";
		string locDisplay = ResolveLocationDisplay(locName);
		string photographer = chosen.Any(n => n.Name.Equals("Haley", StringComparison.OrdinalIgnoreCase)) ? "Haley" : "";

		List<string> hatBits = chosen.Select(n => _wardrobe?.GetTodayOutfit(n.Name)?.HatDisplayName)
			.Where(h => !string.IsNullOrWhiteSpace(h)).Distinct(StringComparer.OrdinalIgnoreCase).Take(2).Cast<string>().ToList();
		string outfitSummary = hatBits.Count > 0
			? Tr.Get("fashion.photo.outfit.groupHats", "主打「{{hats}}」风尚合影", ("hats", string.Join(" / ", hatBits)))
			: Tr.Get("fashion.photo.outfit.group", "{{place}}欢聚造型", ("place", locDisplay));
		string caption = Tr.Get("fashion.photo.caption.group", "{{place}}{{count}}人欢聚大合影", ("place", locDisplay), ("count", chosen.Count));

		created = CommitCapturedPhoto(TownPhotoKind.GroupPhoto, loc, ComputeCrowdCenter(chosen), chosen, chosen[0].Name, photographer, locName, locDisplay, caption, outfitSummary, true, true, true);
		return created != null;
	}

	private bool TryCaptureSpouseOutfitPhoto(bool isDebug, out TownPhotoEntry? created)
	{
		created = null;
		Farmer? player = Game1.player;
		if (player == null) return false;
		string? spouseName = string.IsNullOrWhiteSpace(player.spouse) ? null : player.spouse.Trim();
		NPC? spouse = spouseName != null ? GameState.FindNpc(spouseName) : null;
		if (spouse == null || (!isDebug && !IsNpcAvailableForAmbientPhoto(spouse)))
		{
			if (!isDebug) return TryCaptureTownSelfie(isDebug: false, out created);
			spouse = PickBestFallbackVillager();
			if (spouse == null) return false;
		}

		GameLocation? loc = spouse.currentLocation ?? Game1.currentLocation;
		string locName = loc?.NameOrUniqueName ?? "FarmHouse";
		string locDisplay = ResolveLocationDisplay(locName);
		OutfitSnapshot farmerOutfit = ResortAttireService.SamplePlayerOutfit(player);
		NpcDailyOutfitRecord? spouseOutfit = _wardrobe?.GetTodayOutfit(spouse.Name);

		string outfitSummary = spouseOutfit != null
			? Tr.Get("fashion.photo.outfit.spouseHat", "{{name}}的「{{hat}}」情侣搭", ("name", DisplayName(spouse.Name)), ("hat", spouseOutfit.HatDisplayName))
			: !string.IsNullOrWhiteSpace(farmerOutfit.HatName)
				? Tr.Get("fashion.photo.outfit.spouseFarmerHat", "与农夫「{{hat}}」同框", ("hat", farmerOutfit.HatName))
				: Tr.Get("fashion.photo.outfit.spouse", "温馨居家换装留念");
		string caption = Tr.Get("fashion.photo.caption.spouse", "和{{name}}在{{place}}的换装留念", ("name", DisplayName(spouse.Name)), ("place", locDisplay));
		Vector2 center = ReferenceEquals(loc, Game1.currentLocation) ? (player.Position + spouse.Position) * 0.5f + new Vector2(32f, 32f) : spouse.Position + new Vector2(32f, 32f);

		created = CommitCapturedPhoto(TownPhotoKind.SpouseOutfit, loc, center, new[] { spouse }, spouse.Name, "", locName, locDisplay, caption, outfitSummary, true, false, true);
		return created != null;
	}

	private TownPhotoEntry? CommitCapturedPhoto(
		TownPhotoKind kind, GameLocation? location, Vector2 centerWorld, IReadOnlyList<NPC> subjects,
		string leadNpc, string photographer, string locationName, string locationDisplay,
		string caption, string outfitSummary, bool allowLiveWorldCapture, bool recordGossip, bool playLiveFeedback)
	{
		TownPhotoBook? book = LoadBook();
		if (book == null) return null;

		GameDate today = GameState.Today;
		string entryId = $"tp_{today.TotalDays}_{++_photoSeq}_{Guid.NewGuid().ToString("N")[..6]}";
		bool liveInCurrentMap = location != null && ReferenceEquals(location, Game1.currentLocation);

		bool heldAny = false;
		if (liveInCurrentMap)
		{
			for (int i = 0; i < subjects.Count; i++)
				if (subjects[i] is NPC s && !string.IsNullOrWhiteSpace(s.Name) && NpcBusy.TryHold(s.Name, PhotoBusyOwner, NpcBusyPriority.Ambient))
					heldAny = true;
			if (heldAny) _activeHoldExpireTick = Game1.ticks + BriefHoldTicks;
		}

		Texture2D? tex = _capture.CaptureTownPhoto(location, centerWorld, subjects, locationName, entryId, out string fileName, out byte[]? pngBytes, allowLiveWorldCapture);
		if (tex == null || string.IsNullOrWhiteSpace(fileName))
		{
			if (heldAny) ReleaseBriefAmbientHolds();
			return null;
		}

		string sha256 = pngBytes is { Length: > 0 } ? Convert.ToHexString(SHA256.HashData(pngBytes)) : "";
		List<string> participantNames = subjects.Where(n => n != null && !string.IsNullOrWhiteSpace(n.Name))
			.Select(n => n.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
		if (participantNames.Count == 0 && !string.IsNullOrWhiteSpace(leadNpc)) participantNames.Add(leadNpc.Trim());

		string cleanLead = !string.IsNullOrWhiteSpace(leadNpc) ? leadNpc.Trim() : (participantNames.FirstOrDefault() ?? "Haley");
		TownPhotoEntry entry = new()
		{
			Id = entryId, Kind = kind, LeadNpc = cleanLead, LeadDisplay = DisplayName(cleanLead),
			Participants = participantNames, Photographer = (photographer ?? "").Trim(),
			LocationName = (locationName ?? "").Trim(),
			LocationDisplay = string.IsNullOrWhiteSpace(locationDisplay) ? ResolveLocationDisplay(locationName) : locationDisplay.Trim(),
			Day = today.Day, Season = today.Season, Year = today.Year, TotalDay = today.TotalDays,
			Caption = TextTools.CleanForGame(caption), OutfitSummary = TextTools.CleanForGame(outfitSummary),
			FileName = fileName, Sha256 = sha256,
			Likes = ComputeInitialLikes(kind, participantNames.Count, photographer),
			ExhibitVotes = 0, CapturedByFarmerId = Game1.player?.UniqueMultiplayerID ?? 0
		};

		List<string> evicted = TownPhotoRules.AddEntry(book, entry);
		for (int i = 0; i < evicted.Count; i++) _capture.DeleteTownPhotoFile(evicted[i]);

		_store()?.MarkDirty(TownPhotoBook.Path);
		Net?.PushNow(TownPhotoBook.Path);
		if (pngBytes is { Length: > 0 }) PushPhotoToLinkedPeers(entry, pngBytes);
		if (playLiveFeedback && liveInCurrentMap && location != null)
			PlayLiveCameraFeedback(location, centerWorld, subjects, kind, entry.Photographer, entry.OutfitSummary);
		if (recordGossip) RecordPhotoGossip(entry, today);
		if (kind is TownPhotoKind.GroupPhoto or TownPhotoKind.MasqueradeBall) TryPostGroupPhotoChat(entry);

		TryEnrichCaptionWithAiAsync(entry);
		OnPhotoCaptured?.Invoke(entry);
		OnPhotoBookChanged?.Invoke();
		_log.Debug($"小镇实景拍照入册：id={entry.Id} kind={entry.Kind} loc={entry.LocationName} members=[{string.Join(",", entry.Participants)}] live={liveInCurrentMap} file={entry.FileName}");
		return entry;
	}

	private void PlayLiveCameraFeedback(GameLocation location, Vector2 centerWorld, IReadOnlyList<NPC> subjects, TownPhotoKind kind, string photographer, string outfitSummary)
	{
		try { try { Game1.playSound("cameraNoise"); } catch { Game1.playSound("shwip"); } } catch { }
		try
		{
			location.temporarySprites.Add(new TemporaryAnimatedSprite("TileSheets\\animations", new Rectangle(0, 640, 64, 64), 45f, 6, 0, centerWorld - new Vector2(32f, 48f), false, false)
			{
				color = new Color(255, 252, 232), alphaFade = 0.04f, layerDepth = 1f
			});
			for (int i = 0; i < FlashStarRects.Length; i++)
			{
				location.temporarySprites.Add(new TemporaryAnimatedSprite("LooseSprites\\Cursors", FlashStarRects[i], 900f, 1, 0, centerWorld + new Vector2((i - 1) * 20f, -52f), false, false, 1f, 0.03f, Color.White, 3f, 0f, 0f, 0.04f)
				{
					motion = new Vector2((i - 1) * 1.4f, -2.1f), acceleration = new Vector2(0f, 0.08f)
				});
			}
		}
		catch { }

		NPC? lead = subjects.Count > 0 ? subjects[0] : null;
		if (lead != null && ReferenceEquals(lead.currentLocation, location))
		{
			lead.doEmote(kind == TownPhotoKind.SpouseOutfit ? 20 : 32);
			string bubble = kind switch
			{
				TownPhotoKind.GroupPhoto => Tr.Get("fashion.photo.bubble.group", "来来来，大家靠拢一点，笑一个——咔嚓！"),
				TownPhotoKind.MasqueradeBall => Tr.Get("fashion.photo.bubble.masquerade", "今晚的盛装绝对要拍下来留念，咔嚓！"),
				TownPhotoKind.SpouseOutfit => Tr.Get("fashion.photo.bubble.spouse", "今天这身挺衬我们的吧？快凑过来合拍一张！"),
				TownPhotoKind.HaleyStreetShot => Tr.Get("fashion.photo.bubble.haleySubject", "欸，海莉抓拍到了？我今天的造型还上镜吧！"),
				_ => string.IsNullOrWhiteSpace(outfitSummary)
					? Tr.Get("fashion.photo.bubble.selfie", "趁着光线正好，自拍一张发鹈鹕图！")
					: Tr.Get("fashion.photo.bubble.selfieOutfit", "今天{{outfit}}，必须自拍留一张！", ("outfit", outfitSummary))
			};
			NpcSpeech.Say(lead, bubble, 4200);
		}

		if (string.Equals(photographer, "Haley", StringComparison.OrdinalIgnoreCase))
		{
			NPC? haley = GameState.FindNpc("Haley");
			if (haley != null && ReferenceEquals(haley.currentLocation, location) && !ReferenceEquals(haley, lead))
			{
				haley.doEmote(32);
				NpcSpeech.Say(haley, Tr.Get("fashion.photo.bubble.haleyCam", "别动，这束光刚刚好——咔嚓！完美！"), 4000);
			}
		}
	}

	private void RecordPhotoGossip(TownPhotoEntry entry, GameDate today)
	{
		try
		{
			string members = string.Join("、", entry.Participants.Take(4).Select(DisplayName));
			string text = entry.Kind switch
			{
				TownPhotoKind.HaleyStreetShot => Tr.Get("fashion.photo.gossip.haley", "海莉今天在{{place}}给{{lead}}拍了一张街拍大片，镇上好多人都在鹈鹕图下面点赞。", ("place", entry.LocationDisplay), ("lead", entry.LeadDisplay)),
				TownPhotoKind.MasqueradeBall => Tr.Get("fashion.photo.gossip.masquerade", "{{members}}在星落餐吧换装舞会上拍了张大合影，听说下一期《鹈鹕镇周报》都想登头版。", ("members", members)),
				_ => Tr.Get("fashion.photo.gossip.group", "{{members}}今天在{{place}}凑在一起拍了张热闹大合影，看着心情都跟着明快起来。", ("members", members), ("place", entry.LocationDisplay))
			};
			_social.Gossip.AddVillageMoment(today.Day, today.Season, today.Year, text, text, entry.Participants, originType: "town_photo", originId: entry.Id);
		}
		catch (Exception ex) { _log.Debug($"小镇实景照片写八卦跳过：{ex.Message}"); }
	}

	private void TryPostGroupPhotoChat(TownPhotoEntry entry)
	{
		if (_residents == null || _residents.IsBusy || entry.Participants.Count == 0) return;
		try
		{
			IReadOnlyList<NPC> members = _residents.Members();
			if (members.Count == 0) return;
			HashSet<string> memberSet = new(members.Select(m => m.Name), StringComparer.OrdinalIgnoreCase);
			List<string> speakers = entry.Participants.Where(p => memberSet.Contains(p)).Take(2).ToList();
			if (speakers.Count == 0) return;
			List<GroupLine> lines = new()
			{
				new GroupLine(speakers[0], Tr.Get("fashion.photo.groupChat.line1", "刚在{{place}}和大家拍了张合影《{{caption}}》，已经传到小镇相册和鹈鹕图啦！", ("place", entry.LocationDisplay), ("caption", entry.Caption)), "happy")
			};
			if (speakers.Count >= 2)
				lines.Add(new GroupLine(speakers[1], Tr.Get("fashion.photo.groupChat.line2", "哈哈这张拍得真自然！回头记得去海莉的摄影展板给咱们点个赞呀！"), "happy"));
			_residents.PostScripted(lines);
		}
		catch (Exception ex) { _log.Debug($"小镇合影发居民群动态跳过：{ex.Message}"); }
	}

	private void TryEnrichCaptionWithAiAsync(TownPhotoEntry entry)
	{
		if (!_config().AiOn || Ai == null || entry == null || string.IsNullOrWhiteSpace(entry.Id)) return;
		int epoch = _epoch;
		IAiSender ai = Ai;
		string photoId = entry.Id;
		string language = Language?.Invoke() ?? "中文";
		string members = string.Join("、", entry.Participants.Select(DisplayName));
		string sys = $"You write ultra-short Polaroid photo captions for Stardew Valley villagers. Reply in {language} with ONLY the caption text (8-18 characters, no quotes, no hashtags, no emojis).";
		string user = $"Photo kind: {entry.Kind}\nLocation: {entry.LocationDisplay}\nSubjects: {members}\nPhotographer: {(string.IsNullOrWhiteSpace(entry.Photographer) ? "auto-timer" : DisplayName(entry.Photographer))}\nOutfit note: {entry.OutfitSummary}\nWrite one warm, witty caption.";

		_ = Task.Run(async () =>
		{
			bool entered = false;
			string? refined = null;
			try
			{
				entered = await _captionAiGate.WaitAsync(0).ConfigureAwait(false);
				if (entered)
				{
					using CancellationTokenSource cts = new(TimeSpan.FromSeconds(12));
					AiResult res = await ai.SendAsync(new ChatRequest(CaptionRequestName, sys, user, 120, 0.85), cts.Token).ConfigureAwait(false);
					if (res.Ok && !string.IsNullOrWhiteSpace(res.Text))
					{
						string cleaned = CleanSingleLine(res.Text, maxChars: 24);
						if (cleaned.Length >= 4) refined = cleaned;
					}
				}
			}
			catch (Exception ex) { _log.Debug($"小镇照片 AI 题字跳过（保留本地题字）：{ex.Message}"); }
			finally { if (entered) _captionAiGate.Release(); }

			if (string.IsNullOrWhiteSpace(refined)) return;
			MainThread.Run(() =>
			{
				if (epoch != _epoch || !Context.IsWorldReady) return;
				TownPhotoEntry? target = LoadBook()?.Entries.FirstOrDefault(e => string.Equals(e.Id, photoId, StringComparison.OrdinalIgnoreCase));
				if (target != null)
				{
					target.Caption = refined!;
					_store()?.MarkDirty(TownPhotoBook.Path);
					Net?.PushNow(TownPhotoBook.Path);
					OnPhotoBookChanged?.Invoke();
				}
			});
		});
	}

	// ================= 候选筛选与影展评语 =================

	private NPC? PickSelfieCandidate(bool isDebug)
	{
		if (_wardrobe?.TodayOutfits is { Count: > 0 } outfits)
		{
			for (int i = 0; i < outfits.Count; i++)
			{
				NPC? npc = GameState.FindNpc(outfits[i].NpcName);
				if (npc != null && (isDebug ? IsValidAdultPhotoNpc(npc) : IsNpcAvailableForAmbientPhoto(npc))) return npc;
			}
		}
		if (Game1.currentLocation != null)
		{
			NPC? local = Game1.currentLocation.characters.FirstOrDefault(n => isDebug ? IsValidAdultPhotoNpc(n) : IsNpcAvailableForAmbientPhoto(n));
			if (local != null) return local;
		}
		return PickBestFallbackVillager(requireAmbientFree: !isDebug);
	}

	private NPC? PickHaleyStreetSubject(NPC? haley, bool isDebug)
	{
		if (haley?.currentLocation != null)
		{
			NPC? nearby = haley.currentLocation.characters.FirstOrDefault(n =>
				n != null && !string.Equals(n.Name, "Haley", StringComparison.OrdinalIgnoreCase) && (isDebug ? IsValidAdultPhotoNpc(n) : IsNpcAvailableForAmbientPhoto(n)));
			if (nearby != null) return nearby;
		}
		if (_wardrobe?.TodayOutfits is { Count: > 0 } outfits)
		{
			for (int i = 0; i < outfits.Count; i++)
			{
				if (string.Equals(outfits[i].NpcName, "Haley", StringComparison.OrdinalIgnoreCase)) continue;
				NPC? npc = GameState.FindNpc(outfits[i].NpcName);
				if (npc != null && (isDebug ? IsValidAdultPhotoNpc(npc) : IsNpcAvailableForAmbientPhoto(npc))) return npc;
			}
		}
		return PickBestFallbackVillager(requireAmbientFree: !isDebug, excludeName: "Haley") ?? haley;
	}

	private (GameLocation? Location, List<NPC> Crowd) FindGroupPhotoCrowd(bool isDebug)
	{
		GameLocation? bestLoc = null;
		List<NPC> bestCrowd = new();
		foreach (GameLocation? loc in GroupHotspotLocations.Select(Game1.getLocationFromName).Prepend(Game1.currentLocation).Where(l => l != null).Distinct())
		{
			if (loc == null) continue;
			List<NPC> available = loc.characters.Where(n => isDebug ? IsValidAdultPhotoNpc(n) : IsNpcAvailableForAmbientPhoto(n))
				.DistinctBy(n => n.Name, StringComparer.OrdinalIgnoreCase).ToList();
			if (available.Count > bestCrowd.Count) { bestLoc = loc; bestCrowd = available; }
		}

		if (isDebug && bestCrowd.Count < 3)
		{
			HashSet<string> seen = new(bestCrowd.Select(n => n.Name), StringComparer.OrdinalIgnoreCase);
			foreach (NPC npc in Utility.getAllVillagers())
			{
				if (bestCrowd.Count >= 4) break;
				if (IsValidAdultPhotoNpc(npc) && seen.Add(npc.Name)) bestCrowd.Add(npc);
			}
			bestLoc ??= Game1.getLocationFromName("Saloon") ?? Game1.getLocationFromName("Town") ?? Game1.currentLocation;
		}
		return (bestLoc, bestCrowd);
	}

	private NPC? PickBestFallbackVillager(bool requireAmbientFree = false, string? excludeName = null)
	{
		foreach (NPC npc in Utility.getAllVillagers())
		{
			if (!string.IsNullOrWhiteSpace(excludeName) && string.Equals(npc?.Name, excludeName, StringComparison.OrdinalIgnoreCase)) continue;
			if (requireAmbientFree ? IsNpcAvailableForAmbientPhoto(npc) : IsValidAdultPhotoNpc(npc)) return npc;
		}
		return null;
	}

	private bool IsValidAdultPhotoNpc(NPC? npc)
		=> npc != null && npc.IsVillager && !string.IsNullOrWhiteSpace(npc.Name) && !NpcBusy.IsStandIn(npc)
		   && !ChildSafety.IsChild(npc.Name, npc.Age) && (_npcs == null || _npcs.IsEnabled(npc));

	private bool IsNpcAvailableForAmbientPhoto(NPC? npc)
		=> IsValidAdultPhotoNpc(npc) && npc != null && !npc.isSleeping.Value && !npc.IsInvisible && npc.currentLocation != null
		   && NpcBusy.PriorityOf(npc.Name) < NpcBusyPriority.Ambient && !NpcBusy.IsBySources(npc.Name);

	private void ClearTransientState()
	{
		_dailySlots.Clear();
		_reassemblyBuffers.Clear();
		_clientRequestedAtUtc.Clear();
		ReleaseBriefAmbientHolds();
	}

	private void ReleaseBriefAmbientHolds()
	{
		_activeHoldExpireTick = 0;
		NpcBusy.ReleaseAll(PhotoBusyOwner);
	}

	private static string ComputeExhibitReviewSignature(int year, string season, IReadOnlyList<TownPhotoEntry> highlights)
	{
		StringBuilder sb = new();
		sb.Append(TownPhotoRules.SeasonKey(year, season));
		for (int i = 0; i < highlights.Count; i++) sb.Append('|').Append(highlights[i].Id).Append(':').Append(highlights[i].ExhibitVotes);
		return sb.ToString();
	}

	private (string Haley, string Emily) BuildOfflineExhibitReviews(IReadOnlyList<TownPhotoEntry> highlights, string season)
	{
		if (highlights == null || highlights.Count == 0)
		{
			return (
				Tr.Get("fashion.photo.exhibit.haleyEmpty", "展板还空着呢！等镇上多攒几张好照片，我一定替大家调出杂志封面级质感。"),
				Tr.Get("fashion.photo.exhibit.emilyEmpty", "我已经备好彩带和布景啦，等大家的新穿搭照片一挂上来，这里一定会闪闪发光！")
			);
		}
		TownPhotoEntry top = highlights[0];
		string lead = string.IsNullOrWhiteSpace(top.LeadDisplay) ? DisplayName(top.LeadNpc) : top.LeadDisplay;
		string caption = string.IsNullOrWhiteSpace(top.Caption) ? top.LocationDisplay : top.Caption;
		string outfit = string.IsNullOrWhiteSpace(top.OutfitSummary) ? SeasonDisplay(season) : top.OutfitSummary;
		return (
			Tr.Get("fashion.photo.exhibit.haleyFallback", "这一期我最看好《{{caption}}》！{{lead}}的构图和光线抓得太准了，完全有资格挂在展板正中央。", ("caption", caption), ("lead", lead)),
			Tr.Get("fashion.photo.exhibit.emilyFallback", "看到大家在照片里流露出的色彩和气场真让人开心！特别是{{lead}}的{{outfit}}，整块展板都跟着亮起来了。", ("lead", lead), ("outfit", outfit))
		);
	}

	private (string System, string User) BuildExhibitDualReviewPrompt(string language, GameDate today, IReadOnlyList<TownPhotoEntry> highlights)
	{
		StringBuilder sb = new();
		sb.AppendLine($"Season: Year {today.Year} {today.Season}, Exhibit Highlights ({highlights.Count} photos):");
		for (int i = 0; i < highlights.Count; i++)
		{
			TownPhotoEntry p = highlights[i];
			sb.AppendLine($"- #{i + 1} [{p.Kind}] \"{p.Caption}\" at {p.LocationDisplay}, subjects: {string.Join(", ", p.Participants.Select(DisplayName))}, outfit: {p.OutfitSummary}, votes: {p.ExhibitVotes}, likes: {p.Likes}");
		}
		sb.AppendLine("Return ONLY valid JSON: {\"haley\": \"...\", \"emily\": \"...\"}.");
		string system = $"You roleplay Haley (confident fashion photographer focused on lighting, framing, style) and Emily (warm bohemian seamstress focused on color aura, joy, community spirit) curating Stardew Valley's seasonal photo exhibit. Respond strictly in {language} as a single JSON object with keys \"haley\" and \"emily\", each 1-2 lively sentences (25-75 characters), no markdown fences, no emojis.";
		return (system, sb.ToString());
	}

	private static bool TryParseDualReviewJson(string raw, out string haley, out string emily)
	{
		haley = "";
		emily = "";
		if (string.IsNullOrWhiteSpace(raw)) return false;
		string trimmed = raw.Trim();
		int start = trimmed.IndexOf('{');
		int end = trimmed.LastIndexOf('}');
		if (start < 0 || end <= start) return false;
		try
		{
			using JsonDocument doc = JsonDocument.Parse(trimmed.Substring(start, end - start + 1));
			if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
			foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
			{
				if (prop.Value.ValueKind != JsonValueKind.String) continue;
				if (prop.Name.Equals("haley", StringComparison.OrdinalIgnoreCase)) haley = CleanSingleLine(prop.Value.GetString(), 120);
				else if (prop.Name.Equals("emily", StringComparison.OrdinalIgnoreCase)) emily = CleanSingleLine(prop.Value.GetString(), 120);
			}
			return haley.Length >= 4 && emily.Length >= 4;
		}
		catch { return false; }
	}

	private void CacheExhibitReview(TownPhotoBook? book, string signature, string haley, string emily)
	{
		if (book == null || !IsHostAuthority) return;
		book.CachedExhibitReviewKey = signature;
		book.CachedHaleyReview = haley;
		book.CachedEmilyReview = emily;
		_store()?.MarkDirty(TownPhotoBook.Path);
		Net?.PushNow(TownPhotoBook.Path);
	}

	// ================= 通用内部辅助 =================

	private void SyncExhibitVotesToHostSnapshot(TownPhotoBook book, bool broadcast)
	{
		if (_fashionNet == null || !_fashionNet.IsHostAuthority) return;
		Dictionary<string, int> votes = new(StringComparer.OrdinalIgnoreCase);
		for (int i = 0; i < book.Entries.Count; i++)
			if (book.Entries[i] is TownPhotoEntry e && !string.IsNullOrWhiteSpace(e.Id) && e.ExhibitVotes > 0)
				votes[e.Id] = e.ExhibitVotes;
		_fashionNet.UpdateHostSnapshot(snap => snap.ExhibitVotes = votes, broadcast: broadcast);
	}

	private IReadOnlyCollection<long> ResolveLinkedPeers()
		=> Net != null ? Net.Peers : (Game1.otherFarmers is { Count: > 0 } others ? others.Keys.ToList() : Array.Empty<long>());

	private string ResolveFileNameForChunkRequest(PhotoChunkRequest req)
	{
		if (!string.IsNullOrWhiteSpace(req.FileName)) return Path.GetFileName(req.FileName.Trim());
		TownPhotoEntry? found = LoadBook()?.Entries.FirstOrDefault(e => e != null && string.Equals(e.Id, req.PhotoId, StringComparison.OrdinalIgnoreCase));
		return found != null && !string.IsNullOrWhiteSpace(found.FileName) ? Path.GetFileName(found.FileName.Trim()) : "";
	}

	private void PruneStaleReassemblyBuffers(bool forceEvictOldest = false)
	{
		DateTime now = DateTime.UtcNow;
		List<string> expired = new();
		string? oldestKey = null;
		DateTime oldestTime = DateTime.MaxValue;
		foreach (KeyValuePair<string, ChunkReassemblyBuffer> kv in _reassemblyBuffers)
		{
			if (now - kv.Value.LastUpdatedUtc > ChunkReassemblyTimeout) expired.Add(kv.Key);
			else if (kv.Value.LastUpdatedUtc < oldestTime) { oldestTime = kv.Value.LastUpdatedUtc; oldestKey = kv.Key; }
		}
		for (int i = 0; i < expired.Count; i++) _reassemblyBuffers.Remove(expired[i]);
		if (forceEvictOldest && _reassemblyBuffers.Count >= MaxInFlightBuffers && oldestKey != null) _reassemblyBuffers.Remove(oldestKey);
	}

	private static byte[]? AssembleChunks(ChunkReassemblyBuffer buf)
	{
		int total = 0;
		for (int i = 0; i < buf.TotalChunks; i++)
		{
			byte[]? part = buf.Chunks[i];
			if (part == null || part.Length == 0 || (total += part.Length) > MaxPhotoBytesSafety) return null;
		}
		byte[] combined = new byte[total];
		int offset = 0;
		for (int i = 0; i < buf.TotalChunks; i++)
		{
			byte[] part = buf.Chunks[i]!;
			Buffer.BlockCopy(part, 0, combined, offset, part.Length);
			offset += part.Length;
		}
		return combined;
	}

	private static int FindFirstMissingChunkIndex(ChunkReassemblyBuffer buf)
	{
		for (int i = 0; i < buf.TotalChunks; i++) if (buf.Chunks[i] == null) return i;
		return 0;
	}

	private static string MakeReassemblyKey(long peerId, string photoId, string fileName)
		=> $"{peerId}|{(!string.IsNullOrWhiteSpace(photoId) ? photoId.Trim() : fileName)}";

	private static string ResolveSafeFileName(string? fileName, string? photoId)
	{
		string candidate = !string.IsNullOrWhiteSpace(fileName) ? Path.GetFileName(fileName.Trim()) : SanitizeToken(photoId, 32) + ".png";
		if (string.IsNullOrWhiteSpace(candidate) || candidate is "." or "..") candidate = "town_photo.png";
		return candidate.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? candidate : candidate + ".png";
	}

	private static (int Year, string Season) ParseSeasonKeyOrToday(string? seasonKey)
	{
		GameDate today = GameState.Today;
		if (!string.IsNullOrWhiteSpace(seasonKey))
		{
			int sep = seasonKey.IndexOf('_');
			if (sep > 0 && sep < seasonKey.Length - 1 && int.TryParse(seasonKey.AsSpan(0, sep), out int y) && y > 0)
			{
				string s = seasonKey.Substring(sep + 1).Trim().ToLowerInvariant();
				if (s is "spring" or "summer" or "fall" or "winter") return (y, s);
			}
		}
		return (today.Year, today.Season);
	}

	private static TownPhotoKind ParseDebugPhotoKind(string? raw) => (raw ?? "").Trim().ToLowerInvariant() switch
	{
		"haley" or "street" or "haley_street" => TownPhotoKind.HaleyStreetShot,
		"group" or "crowd" or "party" => TownPhotoKind.GroupPhoto,
		"spouse" or "couple" or "outfit" => TownPhotoKind.SpouseOutfit,
		"masquerade" or "ball" => TownPhotoKind.MasqueradeBall,
		_ => TownPhotoKind.TownSelfie
	};

	private static int ComputeInitialLikes(TownPhotoKind kind, int participantCount, string? photographer)
	{
		int baseLikes = kind switch { TownPhotoKind.MasqueradeBall => 18, TownPhotoKind.GroupPhoto => 12, TownPhotoKind.HaleyStreetShot => 10, TownPhotoKind.SpouseOutfit => 9, _ => 6 };
		return baseLikes + Math.Min(8, participantCount * 2) + (string.Equals(photographer, "Haley", StringComparison.OrdinalIgnoreCase) ? 3 : 0);
	}

	private static Vector2 ComputeCrowdCenter(IReadOnlyList<NPC> crowd)
	{
		if (crowd.Count == 0) return Vector2.Zero;
		float sx = 0f, sy = 0f;
		for (int i = 0; i < crowd.Count; i++) { sx += crowd[i].Position.X; sy += crowd[i].Position.Y; }
		return new Vector2(sx / crowd.Count + 32f, sy / crowd.Count + 32f);
	}

	private static FormalVenueId MapLocationToVenue(string? locationName)
	{
		string loc = (locationName ?? "").Trim();
		if (loc.Equals("Saloon", StringComparison.OrdinalIgnoreCase)) return FormalVenueId.SaloonBilliards;
		if (loc.StartsWith("Island", StringComparison.OrdinalIgnoreCase)) return FormalVenueId.IslandGetaway;
		if (loc.Equals("Woods", StringComparison.OrdinalIgnoreCase) || loc.Equals("Forest", StringComparison.OrdinalIgnoreCase)) return FormalVenueId.WoodsPicnic;
		if (loc.Equals("ArchaeologyHouse", StringComparison.OrdinalIgnoreCase)) return FormalVenueId.RainyMuseum;
		return FormalVenueId.BeachSunset;
	}

	private static string ResolveLocationDisplay(string? locationName)
	{
		if (string.IsNullOrWhiteSpace(locationName)) return Tr.Get("fashion.photo.loc.town", "鹈鹕镇广场");
		string raw = locationName.Trim();
		string norm = raw.ToLowerInvariant();
		string? mapped = norm switch
		{
			"saloon" => Tr.Get("fashion.photo.loc.saloon", "星落餐吧"),
			"town" => Tr.Get("fashion.photo.loc.town", "鹈鹕镇广场"),
			"beach" => Tr.Get("fashion.photo.loc.beach", "海滩"),
			"islandsouth" or "islandnorth" or "islandwest" or "islandeast" or "islandsoutheast" or "islandsoutheastcave" or "islandhut" or "islandshrine" or "islandfieldoffice" => Tr.Get("fashion.photo.loc.island", "姜岛度假区"),
			"islandfarmhouse" => Tr.Get("fashion.photo.loc.islandFarmHouse", "姜岛农舍"),
			"mountain" => Tr.Get("fashion.photo.loc.mountain", "深山湖畔"),
			"forest" or "woods" => Tr.Get("fashion.photo.loc.forest", "煤矿森林"),
			"desert" or "desertfestival" => Tr.Get("fashion.photo.loc.desert", "卡利科沙漠"),
			"farmhouse" => Tr.Get("fashion.photo.loc.farmHouse", "农舍"),
			"farm" or "farmcave" => Tr.Get("fashion.photo.loc.farm", "农场"),
			"seedshop" => Tr.Get("fashion.photo.loc.seedShop", "皮埃尔杂货店"),
			"communitycenter" => Tr.Get("fashion.photo.loc.communityCenter", "社区中心"),
			"samhouse" => Tr.Get("fashion.photo.loc.samHouse", "山姆家"),
			"haleyhouse" => Tr.Get("fashion.photo.loc.haleyHouse", "海莉姐妹家"),
			"joshhouse" => Tr.Get("fashion.photo.loc.joshHouse", "亚历克斯家"),
			"sciencehouse" => Tr.Get("fashion.photo.loc.scienceHouse", "罗宾木匠铺"),
			"animalshop" => Tr.Get("fashion.photo.loc.animalShop", "玛妮牧场"),
			"leahhouse" => Tr.Get("fashion.photo.loc.leahHouse", "莉亚小屋"),
			"elliotthouse" => Tr.Get("fashion.photo.loc.elliottHouse", "艾利欧特海边木屋"),
			"harveyroom" => Tr.Get("fashion.photo.loc.harveyRoom", "哈维诊所楼上"),
			"hospital" => Tr.Get("fashion.photo.loc.hospital", "哈维诊所"),
			"sebastianroom" => Tr.Get("fashion.photo.loc.sebastianRoom", "塞巴斯蒂安房间"),
			"blacksmith" => Tr.Get("fashion.photo.loc.blacksmith", "克林特铁匠铺"),
			"fishshop" => Tr.Get("fashion.photo.loc.fishShop", "威利鱼店"),
			"trailer" or "trailer_big" => Tr.Get("fashion.photo.loc.trailer", "帕姆和潘妮家"),
			"archaeologyhouse" => Tr.Get("fashion.photo.loc.archaeologyHouse", "鹈鹕镇博物馆"),
			"jojamart" => Tr.Get("fashion.photo.loc.jojaMart", "Joja超市"),
			"tent" => Tr.Get("fashion.photo.loc.tent", "莱纳斯帐篷"),
			"wizardhouse" or "wizardhousebasement" => Tr.Get("fashion.photo.loc.wizardHouse", "法师塔"),
			"bathhouse_pool" or "bathhouse_entry" or "bathhouse_menslocker" or "bathhouse_womenslocker" => Tr.Get("fashion.photo.loc.bathHouse", "温泉"),
			"busstop" => Tr.Get("fashion.photo.loc.busStop", "巴士站"),
			"backwoods" => Tr.Get("fashion.photo.loc.backwoods", "后山小路"),
			"railroad" => Tr.Get("fashion.photo.loc.railroad", "铁路"),
			"cabin" => Tr.Get("fashion.photo.loc.cabin", "联机小屋"),
			"sandyhouse" => Tr.Get("fashion.photo.loc.sandyHouse", "绿洲商店"),
			"manorhouse" => Tr.Get("fashion.photo.loc.manorHouse", "镇长庄园"),
			"adventureguild" => Tr.Get("fashion.photo.loc.adventureGuild", "冒险家公会"),
			"mine" => Tr.Get("fashion.photo.loc.mine", "矿井入口"),
			"sewer" => Tr.Get("fashion.photo.loc.sewer", "下水道"),
			"movietheater" => Tr.Get("fashion.photo.loc.movieTheater", "电影院"),
			"sunroom" => Tr.Get("fashion.photo.loc.sunroom", "卡洛琳茶室"),
			"greenhouse" => Tr.Get("fashion.photo.loc.greenhouse", "农场温室"),
			"beachnightmarket" => Tr.Get("fashion.photo.loc.nightMarket", "冬日夜市"),
			"club" => Tr.Get("fashion.photo.loc.club", "绿洲俱乐部"),
			"summit" => Tr.Get("fashion.photo.loc.summit", "山巅"),
			"caldera" => Tr.Get("fashion.photo.loc.caldera", "火山口"),
			"qinutroom" => Tr.Get("fashion.photo.loc.qiNutRoom", "齐先生核桃屋"),
			_ => null
		};
		if (!string.IsNullOrWhiteSpace(mapped)) return mapped!;
		if (norm.StartsWith("cabin", StringComparison.Ordinal)) return Tr.Get("fashion.photo.loc.cabin", "联机小屋");
		if (norm.StartsWith("island", StringComparison.Ordinal)) return Tr.Get("fashion.photo.loc.island", "姜岛度假区");
		if (norm.StartsWith("bathhouse_", StringComparison.Ordinal)) return Tr.Get("fashion.photo.loc.bathHouse", "温泉");
		if (norm.StartsWith("undergroundmine", StringComparison.Ordinal)) return Tr.Get("fashion.photo.loc.mine", "矿井入口");
		if (norm.StartsWith("volcanodungeon", StringComparison.Ordinal)) return Tr.Get("fashion.photo.loc.caldera", "火山口");
		if (norm.StartsWith("cellar", StringComparison.Ordinal)) return Tr.Get("fashion.photo.loc.farmHouse", "农舍");
		if (norm.StartsWith("shed", StringComparison.Ordinal) || norm.StartsWith("barn", StringComparison.Ordinal) || norm.StartsWith("coop", StringComparison.Ordinal) || norm.StartsWith("slimehutch", StringComparison.Ordinal) || norm.StartsWith("slime hutch", StringComparison.Ordinal)) return Tr.Get("fashion.photo.loc.farm", "农场");

		try
		{
			string? displayName = Game1.getLocationFromName(raw)?.DisplayName?.Trim();
			if (!string.IsNullOrWhiteSpace(displayName) && displayName != "?" && displayName != "???"
				&& !displayName.Contains("[LocalizedText", StringComparison.OrdinalIgnoreCase)
				&& !string.Equals(displayName, raw, StringComparison.OrdinalIgnoreCase))
				return displayName;
		}
		catch { }

		string placeName = AISV.Core.Social.Web.Places.Name(raw);
		if (!string.IsNullOrWhiteSpace(placeName) && !string.Equals(placeName, raw, StringComparison.OrdinalIgnoreCase))
			return placeName;
		return Tr.Get("fashion.photo.loc.other", "鹈鹕镇周边");
	}

	private static string SeasonDisplay(string? season) => (season ?? "spring").Trim().ToLowerInvariant() switch
	{
		"summer" => Tr.Get("fashion.photo.season.summer", "夏日"),
		"fall" => Tr.Get("fashion.photo.season.fall", "秋日"),
		"winter" => Tr.Get("fashion.photo.season.winter", "冬日"),
		_ => Tr.Get("fashion.photo.season.spring", "春日")
	};

	private static string SanitizeToken(string? raw, int maxLen)
	{
		string s = new string((raw ?? "").Trim().Select(c => char.IsLetterOrDigit(c) || c is '_' or '-' ? c : '_').ToArray()).Trim('_');
		if (s.Length == 0) s = "photo";
		return s.Length <= maxLen ? s : s[..maxLen];
	}

	private static string CleanSingleLine(string? raw, int maxChars)
	{
		if (string.IsNullOrWhiteSpace(raw)) return "";
		string cleaned = TextTools.CleanForGame(raw).Replace('\r', ' ').Replace('\n', ' ').Trim().Trim('"', '“', '”', '「', '」', '『', '』');
		return cleaned.Length <= maxChars ? cleaned : TextTools.Truncate(cleaned, maxChars);
	}

	private TownPhotoBook? LoadBook()
	{
		TownPhotoBook? book = _store()?.Get(TownPhotoBook.Path, TownPhotoBook.Doc);
		if (book?.Entries != null && (!ReferenceEquals(book, _normalizedBookRef) || book.Entries.Count != _normalizedBookCount))
		{
			for (int i = 0; i < book.Entries.Count; i++)
			{
				TownPhotoEntry e = book.Entries[i];
				if (e != null && !string.IsNullOrWhiteSpace(e.LocationName)
					&& (string.IsNullOrWhiteSpace(e.LocationDisplay) || string.Equals(e.LocationDisplay.Trim(), e.LocationName.Trim(), StringComparison.OrdinalIgnoreCase)))
				{
					string resolved = ResolveLocationDisplay(e.LocationName);
					if (!string.Equals(resolved, e.LocationDisplay, StringComparison.Ordinal)) e.LocationDisplay = resolved;
				}
			}
			_normalizedBookRef = book;
			_normalizedBookCount = book.Entries.Count;
		}
		return book;
	}

	private string DisplayName(string? npcName)
	{
		if (string.IsNullOrWhiteSpace(npcName)) return "";
		string clean = npcName.Trim();
		string? resolved = _npcs?.Names.Display(clean);
		return string.IsNullOrWhiteSpace(resolved) ? clean : resolved!;
	}

	private static string ResolveFarmerName(Farmer? farmer)
		=> !string.IsNullOrWhiteSpace(farmer?.Name) ? farmer!.Name.Trim() : Tr.Get("fashion.photo.defaultFarmer", "农夫");
}
