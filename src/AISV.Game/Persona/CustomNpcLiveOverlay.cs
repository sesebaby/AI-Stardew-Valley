using System;
using System.Collections.Generic;
using System.IO;
using AISV.Core.Diagnostics;
using AISV.Core.Persona;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.GameData.Characters;

namespace AISV.Game.Persona;

/// <summary>
/// 自定义 NPC 免重启热更新资产覆盖层（AssetEditPriority.Late）：
/// 仅对本局内修改/删除的 <c>_dirtyNpcIds</c> 生效；贴图采用同尺寸 <c>PatchImage(Replace)</c> 或异尺寸全新未托管 <c>Texture2D</c>
/// （绝不释放交给 ContentManager 的纹理），优先级严格低于 <c>NpcLooks</c>（Late + 100）以保证烟灰/花舞换装正常叠加。
/// </summary>
public sealed class CustomNpcLiveOverlay
{
	private sealed class LiveEntry
	{
		public CustomNpcDraft? Draft;
		public bool Deleted;
		public bool FlowerDanceAllowed;
		public byte[]? SpritePngBytes;
		public byte[]? PortraitPngBytes;
	}

	private readonly ILog _log;
	private readonly object _sync = new();
	private readonly Dictionary<string, LiveEntry> _dirtyNpcIds = new(StringComparer.OrdinalIgnoreCase);

	public CustomNpcLiveOverlay(ILog? log = null)
	{
		_log = log ?? NullLog.Instance;
	}

	public bool HasDirtyNpcs
	{
		get
		{
			lock (_sync)
			{
				return _dirtyNpcIds.Count > 0;
			}
		}
	}

	public bool IsDirty(string? npcId)
	{
		if (string.IsNullOrWhiteSpace(npcId))
		{
			return false;
		}
		lock (_sync)
		{
			return _dirtyNpcIds.ContainsKey(npcId.Trim());
		}
	}

	/// <summary>登记已修改的自定义 NPC 及其最新 PNG 字节，供后续 AssetRequested 热覆盖。</summary>
	public void RegisterUpdate(
		CustomNpcDraft draft,
		byte[]? spritePngBytes,
		byte[]? portraitPngBytes,
		bool flowerDanceAllowed = true)
	{
		if (draft == null)
		{
			return;
		}
		CustomNpcDraft norm = CustomNpcStudioRules.NormalizeDraft(draft);
		lock (_sync)
		{
			_dirtyNpcIds[norm.NpcId] = new LiveEntry
			{
				Draft = norm,
				Deleted = false,
				FlowerDanceAllowed = flowerDanceAllowed,
				SpritePngBytes = spritePngBytes is { Length: > 0 } ? (byte[])spritePngBytes.Clone() : null,
				PortraitPngBytes = portraitPngBytes is { Length: > 0 } ? (byte[])portraitPngBytes.Clone() : null
			};
		}
	}

	/// <summary>登记本局内已删除的自定义 NPC（社交/日历立即隐藏并解除 AI 接管）。</summary>
	public void RegisterDelete(string npcId)
	{
		if (string.IsNullOrWhiteSpace(npcId))
		{
			return;
		}
		string id = npcId.Trim();
		lock (_sync)
		{
			_dirtyNpcIds[id] = new LiveEntry
			{
				Draft = null,
				Deleted = true,
				FlowerDanceAllowed = false,
				SpritePngBytes = null,
				PortraitPngBytes = null
			};
		}
	}

	/// <summary>返回标题界面时清空所有会话期覆盖与 PNG 字节缓存，并失效本局曾热覆写的非删除资产。</summary>
	public void ResetSession(IModHelper? helper = null)
	{
		List<KeyValuePair<string, LiveEntry>> snapshot;
		lock (_sync)
		{
			if (_dirtyNpcIds.Count == 0)
			{
				return;
			}
			snapshot = new List<KeyValuePair<string, LiveEntry>>(_dirtyNpcIds);
			_dirtyNpcIds.Clear();
		}

		if (helper == null)
		{
			return;
		}

		TryInvalidateAsset(helper, "Data/Characters");
		TryInvalidateAsset(helper, "Data/NPCGiftTastes");
		TryInvalidateAsset(helper, "Data/EngagementDialogue");

		foreach ((string id, LiveEntry entry) in snapshot)
		{
			if (entry.Deleted)
			{
				continue;
			}
			TryInvalidateAsset(helper, $"Characters/{id}");
			TryInvalidateAsset(helper, $"Portraits/{id}");
			TryInvalidateAsset(helper, $"Characters/schedules/{id}");
			TryInvalidateAsset(helper, $"Characters/Dialogue/{id}");
			TryInvalidateAsset(helper, $"Characters/Dialogue/MarriageDialogue{id}");
		}
	}

	/// <summary>
	/// 失效单个自定义 NPC 相关的游戏资产缓存。
	/// 当 <paramref name="deleted"/> 为 true 时严禁失效 Characters/{id} 与 Portraits/{id}，
	/// 因为 Content Patcher 的 Action:Load 在重启游戏前仍指向已被删除的磁盘 PNG，重读会触发 ContentLoadException。
	/// </summary>
	public static void InvalidateNpcAssets(IModHelper? helper, string? npcId, bool deleted = false)
	{
		if (helper == null || string.IsNullOrWhiteSpace(npcId))
		{
			return;
		}
		string id = npcId.Trim();
		TryInvalidateAsset(helper, "Data/Characters");
		TryInvalidateAsset(helper, "Data/NPCGiftTastes");
		TryInvalidateAsset(helper, "Data/EngagementDialogue");
		TryInvalidateAsset(helper, $"Characters/schedules/{id}");
		TryInvalidateAsset(helper, $"Characters/Dialogue/{id}");
		TryInvalidateAsset(helper, $"Characters/Dialogue/MarriageDialogue{id}");
		if (!deleted)
		{
			TryInvalidateAsset(helper, $"Characters/{id}");
			TryInvalidateAsset(helper, $"Portraits/{id}");
		}
	}

	private static void TryInvalidateAsset(IModHelper helper, string assetName)
	{
		try
		{
			helper.GameContent.InvalidateCache(assetName);
		}
		catch
		{
			// 未加载过的资产失效忽略即可
		}
	}

	/// <summary>SMAPI AssetRequested 钩子：仅在 _dirtyNpcIds 非空且资产命中时按 AssetEditPriority.Late 热覆写。</summary>
	public void OnAssetRequested(AssetRequestedEventArgs e)
	{
		if (!HasDirtyNpcs)
		{
			return;
		}

		if (e.NameWithoutLocale.IsEquivalentTo("Data/Characters"))
		{
			e.Edit(EditCharactersData, AssetEditPriority.Late);
			return;
		}
		if (e.NameWithoutLocale.IsEquivalentTo("Data/NPCGiftTastes"))
		{
			e.Edit(EditGiftTastes, AssetEditPriority.Late);
			return;
		}
		if (e.NameWithoutLocale.IsEquivalentTo("Data/EngagementDialogue"))
		{
			e.Edit(EditEngagementDialogue, AssetEditPriority.Late);
			return;
		}

		string baseName = e.NameWithoutLocale.BaseName.Replace('\\', '/');

		if (TryMatchPrefix(baseName, "Characters/schedules/", out string schedNpc)
			&& TryGetEntry(schedNpc, out LiveEntry? schedEntry)
			&& schedEntry != null)
		{
			e.Edit(asset => EditSchedule(asset, schedEntry), AssetEditPriority.Late);
			return;
		}

		if (TryMatchPrefix(baseName, "Characters/Dialogue/MarriageDialogue", out string marriageNpc)
			&& TryGetEntry(marriageNpc, out LiveEntry? marriageEntry)
			&& marriageEntry != null)
		{
			e.Edit(asset => EditMarriageDialogue(asset, marriageEntry), AssetEditPriority.Late);
			return;
		}

		if (TryMatchPrefix(baseName, "Characters/Dialogue/", out string dlgNpc)
			&& TryGetEntry(dlgNpc, out LiveEntry? dlgEntry)
			&& dlgEntry != null)
		{
			e.Edit(asset => EditDialogue(asset, dlgEntry), AssetEditPriority.Late);
			return;
		}

		if (TryMatchPrefix(baseName, "Characters/", out string spriteNpc)
			&& TryGetEntry(spriteNpc, out LiveEntry? spriteEntry)
			&& spriteEntry is { Deleted: false, SpritePngBytes.Length: > 0 })
		{
			byte[] bytes = spriteEntry.SpritePngBytes;
			e.Edit(asset => PatchOrReplaceImage(asset, bytes, baseName), AssetEditPriority.Late);
			return;
		}

		if (TryMatchPrefix(baseName, "Portraits/", out string portraitNpc)
			&& TryGetEntry(portraitNpc, out LiveEntry? portraitEntry)
			&& portraitEntry is { Deleted: false, PortraitPngBytes.Length: > 0 })
		{
			byte[] bytes = portraitEntry.PortraitPngBytes;
			e.Edit(asset => PatchOrReplaceImage(asset, bytes, baseName), AssetEditPriority.Late);
		}
	}

	private void EditCharactersData(IAssetData asset)
	{
		IDictionary<string, CharacterData> data = asset.AsDictionary<string, CharacterData>().Data;
		List<KeyValuePair<string, LiveEntry>> snapshot = SnapshotEntries();
		foreach ((string id, LiveEntry entry) in snapshot)
		{
			if (!TryFindKeyIgnoreCase(data, id, out _, out CharacterData? cd) || cd == null)
			{
				// 仅覆写已由 Content Patcher 载入的现有角色，避免为本局新建尚未载入贴图的新 NPC 触发缺图异常
				continue;
			}
			if (entry.Deleted)
			{
				cd.Calendar = CalendarBehavior.HiddenAlways;
				cd.SocialTab = SocialTabBehavior.HiddenAlways;
				cd.CanSocialize = "FALSE";
				cd.CanReceiveGifts = false;
				cd.CanBeRomanced = false;
				cd.SpawnIfMissing = false;
				cd.FlowerDanceCanDance = false;
				cd.WinterStarParticipant = "false";
				cd.CustomFields?.Remove(PersonaResolver.OwnPrefix + "Managed");
			}
			else if (entry.Draft != null)
			{
				ApplyDraftToCharacterData(cd, entry.Draft, entry.FlowerDanceAllowed);
			}
		}
	}

	private void EditGiftTastes(IAssetData asset)
	{
		IDictionary<string, string> dict = asset.AsDictionary<string, string>().Data;
		foreach ((string id, LiveEntry entry) in SnapshotEntries())
		{
			if (entry.Deleted)
			{
				if (TryFindKeyIgnoreCase(dict, id, out string matchedKey, out _))
				{
					dict.Remove(matchedKey);
				}
			}
			else if (entry.Draft != null)
			{
				string targetKey = TryFindKeyIgnoreCase(dict, id, out string matchedKey, out _) ? matchedKey : id;
				dict[targetKey] = CustomNpcWorldPackBuilder.BuildGiftTasteLine(entry.Draft);
			}
		}
	}

	private void EditEngagementDialogue(IAssetData asset)
	{
		IDictionary<string, string> dict = asset.AsDictionary<string, string>().Data;
		foreach ((string id, LiveEntry entry) in SnapshotEntries())
		{
			if (entry.Deleted)
			{
				if (TryFindKeyIgnoreCase(dict, $"{id}0", out string key0, out _))
				{
					dict.Remove(key0);
				}
				if (TryFindKeyIgnoreCase(dict, $"{id}1", out string key1, out _))
				{
					dict.Remove(key1);
				}
			}
			else if (entry.Draft != null)
			{
				foreach (KeyValuePair<string, string> kv in CustomNpcWorldPackBuilder.BuildEngagementDialogueEntries(entry.Draft))
				{
					dict[kv.Key] = kv.Value;
				}
			}
		}
	}

	private static void EditSchedule(IAssetData asset, LiveEntry entry)
	{
		IDictionary<string, string> dict = asset.AsDictionary<string, string>().Data;
		dict.Clear();
		if (!entry.Deleted && entry.Draft != null)
		{
			foreach (KeyValuePair<string, string> kv in CustomNpcStudioRules.BuildScheduleEntries(entry.Draft.ScheduleTemplate))
			{
				dict[kv.Key] = kv.Value;
			}
		}
	}

	private static void EditDialogue(IAssetData asset, LiveEntry entry)
	{
		IDictionary<string, string> dict = asset.AsDictionary<string, string>().Data;
		dict.Clear();
		if (!entry.Deleted && entry.Draft != null)
		{
			foreach (KeyValuePair<string, string> kv in CustomNpcWorldPackBuilder.BuildDialogueEntries(entry.Draft))
			{
				dict[kv.Key] = kv.Value;
			}
		}
	}

	private static void EditMarriageDialogue(IAssetData asset, LiveEntry entry)
	{
		IDictionary<string, string> dict = asset.AsDictionary<string, string>().Data;
		dict.Clear();
		if (!entry.Deleted && entry.Draft != null)
		{
			foreach (KeyValuePair<string, string> kv in CustomNpcWorldPackBuilder.BuildMarriageDialogueEntries(entry.Draft))
			{
				dict[kv.Key] = kv.Value;
			}
		}
	}

	private void PatchOrReplaceImage(IAssetData asset, byte[] pngBytes, string assetLabel)
	{
		GraphicsDevice? gd = Game1.graphics?.GraphicsDevice;
		if (gd == null || gd.IsDisposed)
		{
			return;
		}
		Texture2D? srcTex = null;
		try
		{
			using MemoryStream ms = new(pngBytes, writable: false);
			srcTex = Texture2D.FromStream(gd, ms);
			IAssetDataForImage img = asset.AsImage();
			if (img.Data.Width == srcTex.Width && img.Data.Height == srcTex.Height)
			{
				img.PatchImage(srcTex, patchMode: PatchMode.Replace);
			}
			else
			{
				// 尺寸变化时将全新 Texture2D 交由 ContentManager 托管，绝不能在此释放！
				asset.ReplaceWith(srcTex);
				srcTex = null;
			}
		}
		catch (Exception ex)
		{
			_log.Warn($"热覆盖贴图 {assetLabel} 失败：{ex.Message}");
		}
		finally
		{
			if (srcTex != null && !srcTex.IsDisposed)
			{
				srcTex.Dispose();
			}
		}
	}

	private static void ApplyDraftToCharacterData(CharacterData cd, CustomNpcDraft d, bool flowerDanceAllowed)
	{
		CharacterCard card = CustomNpcStudioRules.BuildCharacterCard(d);
		string shownName = string.IsNullOrWhiteSpace(d.DisplayName) ? d.NpcId : d.DisplayName;
		(string homeLoc, int homeX, int homeY) = CustomNpcStudioRules.DefaultHomeSpot(d.ScheduleTemplate);
		TileRect roomRect = CustomNpcWorldPackBuilder.ResolveSpouseRoomRect(d.SpouseRoomStyle);
		TileRect patioRect = CustomNpcWorldPackBuilder.ResolveSpousePatioRect(d.SpousePatioStyle);

		cd.DisplayName = shownName;
		cd.BirthSeason = ParseSeason(d.BirthSeason);
		cd.BirthDay = d.BirthDay;
		cd.HomeRegion = d.HomeRegion;
		cd.Gender = ParseGender(d.Appearance.Gender);
		cd.Age = ParseAge(d.Appearance.Age);
		cd.Calendar = CalendarBehavior.AlwaysShown;
		cd.SocialTab = SocialTabBehavior.UnknownUntilMet;
		cd.CanSocialize = "TRUE";
		cd.CanReceiveGifts = true;
		cd.CanBeRomanced = d.CanRomance;
		cd.CanVisitIsland = "TRUE";
		cd.FlowerDanceCanDance = d.CanRomance && flowerDanceAllowed;
		cd.WinterStarParticipant = d.Role == CustomNpcRole.Resident ? "true" : "false";
		cd.TextureName = d.NpcId;
		cd.KissSpriteIndex = 4;
		cd.KissSpriteFacingRight = true;
		cd.SpouseRoom = new CharacterSpouseRoomData
		{
			MapAsset = "spouseRooms",
			MapSourceRect = new Rectangle(roomRect.X, roomRect.Y, roomRect.Width, roomRect.Height)
		};
		cd.SpousePatio = new CharacterSpousePatioData
		{
			MapAsset = "spousePatios",
			MapSourceRect = new Rectangle(patioRect.X, patioRect.Y, patioRect.Width, patioRect.Height)
		};
		cd.Home = new List<CharacterHomeData>
		{
			new CharacterHomeData
			{
				Id = "Default",
				Location = homeLoc,
				Tile = new Point(homeX, homeY),
				Direction = "down"
			}
		};
		cd.FriendsAndFamily = CustomNpcWorldPackBuilder.BuildFriendsAndFamily(d);

		cd.CustomFields ??= new Dictionary<string, string>();
		foreach (KeyValuePair<string, string> kv in CustomNpcWorldPackBuilder.BuildCustomFields(d, card))
		{
			cd.CustomFields[kv.Key] = kv.Value;
		}
	}

	private static bool TryFindKeyIgnoreCase<TValue>(
		IDictionary<string, TValue> dict,
		string key,
		out string matchedKey,
		out TValue? value) where TValue : class
	{
		if (dict.TryGetValue(key, out TValue? found))
		{
			matchedKey = key;
			value = found;
			return true;
		}
		foreach (KeyValuePair<string, TValue> kv in dict)
		{
			if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase))
			{
				matchedKey = kv.Key;
				value = kv.Value;
				return true;
			}
		}
		matchedKey = key;
		value = null;
		return false;
	}

	private bool TryGetEntry(string npcId, out LiveEntry? entry)
	{
		lock (_sync)
		{
			return _dirtyNpcIds.TryGetValue(npcId, out entry);
		}
	}

	private List<KeyValuePair<string, LiveEntry>> SnapshotEntries()
	{
		lock (_sync)
		{
			return new List<KeyValuePair<string, LiveEntry>>(_dirtyNpcIds);
		}
	}

	private static bool TryMatchPrefix(string baseName, string prefix, out string npcId)
	{
		npcId = "";
		if (!baseName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		string rest = baseName.Substring(prefix.Length);
		if (rest.Length == 0 || rest.Contains('/'))
		{
			return false;
		}
		npcId = rest;
		return true;
	}

	private static Season ParseSeason(string? raw) => (raw ?? "spring").Trim().ToLowerInvariant() switch
	{
		"summer" => Season.Summer,
		"fall" => Season.Fall,
		"winter" => Season.Winter,
		_ => Season.Spring
	};

	private static Gender ParseGender(string? raw) => (raw ?? "").Trim().ToLowerInvariant() switch
	{
		"male" => Gender.Male,
		"female" => Gender.Female,
		_ => Gender.Undefined
	};

	private static NpcAge ParseAge(string? raw) => (raw ?? "").Trim().ToLowerInvariant() switch
	{
		"child" => NpcAge.Child,
		"teen" => NpcAge.Teen,
		_ => NpcAge.Adult
	};
}
