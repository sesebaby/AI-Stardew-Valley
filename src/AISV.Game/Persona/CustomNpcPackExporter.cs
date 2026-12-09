using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using AISV.Core.Diagnostics;
using AISV.Core.Persona;
using AISV.Core.Social.Personality;
using AISV.Game.Npcs;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Game.Persona;

/// <summary>自定义 NPC Content Patcher 包导出结果。</summary>
public sealed record ExportPackResult(
	bool Ok,
	string NpcId,
	string PackPath,
	string ShareCode,
	CharacterCard Card,
	string SpritePath,
	string PortraitPath,
	int TotalNpcsInPack,
	string Error = "",
	bool WasAlreadyInWorld = false,
	bool FlowerDanceAllowed = true,
	byte[]? SpritePngBytes = null,
	byte[]? PortraitPngBytes = null);

/// <summary>自定义 NPC 删除与重建内容包结果。</summary>
public sealed record DeletePackResult(
	bool Ok,
	string NpcId,
	string PackPath,
	int RemainingNpcsInPack,
	bool WasAlreadyInWorld = false,
	string Error = "");

/// <summary>
/// 自定义 NPC 草稿持久化与 Content Patcher 2.0.0 内容包导出器：
/// 将草稿保存至 Data/custom-npcs/drafts.json，在主线程编码 PNG 字节后通过原子替换写入
/// [CP] AISV Custom NPCs/ 下的 manifest.json、content.json 与 assets/*.png，并同步更新 CharacterCardStore。
/// </summary>
public sealed class CustomNpcPackExporter : IDisposable
{
	public const string PackDirectoryName = "[CP] AISV Custom NPCs";

	private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

	private static readonly JsonSerializerOptions DraftsJsonOptions = new()
	{
		WriteIndented = true,
		PropertyNameCaseInsensitive = true,
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
	};

	private readonly string _modDir;
	private readonly string _draftsPath;
	private readonly ILog _log;
	private readonly SemaphoreSlim _ioLock = new(1, 1);
	private readonly VanillaFarmerArtBuilder _artBuilder;
	private readonly bool _ownsArtBuilder;
	private List<CustomNpcDraft>? _cachedDrafts;
	private bool _disposed;

	public CustomNpcPackExporter(string modDir, ILog? log = null, VanillaFarmerArtBuilder? artBuilder = null, bool ownsArtBuilder = false)
	{
		_modDir = string.IsNullOrWhiteSpace(modDir) ? "." : Path.GetFullPath(modDir);
		_draftsPath = Path.Combine(_modDir, "Data", "custom-npcs", "drafts.json");
		_log = log ?? NullLog.Instance;
		if (artBuilder != null)
		{
			_artBuilder = artBuilder;
			_ownsArtBuilder = ownsArtBuilder;
		}
		else
		{
			_artBuilder = new VanillaFarmerArtBuilder(_log);
			_ownsArtBuilder = true;
		}
	}

	/// <summary>
	/// 解析 Content Patcher 导出根目录（[CP] AISV Custom NPCs）：
	/// 1) 优先检查环境变量 AISV_CUSTOM_NPC_OUT_DIR（用于隔离实机测试）；
	/// 2) 否则取 modDir 的父目录（即当前生效的 --mods-path 文件夹）。
	/// </summary>
	public static string ResolvePackRoot(string modDir)
	{
		string? envOut = Environment.GetEnvironmentVariable("AISV_CUSTOM_NPC_OUT_DIR");
		if (!string.IsNullOrWhiteSpace(envOut))
		{
			string full = NormalizeDirectoryPath(envOut);
			return string.Equals(Path.GetFileName(full), PackDirectoryName, StringComparison.OrdinalIgnoreCase)
				? full
				: Path.Combine(full, PackDirectoryName);
		}

		string normalizedModDir = string.IsNullOrWhiteSpace(modDir)
			? Path.GetFullPath(".")
			: NormalizeDirectoryPath(modDir);
		string baseModsDir = Directory.GetParent(normalizedModDir)?.FullName ?? normalizedModDir;
		return Path.Combine(baseModsDir, PackDirectoryName);
	}

	private static string NormalizeDirectoryPath(string raw)
	{
		string trimmed = raw.Trim();
		if (trimmed.Length > 3)
		{
			trimmed = trimmed.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
			if (trimmed.Length == 2 && trimmed[1] == ':')
			{
				trimmed += Path.DirectorySeparatorChar;
			}
		}
		return Path.GetFullPath(trimmed);
	}

	/// <summary>读取当前已保存的全部自定义 NPC 草稿列表（线程安全）。</summary>
	public IReadOnlyList<CustomNpcDraft> LoadDrafts()
	{
		if (_disposed)
		{
			return Array.Empty<CustomNpcDraft>();
		}
		bool locked = false;
		try
		{
			_ioLock.Wait();
			locked = true;
			if (!TryEnsureDraftsLoadedLocked(out List<CustomNpcDraft> list, out _, out _))
			{
				return Array.Empty<CustomNpcDraft>();
			}
			return list.Select(CloneDraft).ToList();
		}
		catch (ObjectDisposedException)
		{
			return Array.Empty<CustomNpcDraft>();
		}
		finally
		{
			if (locked)
			{
				try { _ioLock.Release(); } catch (ObjectDisposedException) { }
			}
		}
	}

	/// <summary>获取已导出 Content Patcher 包的状态（是否存在、已包含 NPC 数、完整路径）。</summary>
	public (bool Exists, int NpcCount, string PackPath) GetPackStatus()
	{
		string packRoot = ResolvePackRoot(_modDir);
		string manifestPath = Path.Combine(packRoot, "manifest.json");
		string contentPath = Path.Combine(packRoot, "content.json");
		bool exists = File.Exists(manifestPath) && File.Exists(contentPath);
		if (!exists)
		{
			return (false, 0, packRoot);
		}

		int count = CountNpcsInContentJson(contentPath);
		if (count < 0)
		{
			count = LoadDrafts().Count;
		}
		return (true, count, packRoot);
	}

	/// <summary>检测该自定义 NPC 在当前存档（含联机全体农夫）中是否已婚、订婚或同居室友。</summary>
	public static bool IsMarriedOrEngagedInSave(string? npcId)
	{
		if (string.IsNullOrWhiteSpace(npcId))
		{
			return false;
		}
		string id = npcId.Trim();
		try
		{
			IEnumerable<Farmer>? farmers = Game1.getAllFarmers();
			if (farmers == null)
			{
				return false;
			}
			foreach (Farmer farmer in farmers)
			{
				if (farmer == null)
				{
					continue;
				}
				if (!string.IsNullOrWhiteSpace(farmer.spouse)
					&& string.Equals(farmer.spouse.Trim(), id, StringComparison.OrdinalIgnoreCase))
				{
					return true;
				}
				if (farmer.friendshipData != null)
				{
					foreach ((string key, Friendship? fs) in farmer.friendshipData.Pairs)
					{
						if (fs != null
							&& !string.IsNullOrWhiteSpace(key)
							&& string.Equals(key.Trim(), id, StringComparison.OrdinalIgnoreCase)
							&& (fs.IsMarried() || fs.IsEngaged() || fs.IsRoommate()))
						{
							return true;
						}
					}
				}
			}
		}
		catch
		{
			// 标题界面或存档未就绪时忽略
		}
		return false;
	}

	/// <summary>
	/// 归一化草稿、生成/校验 64x384 行走图与 128x128 立绘（必须在主线程调用以执行 SaveAsPng），
	/// 写入 drafts.json 与 [CP] AISV Custom NPCs/ 内容包文件，并同步保存角色卡。
	/// 支持传入 previousNpcId 执行安全改名迁移（拦截已婚改名与 ID 碰撞，自动清理旧文件与旧角色卡）。
	/// </summary>
	public ExportPackResult SaveDraftAndGeneratePack(
		GraphicsDevice gd,
		CustomNpcDraft draft,
		CharacterCardStore? cardStore,
		string? customSpritePngPath = null,
		string? customPortraitPngPath = null,
		string? previousNpcId = null)
	{
		string packRoot = ResolvePackRoot(_modDir);
		CustomNpcDraft normalized = CustomNpcStudioRules.NormalizeDraft(draft);
		normalized.UpdatedUtcIso = DateTime.UtcNow.ToString("O");

		if (_disposed)
		{
			return new ExportPackResult(false, normalized.NpcId, packRoot, "", new CharacterCard(), "", "", 0, "Exporter is disposed.");
		}
		if (gd == null || gd.IsDisposed)
		{
			return new ExportPackResult(false, normalized.NpcId, packRoot, "", new CharacterCard(), "", "", 0, "GraphicsDevice is unavailable.");
		}

		string? prevId = string.IsNullOrWhiteSpace(previousNpcId) ? null : previousNpcId.Trim();
		bool isRename = !string.IsNullOrEmpty(prevId)
			&& !string.Equals(prevId, normalized.NpcId, StringComparison.OrdinalIgnoreCase);

		if (isRename && IsMarriedOrEngagedInSave(prevId))
		{
			return new ExportPackResult(
				false,
				normalized.NpcId,
				packRoot,
				"",
				new CharacterCard(),
				"",
				"",
				0,
				"该角色在当前存档中已婚或已订婚，无法修改内部 ID。");
		}
		bool targetMarriedOrEngaged = IsMarriedOrEngagedInSave(normalized.NpcId)
			|| (!string.IsNullOrEmpty(prevId) && IsMarriedOrEngagedInSave(prevId));
		if (targetMarriedOrEngaged
			&& (!string.Equals(normalized.Appearance.Age, "Adult", StringComparison.OrdinalIgnoreCase) || !normalized.CanRomance))
		{
			return new ExportPackResult(
				false,
				normalized.NpcId,
				packRoot,
				"",
				new CharacterCard(),
				"",
				"",
				0,
				"该角色在当前存档中已婚或已订婚，无法改为非成年或关闭可恋爱。");
		}

		// 1. 在主线程编码 PNG 字节（自定义 PNG 或程序化生成 64x384 像素图）
		if (!TryEncodeSpriteBytes(gd, normalized, customSpritePngPath, out byte[] spriteBytes, out int spriteHeight, out string spriteBaseName, out string spriteError))
		{
			return new ExportPackResult(false, normalized.NpcId, packRoot, "", new CharacterCard(), "", "", 0, spriteError);
		}
		if (!TryEncodePortraitBytes(gd, normalized, customPortraitPngPath, out byte[] portraitBytes, out string portraitBaseName, out string portraitError))
		{
			return new ExportPackResult(false, normalized.NpcId, packRoot, "", new CharacterCard(), "", "", 0, portraitError);
		}

		if (!string.IsNullOrEmpty(spriteBaseName))
		{
			normalized.CustomSpriteBaseName = spriteBaseName;
		}
		if (!string.IsNullOrEmpty(portraitBaseName))
		{
			normalized.CustomPortraitBaseName = portraitBaseName;
		}

		bool flowerDanceAllowed = spriteHeight >= CustomNpcArtBuilder.FullSpriteHeight;
		bool locked = false;
		try
		{
			_ioLock.Wait();
			locked = true;

			if (!TryEnsureDraftsLoadedLocked(out List<CustomNpcDraft> drafts, out string? loadError, out bool isCorruptJson))
			{
				if (File.Exists(_draftsPath))
				{
					string detail = loadError ?? "unknown error";
					if (isCorruptJson && TryBackupCorruptDraftsFile(out string? backupPath) && !string.IsNullOrEmpty(backupPath))
					{
						string msg = $"已有草稿文件解析失败（已备份至 {backupPath}），为防止覆盖历史原创村民已中止保存：{detail}";
						_log.Warn(msg);
						return new ExportPackResult(false, normalized.NpcId, packRoot, "", new CharacterCard(), "", "", 0, msg);
					}
					string abortMsg = $"读取已有自定义 NPC 草稿失败，为防止覆盖历史原创村民已中止保存：{detail}";
					_log.Warn(abortMsg);
					return new ExportPackResult(false, normalized.NpcId, packRoot, "", new CharacterCard(), "", "", 0, abortMsg);
				}
				drafts = new List<CustomNpcDraft>();
			}

			List<CustomNpcDraft> nextDrafts = new(drafts);
			string? prevCanonicalId = prevId;
			if (isRename)
			{
				bool idCollision = nextDrafts.Any(d =>
					string.Equals(d.NpcId, normalized.NpcId, StringComparison.OrdinalIgnoreCase)
					&& !string.Equals(d.NpcId, prevId, StringComparison.OrdinalIgnoreCase));
				if (idCollision)
				{
					return new ExportPackResult(
						false,
						normalized.NpcId,
						packRoot,
						"",
						new CharacterCard(),
						"",
						"",
						nextDrafts.Count,
						$"内部 ID「{normalized.NpcId}」已被其他原创角色占用，请更换 ID。");
				}
				CustomNpcDraft? matchedPrev = nextDrafts.FirstOrDefault(d =>
					string.Equals(d.NpcId, prevId, StringComparison.OrdinalIgnoreCase));
				if (matchedPrev != null && !string.IsNullOrWhiteSpace(matchedPrev.NpcId))
				{
					prevCanonicalId = matchedPrev.NpcId;
				}
				nextDrafts.RemoveAll(d => string.Equals(d.NpcId, prevId, StringComparison.OrdinalIgnoreCase));
			}

			UpsertDraftLocked(nextDrafts, normalized);

			HashSet<string> noDanceIds = CollectNoDanceNpcIds(packRoot, nextDrafts, normalized.NpcId, spriteHeight);
			ContentPatcherPackOutput packOutput = CustomNpcStudioRules.BuildContentPatcherFiles(normalized, nextDrafts, noDanceIds);

			string assetsDir = Path.Combine(packRoot, "assets");
			Directory.CreateDirectory(packRoot);
			Directory.CreateDirectory(assetsDir);

			string manifestPath = Path.Combine(packRoot, "manifest.json");
			string contentPath = Path.Combine(packRoot, "content.json");
			string blankJsonPath = Path.Combine(assetsDir, "blank.json");
			string spriteOutPath = Path.Combine(packRoot, packOutput.SpriteRelPath.Replace('/', Path.DirectorySeparatorChar));
			string portraitOutPath = Path.Combine(packRoot, packOutput.PortraitRelPath.Replace('/', Path.DirectorySeparatorChar));

			WriteTextAtomic(_draftsPath, JsonSerializer.Serialize(nextDrafts, DraftsJsonOptions));
			WriteTextAtomic(manifestPath, packOutput.ManifestJson);
			WriteTextAtomic(contentPath, packOutput.ContentJson);
			WriteTextAtomic(blankJsonPath, "{}");
			WriteBytesAtomic(spriteOutPath, spriteBytes);
			WriteBytesAtomic(portraitOutPath, portraitBytes);

			if (isRename && !string.IsNullOrEmpty(prevCanonicalId))
			{
				TryDeleteFile(Path.Combine(assetsDir, $"{prevCanonicalId}_sprites.png"));
				TryDeleteFile(Path.Combine(assetsDir, $"{prevCanonicalId}_portrait.png"));
				cardStore?.Save(prevCanonicalId, new CharacterCard());
			}

			_cachedDrafts = nextDrafts;
			cardStore?.Save(normalized.NpcId, packOutput.Card);

			bool wasInWorld = IsNpcPresentInWorld(normalized.NpcId);
			return new ExportPackResult(
				true,
				normalized.NpcId,
				packRoot,
				packOutput.ShareCode,
				packOutput.Card,
				spriteOutPath,
				portraitOutPath,
				nextDrafts.Count,
				"",
				wasInWorld,
				flowerDanceAllowed,
				spriteBytes,
				portraitBytes);
		}
		catch (Exception ex)
		{
			_log.Warn($"导出自定义 NPC 内容包失败（{normalized.NpcId}）：{ex.Message}");
			return new ExportPackResult(false, normalized.NpcId, packRoot, "", new CharacterCard(), "", "", 0, ex.Message);
		}
		finally
		{
			if (locked)
			{
				try { _ioLock.Release(); } catch (ObjectDisposedException) { }
			}
		}
	}

	/// <summary>
	/// 安全删除指定自定义 NPC 草稿、散图与角色卡，并重建 Content Patcher 包（删除最后一位时生成合法空 Changes: []）。
	/// 若该角色在当前存档中已婚或已订婚，强制拦截保护。
	/// </summary>
	public DeletePackResult DeleteDraftAndRegeneratePack(string npcId, CharacterCardStore? cardStore)
	{
		string packRoot = ResolvePackRoot(_modDir);
		if (_disposed)
		{
			return new DeletePackResult(false, npcId ?? "", packRoot, 0, false, "Exporter is disposed.");
		}
		string id = (npcId ?? "").Trim();
		if (id.Length == 0)
		{
			return new DeletePackResult(false, "", packRoot, 0, false, "NPC ID is empty.");
		}
		if (IsMarriedOrEngagedInSave(id))
		{
			return new DeletePackResult(false, id, packRoot, 0, IsNpcPresentInWorld(id), "该角色在当前存档中已婚或已订婚，无法删除。");
		}

		bool locked = false;
		try
		{
			_ioLock.Wait();
			locked = true;

			if (!TryEnsureDraftsLoadedLocked(out List<CustomNpcDraft> drafts, out string? loadError, out _))
			{
				string msg = $"读取自定义 NPC 草稿列表失败，已中止删除：{loadError ?? "unknown error"}";
				_log.Warn(msg);
				return new DeletePackResult(false, id, packRoot, 0, false, msg);
			}

			List<CustomNpcDraft> nextDrafts = new(drafts);
			CustomNpcDraft? matched = nextDrafts.FirstOrDefault(d => string.Equals(d.NpcId, id, StringComparison.OrdinalIgnoreCase));
			int removed = nextDrafts.RemoveAll(d => string.Equals(d.NpcId, id, StringComparison.OrdinalIgnoreCase));
			if (removed == 0)
			{
				return new DeletePackResult(false, id, packRoot, nextDrafts.Count, IsNpcPresentInWorld(id), $"未找到自定义角色：{id}");
			}
			string canonicalId = !string.IsNullOrWhiteSpace(matched?.NpcId) ? matched.NpcId : id;

			HashSet<string> noDanceIds = CollectNoDanceNpcIds(packRoot, nextDrafts);
			ContentPatcherPackOutput packOutput = CustomNpcStudioRules.BuildContentPatcherFiles(nextDrafts, noDanceIds);

			string assetsDir = Path.Combine(packRoot, "assets");
			Directory.CreateDirectory(packRoot);
			Directory.CreateDirectory(assetsDir);

			WriteTextAtomic(_draftsPath, JsonSerializer.Serialize(nextDrafts, DraftsJsonOptions));
			WriteTextAtomic(Path.Combine(packRoot, "manifest.json"), packOutput.ManifestJson);
			WriteTextAtomic(Path.Combine(packRoot, "content.json"), packOutput.ContentJson);
			WriteTextAtomic(Path.Combine(assetsDir, "blank.json"), "{}");

			TryDeleteFile(Path.Combine(assetsDir, $"{canonicalId}_sprites.png"));
			TryDeleteFile(Path.Combine(assetsDir, $"{canonicalId}_portrait.png"));

			_cachedDrafts = nextDrafts;
			cardStore?.Save(canonicalId, new CharacterCard());

			bool wasInWorld = IsNpcPresentInWorld(canonicalId);
			return new DeletePackResult(true, canonicalId, packRoot, nextDrafts.Count, wasInWorld);
		}
		catch (Exception ex)
		{
			_log.Warn($"删除自定义 NPC 失败（{id}）：{ex.Message}");
			return new DeletePackResult(false, id, packRoot, 0, false, ex.Message);
		}
		finally
		{
			if (locked)
			{
				try { _ioLock.Release(); } catch (ObjectDisposedException) { }
			}
		}
	}

	/// <summary>
	/// 将编辑或删除结果免重启热同步到当前运行中的游戏会话：
	/// 登记 CustomNpcLiveOverlay 覆写、失效所有受影响资产缓存（删除时跳过 PNG 贴图防 CP ContentLoadException）、
	/// 刷新世界内与事件中的实时 NPC 外观/数据/对话/日程、更新性格锚点并刷新目录。
	/// </summary>
	public void ApplyLiveHotReload(
		IModHelper helper,
		CustomNpcLiveOverlay overlay,
		string npcId,
		CustomNpcDraft? updatedDraft,
		bool deleted,
		Action? refreshDirectory,
		ExportPackResult? exportResult = null)
	{
		if (helper == null || overlay == null || string.IsNullOrWhiteSpace(npcId))
		{
			return;
		}
		string id = npcId.Trim();
		string packRoot = ResolvePackRoot(_modDir);
		CustomNpcDraft? normalizedDraft = updatedDraft != null ? CustomNpcStudioRules.NormalizeDraft(updatedDraft) : null;

		if (deleted)
		{
			overlay.RegisterDelete(id);
		}
		else if (normalizedDraft != null)
		{
			bool useExportBytes = exportResult != null
				&& string.Equals(exportResult.NpcId, id, StringComparison.OrdinalIgnoreCase);
			byte[]? spriteBytes = useExportBytes && exportResult!.SpritePngBytes is { Length: > 0 }
				? exportResult.SpritePngBytes
				: TryReadBytes(Path.Combine(packRoot, "assets", $"{id}_sprites.png"));
			byte[]? portraitBytes = useExportBytes && exportResult!.PortraitPngBytes is { Length: > 0 }
				? exportResult.PortraitPngBytes
				: TryReadBytes(Path.Combine(packRoot, "assets", $"{id}_portrait.png"));
			bool flowerDanceAllowed;
			if (useExportBytes && exportResult!.SpritePngBytes is { Length: > 0 })
			{
				flowerDanceAllowed = exportResult.FlowerDanceAllowed;
			}
			else
			{
				int spriteH = ReadPngHeightFromBytes(spriteBytes);
				flowerDanceAllowed = spriteH <= 0 || spriteH >= CustomNpcArtBuilder.FullSpriteHeight;
			}
			overlay.RegisterUpdate(normalizedDraft, spriteBytes, portraitBytes, flowerDanceAllowed);
		}

		CustomNpcLiveOverlay.InvalidateNpcAssets(helper, id, deleted);

		NPC? worldNpc = TryFindNpcInWorld(id);
		NPC? eventActor = TryFindEventActor(id);
		if (ReferenceEquals(eventActor, worldNpc))
		{
			eventActor = null;
		}

		if (deleted)
		{
			HideDeletedNpcInstance(worldNpc, id);
			HideDeletedNpcInstance(eventActor, id);
		}
		else if (normalizedDraft != null)
		{
			RefreshLiveNpcInstance(worldNpc, id, normalizedDraft, allowScheduleReload: true);
			RefreshLiveNpcInstance(eventActor, id, normalizedDraft, allowScheduleReload: false);
		}

		TryRefreshPersonalityAnchor(id, normalizedDraft, deleted);
		try
		{
			refreshDirectory?.Invoke();
		}
		catch (Exception ex)
		{
			_log.Debug($"刷新村民目录回调异常：{ex.Message}");
		}
	}

	private void HideDeletedNpcInstance(NPC? npc, string id)
	{
		if (npc == null)
		{
			return;
		}
		try
		{
			npc.IsInvisible = true;
			npc.ignoreScheduleToday = true;
			npc.followSchedule = false;
			npc.ClearSchedule();
			npc.CurrentDialogue?.Clear();
		}
		catch (Exception ex)
		{
			_log.Debug($"隐藏已删除自定义 NPC（{id}）时出现异常：{ex.Message}");
		}
	}

	private void RefreshLiveNpcInstance(NPC? npc, string id, CustomNpcDraft normalizedDraft, bool allowScheduleReload)
	{
		if (npc == null)
		{
			return;
		}
		try
		{
			npc.reloadData();
		}
		catch (Exception ex)
		{
			_log.Debug($"reloadData({id}) 异常：{ex.Message}");
		}

		try
		{
			if (npc.Sprite != null)
			{
				npc.Sprite.loadedTexture = null;
				_ = npc.Sprite.Texture;
			}
			npc.Portrait = null;
			string shownName = string.IsNullOrWhiteSpace(normalizedDraft.DisplayName)
				? normalizedDraft.NpcId
				: normalizedDraft.DisplayName.Trim();
			npc.displayName = shownName;
			npc.Dialogue?.Clear();
			npc.CurrentDialogue?.Clear();
			npc.resetSeasonalDialogue();
			npc.InvalidateMasterSchedule();
			if (allowScheduleReload
				&& Game1.IsMasterGame
				&& !Game1.eventUp
				&& Game1.CurrentEvent == null
				&& !Game1.isFestival()
				&& !npc.IsInvisible
				&& !npc.ignoreScheduleToday
				&& !npc.isSleeping.Value
				&& !NpcBusy.Is(id)
				&& !CrewMark.IsControlled(npc))
			{
				npc.TryLoadSchedule();
			}
		}
		catch (Exception ex)
		{
			_log.Debug($"热刷新自定义 NPC（{id}）贴图/对话/日程异常：{ex.Message}");
		}
	}

	private static void TryRefreshPersonalityAnchor(string npcId, CustomNpcDraft? updatedDraft, bool deleted)
	{
		try
		{
			Type t = typeof(PersonalityAnchors);
			if (deleted)
			{
				MethodInfo? unreg = t.GetMethod("UnregisterCustom", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null);
				unreg?.Invoke(null, new object[] { npcId });
				return;
			}
			if (updatedDraft == null)
			{
				return;
			}
			bool isChild = string.Equals(updatedDraft.Appearance?.Age, "Child", StringComparison.OrdinalIgnoreCase);
			MethodInfo? derive = t.GetMethod(
				"DeriveForCustomNpc",
				BindingFlags.Public | BindingFlags.Static,
				null,
				new[] { typeof(string), typeof(IReadOnlyList<string>), typeof(string), typeof(bool), typeof(bool) },
				null);
			if (derive != null)
			{
				derive.Invoke(null, new object[] { npcId, updatedDraft.Traits, updatedDraft.Occupation, isChild, updatedDraft.CanRomance });
				return;
			}
			MethodInfo? reg = t.GetMethod(
				"RegisterCustom",
				BindingFlags.Public | BindingFlags.Static,
				null,
				new[] { typeof(string), typeof(IReadOnlyList<string>), typeof(string), typeof(bool), typeof(bool) },
				null);
			reg?.Invoke(null, new object[] { npcId, updatedDraft.Traits, updatedDraft.Occupation, isChild, updatedDraft.CanRomance });
		}
		catch
		{
			// 动态性格锚点刷新接口可选，失败不阻断热更新
		}
	}

	private static bool IsNpcPresentInWorld(string npcId) => TryFindNpcInWorld(npcId) != null;

	private static NPC? TryFindNpcInWorld(string npcId)
	{
		try
		{
			NPC? found = Game1.getCharacterFromName(npcId, mustBeVillager: false);
			if (found != null)
			{
				return found;
			}
			if (Game1.locations != null)
			{
				foreach (GameLocation loc in Game1.locations)
				{
					if (loc?.characters == null)
					{
						continue;
					}
					foreach (NPC npc in loc.characters)
					{
						if (npc != null && string.Equals(npc.Name, npcId, StringComparison.OrdinalIgnoreCase))
						{
							return npc;
						}
					}
				}
			}
			return null;
		}
		catch
		{
			return null;
		}
	}

	private static NPC? TryFindEventActor(string npcId)
	{
		try
		{
			Event? ev = Game1.CurrentEvent;
			if (ev == null)
			{
				return null;
			}
			NPC? actor = ev.getActorByName(npcId);
			if (actor != null)
			{
				return actor;
			}
			if (ev.actors != null)
			{
				foreach (NPC candidate in ev.actors)
				{
					if (candidate != null && string.Equals(candidate.Name, npcId, StringComparison.OrdinalIgnoreCase))
					{
						return candidate;
					}
				}
			}
			return null;
		}
		catch
		{
			return null;
		}
	}

	private static HashSet<string> CollectNoDanceNpcIds(
		string packRoot,
		IReadOnlyList<CustomNpcDraft> drafts,
		string? activeNpcId = null,
		int activeSpriteHeight = 0)
	{
		HashSet<string> noDance = new(StringComparer.OrdinalIgnoreCase);
		foreach (CustomNpcDraft d in drafts)
		{
			if (!string.IsNullOrEmpty(activeNpcId)
				&& string.Equals(d.NpcId, activeNpcId, StringComparison.OrdinalIgnoreCase)
				&& activeSpriteHeight > 0)
			{
				if (activeSpriteHeight < CustomNpcArtBuilder.FullSpriteHeight)
				{
					noDance.Add(d.NpcId);
				}
				continue;
			}

			string spritePath = Path.Combine(packRoot, "assets", $"{d.NpcId}_sprites.png");
			int h = ReadPngHeightFromFile(spritePath);
			if (h > 0 && h < CustomNpcArtBuilder.FullSpriteHeight)
			{
				noDance.Add(d.NpcId);
			}
		}
		return noDance;
	}

	private static int ReadPngHeightFromFile(string path)
	{
		try
		{
			if (!File.Exists(path))
			{
				return -1;
			}
			byte[] header = new byte[24];
			using FileStream fs = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
			int read = fs.Read(header, 0, header.Length);
			return read < 24 ? -1 : ReadPngHeightFromBytes(header);
		}
		catch
		{
			return -1;
		}
	}

	private static int ReadPngHeightFromBytes(byte[]? data)
	{
		if (data == null || data.Length < 24 || !CustomNpcStudioRules.ValidatePngHeader(data))
		{
			return -1;
		}
		if (data[12] != (byte)'I' || data[13] != (byte)'H' || data[14] != (byte)'D' || data[15] != (byte)'R')
		{
			return -1;
		}
		uint h = ((uint)data[20] << 24) | ((uint)data[21] << 16) | ((uint)data[22] << 8) | data[23];
		return h > int.MaxValue ? -1 : (int)h;
	}

	private static byte[]? TryReadBytes(string path)
	{
		try
		{
			return File.Exists(path) ? File.ReadAllBytes(path) : null;
		}
		catch
		{
			return null;
		}
	}

	private static void TryDeleteFile(string path)
	{
		try
		{
			if (File.Exists(path))
			{
				File.Delete(path);
			}
		}
		catch
		{
			// 忽略旧文件清理异常
		}
	}

	public void Dispose()
	{
		_disposed = true;
		if (_ownsArtBuilder)
		{
			_artBuilder.Dispose();
		}
		_ioLock.Dispose();
	}

	private bool TryEncodeSpriteBytes(
		GraphicsDevice gd,
		CustomNpcDraft draft,
		string? explicitPath,
		out byte[] bytes,
		out int spriteHeight,
		out string baseName,
		out string error)
	{
		bytes = Array.Empty<byte>();
		spriteHeight = 0;
		baseName = "";
		error = "";

		string? path = !string.IsNullOrWhiteSpace(explicitPath)
			? explicitPath.Trim()
			: (!string.IsNullOrWhiteSpace(draft.Appearance.CustomSpritePngPath) ? draft.Appearance.CustomSpritePngPath.Trim() : null);

		if (path != null)
		{
			if (CustomNpcArtBuilder.TryLoadCustomPng(gd, path, CustomNpcArtBuilder.SpriteWidth, CustomNpcArtBuilder.SpriteHeight, out Texture2D? customTex, out string? loadErr))
			{
				try
				{
					bytes = EncodeTexturePng(customTex!);
					spriteHeight = customTex!.Height;
					baseName = Path.GetFileName(path);
					draft.Appearance.CustomSpritePngPath = path;
					return true;
				}
				finally
				{
					if (customTex != null && !customTex.IsDisposed)
					{
						customTex.Dispose();
					}
				}
			}

			if (!string.IsNullOrWhiteSpace(explicitPath))
			{
				error = loadErr ?? "Invalid custom sprite PNG.";
				return false;
			}
			_log.Warn($"自定义行走图加载失败，回退程序化生成：{loadErr}");
		}

		using Texture2D generated = _artBuilder.BuildSpriteSheet(gd, draft.Appearance);
		bytes = EncodeTexturePng(generated);
		spriteHeight = generated.Height;
		return true;
	}

	private bool TryEncodePortraitBytes(
		GraphicsDevice gd,
		CustomNpcDraft draft,
		string? explicitPath,
		out byte[] bytes,
		out string baseName,
		out string error)
	{
		bytes = Array.Empty<byte>();
		baseName = "";
		error = "";

		string? path = !string.IsNullOrWhiteSpace(explicitPath)
			? explicitPath.Trim()
			: (!string.IsNullOrWhiteSpace(draft.Appearance.CustomPortraitPngPath) ? draft.Appearance.CustomPortraitPngPath.Trim() : null);

		if (path != null)
		{
			if (CustomNpcArtBuilder.TryLoadCustomPng(gd, path, CustomNpcArtBuilder.PortraitWidth, CustomNpcArtBuilder.PortraitHeight, out Texture2D? customTex, out string? loadErr))
			{
				try
				{
					bytes = EncodeTexturePng(customTex!);
					baseName = Path.GetFileName(path);
					draft.Appearance.CustomPortraitPngPath = path;
					return true;
				}
				finally
				{
					if (customTex != null && !customTex.IsDisposed)
					{
						customTex.Dispose();
					}
				}
			}

			if (!string.IsNullOrWhiteSpace(explicitPath))
			{
				error = loadErr ?? "Invalid custom portrait PNG.";
				return false;
			}
			_log.Warn($"自定义肖像图加载失败，回退程序化生成：{loadErr}");
		}

		using Texture2D generated = _artBuilder.BuildPortraitSheet(gd, draft.Appearance);
		bytes = EncodeTexturePng(generated);
		return true;
	}

	private static byte[] EncodeTexturePng(Texture2D tex)
	{
		using MemoryStream ms = new(16384);
		tex.SaveAsPng(ms, tex.Width, tex.Height);
		return ms.ToArray();
	}

	private bool TryEnsureDraftsLoadedLocked(out List<CustomNpcDraft> drafts, out string? error, out bool isCorruptJson)
	{
		error = null;
		isCorruptJson = false;
		if (_cachedDrafts != null)
		{
			drafts = _cachedDrafts;
			return true;
		}
		List<CustomNpcDraft> loaded = new();
		if (File.Exists(_draftsPath))
		{
			try
			{
				string json = File.ReadAllText(_draftsPath, Utf8NoBom);
				if (string.IsNullOrWhiteSpace(json))
				{
					throw new JsonException("drafts.json is empty.");
				}
				List<CustomNpcDraft>? parsed = JsonSerializer.Deserialize<List<CustomNpcDraft>>(json, DraftsJsonOptions);
				if (parsed == null)
				{
					throw new JsonException("drafts.json deserialized to null.");
				}
				foreach (CustomNpcDraft raw in parsed)
				{
					if (raw != null)
					{
						UpsertDraftLocked(loaded, CustomNpcStudioRules.NormalizeDraft(raw));
					}
				}
			}
			catch (JsonException ex)
			{
				// 绝不把空列表写入 _cachedDrafts，防止后续保存静默覆盖并清空已有原创村民
				_log.Warn($"解析自定义 NPC 草稿列表失败（保留未缓存状态以防清空历史数据）：{ex.Message}");
				drafts = new List<CustomNpcDraft>();
				error = ex.Message;
				isCorruptJson = true;
				return false;
			}
			catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
			{
				// 绝不把空列表写入 _cachedDrafts，待临时文件锁解除后重新读取
				_log.Warn($"读取自定义 NPC 草稿列表失败（保留未缓存状态以防清空历史数据）：{ex.Message}");
				drafts = new List<CustomNpcDraft>();
				error = ex.Message;
				return false;
			}
		}
		_cachedDrafts = loaded;
		drafts = _cachedDrafts;
		return true;
	}

	private bool TryBackupCorruptDraftsFile(out string? backupPath)
	{
		backupPath = null;
		try
		{
			if (!File.Exists(_draftsPath))
			{
				return false;
			}
			string candidate = _draftsPath + ".bak";
			if (File.Exists(candidate))
			{
				candidate = $"{_draftsPath}.{DateTime.Now:yyyyMMdd_HHmmss}.bak";
				if (File.Exists(candidate))
				{
					candidate = $"{_draftsPath}.{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}.bak";
				}
			}
			File.Copy(_draftsPath, candidate, overwrite: false);
			backupPath = candidate;
			return true;
		}
		catch (Exception ex)
		{
			_log.Warn($"备份损坏的自定义 NPC 草稿文件失败：{ex.Message}");
			return false;
		}
	}

	private static void UpsertDraftLocked(List<CustomNpcDraft> list, CustomNpcDraft draft)
	{
		int idx = list.FindIndex(d => string.Equals(d.NpcId, draft.NpcId, StringComparison.OrdinalIgnoreCase));
		if (idx >= 0)
		{
			list[idx] = draft;
		}
		else
		{
			list.Add(draft);
		}
	}

	private static CustomNpcDraft CloneDraft(CustomNpcDraft d) => CustomNpcStudioRules.NormalizeDraft(d);

	private static int CountNpcsInContentJson(string contentPath)
	{
		try
		{
			string json = File.ReadAllText(contentPath, Utf8NoBom);
			using JsonDocument doc = JsonDocument.Parse(json);
			if (!doc.RootElement.TryGetProperty("Changes", out JsonElement changes) || changes.ValueKind != JsonValueKind.Array)
			{
				return -1;
			}
			foreach (JsonElement patch in changes.EnumerateArray())
			{
				if (patch.TryGetProperty("Target", out JsonElement target)
					&& string.Equals(target.GetString(), "Data/Characters", StringComparison.OrdinalIgnoreCase)
					&& patch.TryGetProperty("Entries", out JsonElement entries)
					&& entries.ValueKind == JsonValueKind.Object)
				{
					int count = 0;
					foreach (JsonProperty _ in entries.EnumerateObject())
					{
						count++;
					}
					return count;
				}
			}
			return 0;
		}
		catch
		{
			return -1;
		}
	}

	private static void WriteTextAtomic(string targetPath, string content)
		=> WriteBytesAtomic(targetPath, Utf8NoBom.GetBytes(content));

	private static void WriteBytesAtomic(string targetPath, byte[] bytes)
	{
		string? dir = Path.GetDirectoryName(targetPath);
		if (!string.IsNullOrEmpty(dir))
		{
			Directory.CreateDirectory(dir);
		}
		string? tmpPath = targetPath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
		try
		{
			File.WriteAllBytes(tmpPath, bytes);
			File.Move(tmpPath, targetPath, overwrite: true);
			tmpPath = null;
		}
		finally
		{
			if (tmpPath != null)
			{
				try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
			}
		}
	}
}
