using System;
using System.Collections.Generic;
using AISV.Core.Looks;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;
using StardewValley.GameData.Characters;

namespace AISV.Game.Looks;

public sealed partial class NpcLooks
{
	private const int FullOutfitW = WalkCols * WalkCellW; // 64
	private const int FullOutfitH = WalkRows * WalkCellH; // 128
	private const int FullOutfitPixels = FullOutfitW * FullOutfitH; // 8192
	private const int MaxBakesPerTick = 3;

	private readonly Dictionary<string, NpcFullOutfitVisualSpec> _dailyOutfits = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, NpcFullOutfitVisualSpec> _masqueradeOutfits = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, Color[]> _bakedOutfitSheets = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, NpcFullOutfitVisualSpec> _bakedSpecKeys = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, NpcFullOutfitVisualSpec> _failedSpecKeys = new(StringComparer.OrdinalIgnoreCase);
	private readonly Dictionary<string, Color[]> _cleanBaseSheets = new(StringComparer.OrdinalIgnoreCase);
	private readonly HashSet<string> _nonStandardWidthLogged = new(StringComparer.OrdinalIgnoreCase);
	private readonly Queue<string> _pendingBakeQueue = new();
	private readonly HashSet<string> _pendingBakeSet = new(StringComparer.OrdinalIgnoreCase);

	/// <summary>该 NPC 是否支持步行全身换装（严格排除轮椅 George、儿童与非人角色）。</summary>
	public static bool SupportsFullBodyOutfit(string? npcName) => NpcOutfitCatalog.SupportsFullBodyOutfit(npcName);

	/// <summary>离线烘焙回调：在 Update 节流路径中传入干净原版 64×128 基础行走图，于 GPU 离屏烘焙出保头全身换装 64×128 像素数组（严禁在 OnAssetRequested 或 Rendered* 中调用）。</summary>
	public Func<GraphicsDevice, NpcFullOutfitVisualSpec, Color[], Color[]?>? BakeFullOutfitSheet { get; set; }

	/// <summary>待离线烘焙的 NPC 队列长度。</summary>
	public int PendingOutfitBakeCount => _pendingBakeQueue.Count;

	/// <summary>批量设置日常全身换装规格（差异比对，未变更的 NPC 不重复烘焙；受换装舞会层覆盖）。</summary>
	public void SetDailyOutfits(IReadOnlyDictionary<string, NpcFullOutfitVisualSpec>? specs)
	{
		if (_disposed)
		{
			return;
		}
		ReconcileOutfitLayer(_dailyOutfits, specs);
	}

	/// <summary>清空全部日常全身换装（仍在舞会层中的 NPC 保持舞会礼服，其余立即还原）。</summary>
	public void ClearDailyOutfits()
	{
		if (_disposed)
		{
			return;
		}
		ReconcileOutfitLayer(_dailyOutfits, null);
	}

	/// <summary>批量设置换装舞会全身礼服规格（优先级高于日常全身换装层）。</summary>
	public void SetMasqueradeOutfits(IReadOnlyDictionary<string, NpcFullOutfitVisualSpec>? specs)
	{
		if (_disposed)
		{
			return;
		}
		ReconcileOutfitLayer(_masqueradeOutfits, specs);
	}

	/// <summary>清空全部换装舞会礼服（仍有日常全身装的 NPC 自动回队重烘日常装，无日常装的立即还原原版）。</summary>
	public void ClearMasqueradeOutfits()
	{
		if (_disposed)
		{
			return;
		}
		ReconcileOutfitLayer(_masqueradeOutfits, null);
	}

	/// <summary>查询某 NPC 当前是否已缓存烘焙好的全身换装 64×128 像素表。</summary>
	public bool HasBakedFullOutfit(string? npcName)
		=> !_disposed
			&& !string.IsNullOrWhiteSpace(npcName)
			&& _bakedOutfitSheets.ContainsKey(npcName.Trim());

	/// <summary>返回缓存的干净 64×128 非冬季基础行走图副本（供看衣猜人保头换装预览避免读到已被修改的贴图）。</summary>
	public bool TryGetUnmodifiedBaseSheet(string? npcName, out Color[] pixels64x128)
	{
		pixels64x128 = Array.Empty<Color>();
		if (_disposed || string.IsNullOrWhiteSpace(npcName))
		{
			return false;
		}
		if (_cleanBaseSheets.TryGetValue(npcName.Trim(), out Color[]? cached)
			&& cached is { Length: FullOutfitPixels })
		{
			pixels64x128 = (Color[])cached.Clone();
			return true;
		}
		return false;
	}

	private void ReconcileOutfitLayer(
		Dictionary<string, NpcFullOutfitVisualSpec> targetLayer,
		IReadOnlyDictionary<string, NpcFullOutfitVisualSpec>? incoming)
	{
		HashSet<string> candidates = new(targetLayer.Keys, StringComparer.OrdinalIgnoreCase);
		Dictionary<string, NpcFullOutfitVisualSpec> next = new(StringComparer.OrdinalIgnoreCase);

		if (incoming != null && incoming.Count > 0)
		{
			foreach (KeyValuePair<string, NpcFullOutfitVisualSpec> kv in incoming)
			{
				NpcFullOutfitVisualSpec? normalized = NormalizeSpec(kv.Key, kv.Value);
				if (normalized != null)
				{
					next[normalized.NpcName] = normalized;
					candidates.Add(normalized.NpcName);
				}
			}
		}

		if (candidates.Count == 0)
		{
			return;
		}

		targetLayer.Clear();
		foreach (KeyValuePair<string, NpcFullOutfitVisualSpec> kv in next)
		{
			targetLayer[kv.Key] = kv.Value;
		}

		HashSet<string>? immediateRefresh = null;
		bool needPrunePending = false;

		foreach (string npc in candidates)
		{
			NpcFullOutfitVisualSpec? effective = ResolveEffectiveSpec(npc);
			if (effective == null)
			{
				_bakedSpecKeys.Remove(npc);
				_failedSpecKeys.Remove(npc);
				if (_bakedOutfitSheets.Remove(npc))
				{
					RemoveCleanFrontFrameIfUnused(npc);
					immediateRefresh ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
					immediateRefresh.Add(npc);
				}
				if (_pendingBakeSet.Contains(npc))
				{
					needPrunePending = true;
				}
				continue;
			}

			if (_bakedOutfitSheets.ContainsKey(npc)
				&& _bakedSpecKeys.TryGetValue(npc, out NpcFullOutfitVisualSpec? bakedSpec)
				&& bakedSpec == effective)
			{
				_failedSpecKeys.Remove(npc);
				if (_pendingBakeSet.Contains(npc))
				{
					needPrunePending = true;
				}
				continue;
			}

			if (_failedSpecKeys.TryGetValue(npc, out NpcFullOutfitVisualSpec? failedSpec)
				&& failedSpec == effective)
			{
				if (_pendingBakeSet.Contains(npc))
				{
					needPrunePending = true;
				}
				continue;
			}

			_failedSpecKeys.Remove(npc);
			if (_pendingBakeSet.Add(npc))
			{
				_pendingBakeQueue.Enqueue(npc);
			}
		}

		if (needPrunePending)
		{
			PrunePendingBakeQueue();
		}

		if (immediateRefresh is { Count: > 0 })
		{
			RefreshMany(immediateRefresh, includePortraits: false);
		}
	}

	private void PrunePendingBakeQueue()
	{
		int count = _pendingBakeQueue.Count;
		for (int i = 0; i < count; i++)
		{
			string npc = _pendingBakeQueue.Dequeue();
			NpcFullOutfitVisualSpec? effective = ResolveEffectiveSpec(npc);
			bool stillNeedsBake = effective != null
				&& !(_bakedOutfitSheets.ContainsKey(npc)
					&& _bakedSpecKeys.TryGetValue(npc, out NpcFullOutfitVisualSpec? bakedSpec)
					&& bakedSpec == effective)
				&& !(_failedSpecKeys.TryGetValue(npc, out NpcFullOutfitVisualSpec? failedSpec)
					&& failedSpec == effective);
			if (stillNeedsBake)
			{
				_pendingBakeQueue.Enqueue(npc);
			}
			else
			{
				_pendingBakeSet.Remove(npc);
			}
		}
	}

	private void ProcessPendingOutfitBakes()
	{
		if (_disposed
			|| _pendingBakeQueue.Count == 0
			|| BakeFullOutfitSheet == null
			|| !Context.IsWorldReady)
		{
			return;
		}

		GraphicsDevice? gd = Game1.graphics?.GraphicsDevice;
		if (gd == null
			|| gd.IsDisposed
			|| Game1.player == null
			|| Game1.content == null
			|| FarmerRenderer.hairStylesTexture == null)
		{
			return;
		}

		HashSet<string>? refreshed = null;
		int bakedThisTick = 0;

		while (bakedThisTick < MaxBakesPerTick && _pendingBakeQueue.Count > 0)
		{
			string npc = _pendingBakeQueue.Dequeue();
			_pendingBakeSet.Remove(npc);

			NpcFullOutfitVisualSpec? effective = ResolveEffectiveSpec(npc);
			if (effective == null)
			{
				_bakedSpecKeys.Remove(npc);
				_failedSpecKeys.Remove(npc);
				if (_bakedOutfitSheets.Remove(npc))
				{
					RemoveCleanFrontFrameIfUnused(npc);
					refreshed ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
					refreshed.Add(npc);
				}
				continue;
			}

			if (_bakedOutfitSheets.ContainsKey(npc)
				&& _bakedSpecKeys.TryGetValue(npc, out NpcFullOutfitVisualSpec? existingSpec)
				&& existingSpec == effective)
			{
				_failedSpecKeys.Remove(npc);
				continue;
			}

			if (_failedSpecKeys.TryGetValue(npc, out NpcFullOutfitVisualSpec? failedSpec)
				&& failedSpec == effective)
			{
				continue;
			}

			bakedThisTick++;
			try
			{
				if (!TryEnsureCleanBaseSheet(npc, out Color[] cleanBase))
				{
					_failedSpecKeys[npc] = effective;
					_bakedSpecKeys.Remove(npc);
					if (_bakedOutfitSheets.Remove(npc))
					{
						RemoveCleanFrontFrameIfUnused(npc);
						refreshed ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
						refreshed.Add(npc);
					}
					continue;
				}
				Color[]? pixels = BakeFullOutfitSheet.Invoke(gd, effective, cleanBase);
				if (pixels is { Length: FullOutfitPixels })
				{
					_bakedOutfitSheets[npc] = pixels;
					_bakedSpecKeys[npc] = effective;
					_failedSpecKeys.Remove(npc);
					refreshed ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
					refreshed.Add(npc);
				}
				else
				{
					_failedSpecKeys[npc] = effective;
					_bakedSpecKeys.Remove(npc);
					if (_bakedOutfitSheets.Remove(npc))
					{
						RemoveCleanFrontFrameIfUnused(npc);
						refreshed ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
						refreshed.Add(npc);
					}
				}
			}
			catch (Exception ex)
			{
				_log.Warn($"离线烘焙 {npc} 全身换装贴图失败：{ex.Message}");
				_failedSpecKeys[npc] = effective;
				_bakedSpecKeys.Remove(npc);
				if (_bakedOutfitSheets.Remove(npc))
				{
					RemoveCleanFrontFrameIfUnused(npc);
					refreshed ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
					refreshed.Add(npc);
				}
			}
		}

		if (refreshed is { Count: > 0 })
		{
			RefreshMany(refreshed, includePortraits: false);
		}
	}

	private void CaptureCleanBaseSheetIfEligible(Texture2D? sheet, string npc)
	{
		if (_disposed
			|| string.IsNullOrWhiteSpace(npc)
			|| sheet == null
			|| sheet.IsDisposed
			|| sheet.Format != SurfaceFormat.Color
			|| sheet.Width != FullOutfitW
			|| sheet.Height < FullOutfitH)
		{
			return;
		}
		try
		{
			Color[] basePixels = new Color[FullOutfitPixels];
			sheet.GetData(0, new Rectangle(0, 0, FullOutfitW, FullOutfitH), basePixels, 0, FullOutfitPixels);
			_cleanBaseSheets[npc] = basePixels;
			_cleanFrontFrames[CleanFrameKey(npc, false)] = ExtractFrontFrame(basePixels);
		}
		catch (Exception ex)
		{
			_log.Debug($"缓存 {npc} 干净基础行走图失败：{ex.Message}");
		}
	}

	private bool TryEnsureCleanBaseSheet(string npc, out Color[] cleanBase)
	{
		cleanBase = Array.Empty<Color>();
		if (_cleanBaseSheets.TryGetValue(npc, out Color[]? cached)
			&& cached is { Length: FullOutfitPixels })
		{
			cleanBase = cached;
			return true;
		}
		if (Game1.content == null)
		{
			return false;
		}

		Texture2D? tex = null;
		string? loadedAssetNpc = null;
		try
		{
			string primaryAsset = $"Characters/{npc}";
			if (Game1.content.DoesAssetExist<Texture2D>(primaryAsset))
			{
				tex = Game1.content.Load<Texture2D>(primaryAsset);
				loadedAssetNpc = npc;
			}
			else if (Game1.characterData != null
				&& Game1.characterData.TryGetValue(npc, out CharacterData? data)
				&& !string.IsNullOrWhiteSpace(data?.TextureName))
			{
				string key = data.TextureName.Trim().Replace('\\', '/');
				if (key.StartsWith("Characters/", StringComparison.OrdinalIgnoreCase))
				{
					key = key["Characters/".Length..];
				}
				if (key.Length > 0)
				{
					string fallbackAsset = $"Characters/{key}";
					if (Game1.content.DoesAssetExist<Texture2D>(fallbackAsset))
					{
						tex = Game1.content.Load<Texture2D>(fallbackAsset);
						loadedAssetNpc = key;
					}
				}
			}
		}
		catch (Exception ex)
		{
			_log.Debug($"读取 {npc} 基础行走图失败：{ex.Message}");
			return false;
		}

		// 若加载触发了本类 OnAssetRequested，e.Edit 开头已于叠帽/烟灰/舞裙/换装前捕获未修改像素。
		if (_cleanBaseSheets.TryGetValue(npc, out cached)
			&& cached is { Length: FullOutfitPixels })
		{
			cleanBase = cached;
			return true;
		}
		if (!string.IsNullOrEmpty(loadedAssetNpc)
			&& !loadedAssetNpc.Equals(npc, StringComparison.OrdinalIgnoreCase)
			&& _cleanBaseSheets.TryGetValue(loadedAssetNpc, out cached)
			&& cached is { Length: FullOutfitPixels })
		{
			_cleanBaseSheets[npc] = cached;
			_cleanFrontFrames[CleanFrameKey(npc, false)] = ExtractFrontFrame(cached);
			cleanBase = cached;
			return true;
		}

		if (tex == null || tex.IsDisposed || tex.Format != SurfaceFormat.Color)
		{
			return false;
		}
		if (tex.Width != FullOutfitW || tex.Height < FullOutfitH)
		{
			if (tex.Width != FullOutfitW && _nonStandardWidthLogged.Add(npc))
			{
				_log.Debug($"跳过非标准宽度基础行走图（可能是高清材质包）：{npc}（{tex.Width}x{tex.Height}，预期宽度 {FullOutfitW}）。");
			}
			return false;
		}

		try
		{
			Color[] buf = new Color[FullOutfitPixels];
			tex.GetData(0, new Rectangle(0, 0, FullOutfitW, FullOutfitH), buf, 0, FullOutfitPixels);
			_cleanBaseSheets[npc] = buf;
			_cleanFrontFrames[CleanFrameKey(npc, false)] = ExtractFrontFrame(buf);
			cleanBase = buf;
			return true;
		}
		catch (Exception ex)
		{
			_log.Debug($"采样 {npc} 干净基础行走图失败：{ex.Message}");
			return false;
		}
	}

	private static Color[] ExtractFrontFrame(Color[] sheet64x128)
	{
		Color[] front = new Color[WalkCellW * WalkCellH];
		for (int y = 0; y < WalkCellH; y++)
		{
			Array.Copy(sheet64x128, y * FullOutfitW, front, y * WalkCellW, WalkCellW);
		}
		return front;
	}

	private void ApplyFullOutfitSheet(IAssetDataForImage image, string npc, Color[] fullSheet, bool isWinter)
	{
		Texture2D? sheet = image.Data;
		if (sheet == null
			|| sheet.IsDisposed
			|| sheet.Format != SurfaceFormat.Color
			|| fullSheet.Length != FullOutfitPixels)
		{
			return;
		}
		if (sheet.Width != FullOutfitW || sheet.Height < FullOutfitH)
		{
			if (sheet.Width != FullOutfitW && _nonStandardWidthLogged.Add(npc))
			{
				_log.Debug($"跳过非标准宽度行走图（可能是高清材质包）：{npc}（{sheet.Width}x{sheet.Height}，预期宽度 {FullOutfitW}）。");
			}
			return;
		}

		try
		{
			// 非冬季行走图已在 OnAssetRequested 开头捕获干净 64×128 与正面帧；冬季变体在此写入前补充缓存干净 16×32 正面帧。
			if (isWinter || !_cleanFrontFrames.ContainsKey(CleanFrameKey(npc, false)))
			{
				Color[] cleanFront = new Color[WalkCellW * WalkCellH];
				sheet.GetData(0, new Rectangle(0, 0, WalkCellW, WalkCellH), cleanFront, 0, WalkCellW * WalkCellH);
				_cleanFrontFrames[CleanFrameKey(npc, isWinter)] = cleanFront;
			}

			// 纯 CPU SetData 仅替换前 4 行（64×128）常规行走区，保留第 4 行起（y >= 128）的特殊动作帧原封不动。
			sheet.SetData(0, new Rectangle(0, 0, FullOutfitW, FullOutfitH), fullSheet, 0, FullOutfitPixels);
		}
		catch (Exception ex)
		{
			_log.Warn($"写入全身换装行走图到 {npc} 失败：{ex.Message}");
		}
	}

	private void CollectOutfitAffectedNpcs(HashSet<string> names)
	{
		names.UnionWith(_dailyOutfits.Keys);
		names.UnionWith(_masqueradeOutfits.Keys);
		names.UnionWith(_bakedOutfitSheets.Keys);
	}

	private void ClearOutfitStateOnly()
	{
		_dailyOutfits.Clear();
		_masqueradeOutfits.Clear();
		_bakedOutfitSheets.Clear();
		_bakedSpecKeys.Clear();
		_failedSpecKeys.Clear();
		_cleanBaseSheets.Clear();
		_nonStandardWidthLogged.Clear();
		_pendingBakeQueue.Clear();
		_pendingBakeSet.Clear();
	}

	private void RemoveCleanFrontFrameIfUnused(string npc)
	{
		if (!_dailyHats.ContainsKey(npc))
		{
			_cleanFrontFrames.Remove(CleanFrameKey(npc, false));
			_cleanFrontFrames.Remove(CleanFrameKey(npc, true));
		}
	}

	private NpcFullOutfitVisualSpec? ResolveEffectiveSpec(string npc)
	{
		if (_masqueradeOutfits.TryGetValue(npc, out NpcFullOutfitVisualSpec? masq))
		{
			return masq;
		}
		return _dailyOutfits.TryGetValue(npc, out NpcFullOutfitVisualSpec? daily) ? daily : null;
	}

	private static NpcFullOutfitVisualSpec? NormalizeSpec(string? npcKey, NpcFullOutfitVisualSpec? raw)
	{
		if (raw == null)
		{
			return null;
		}
		string name = !string.IsNullOrWhiteSpace(raw.NpcName)
			? raw.NpcName.Trim()
			: (npcKey ?? "").Trim();
		if (name.Length == 0 || !SupportsFullBodyOutfit(name))
		{
			return null;
		}
		string? shirtId = string.IsNullOrWhiteSpace(raw.ShirtId) ? null : raw.ShirtId.Trim();
		string? pantsId = string.IsNullOrWhiteSpace(raw.PantsId) ? null : raw.PantsId.Trim();
		if (shirtId == null && pantsId == null)
		{
			return null;
		}
		string? shirtHex = string.IsNullOrWhiteSpace(raw.ShirtColorHex) ? null : raw.ShirtColorHex.Trim().ToUpperInvariant();
		string? pantsHex = string.IsNullOrWhiteSpace(raw.PantsColorHex) ? null : raw.PantsColorHex.Trim().ToUpperInvariant();
		string? hatId = string.IsNullOrWhiteSpace(raw.HatId) ? null : raw.HatId.Trim();
		string canonicalName = NpcOutfitCatalog.TryGetIdentity(name, out NpcVanillaIdentity id) ? id.NpcName : name;
		return new NpcFullOutfitVisualSpec(canonicalName, shirtId, shirtHex, pantsId, pantsHex, hatId);
	}
}
