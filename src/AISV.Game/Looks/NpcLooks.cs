using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using AISV.Core.Diagnostics;
using AISV.Core.Looks;
using AISV.Core.Text;
using AISV.Game.Npcs;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.ItemTypeDefinitions;

namespace AISV.Game.Looks;

/// <summary>
/// 村民临时换的样子：花舞节答应当舞伴的换上舞裙；每日原版帽饰像素分层叠绘；被炸到的脸上身上沾一阵烟灰（半分钟后自己拍干净）。
/// 都只改贴图，天黑或回标题就换回来。
/// </summary>
public sealed partial class NpcLooks : IDisposable
{
	private const int SootTicks = 1800;

	private const string DanceFolder = "assets/looks/flower-dance";

	private const string FishingFolder = "assets/looks/fishing";

	private const string RealNpcModDataKey = "AIStardewValley.Core/Real";

	private const int DanceTop = 320;

	private static readonly HashSet<string> KnownVariantSuffixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
	{
		"Beach", "Winter", "Spring", "Summer", "Fall",
		"Joja", "Hospital", "Aerobics", "FlowerDance", "Wedding",
		"Spirit", "Festival", "Rain", "Outdoor", "Indoor"
	};

	private const int WalkCellW = 16;

	private const int WalkCellH = 32;

	private const int WalkCols = 4;

	private const int WalkRows = 4;

	private const int HatFrameSize = 20;

	private const int HatBlockHeight = HatFrameSize * 4;

	private const int HatBlockPixels = HatFrameSize * HatBlockHeight;

	/// <summary>严格成人无帽 16x32 行走图白名单（排除儿童 Jas/Vincent/Leo、Dwarf/Krobus 及自带固定帽的 Lewis/Willy/Wizard/Marlon/Gil/Gunther）。</summary>
	private static readonly HashSet<string> HatSupportedNpcs = new(StringComparer.OrdinalIgnoreCase)
	{
		"Abigail", "Alex", "Caroline", "Clint", "Demetrius", "Elliott",
		"Emily", "Evelyn", "George", "Gus", "Haley", "Harvey",
		"Jodi", "Kent", "Leah", "Linus", "Marnie", "Maru",
		"Pam", "Penny", "Pierre", "Robin", "Sam", "Sandy",
		"Sebastian", "Shane"
	};

	private readonly IModHelper _helper;

	private readonly ILog _log;

	private readonly HashSet<string> _dancers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, int> _soot = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, string> _dailyHats = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, Texture2D?> _images = new Dictionary<string, Texture2D?>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, Color[]> _cleanFrontFrames = new Dictionary<string, Color[]>(StringComparer.OrdinalIgnoreCase);

	private bool _disposed;

	public NpcLooks(IModHelper helper, ILog log)
	{
		_helper = helper;
		_log = log;
	}

	/// <summary>该 NPC 是否在成人无帽 16x32 白名单内、支持原版帽饰叠绘。</summary>
	public static bool SupportsHatOverlay(string? npcName)
		=> !string.IsNullOrWhiteSpace(npcName) && HatSupportedNpcs.Contains(npcName.Trim());

	public bool IsSooty(string npc) => _soot.ContainsKey(npc);

	/// <summary>正面握竿的姿势图，没有的返回 null。</summary>
	public Texture2D? FishingPose(string npc) => _disposed ? null : Image(FishingFolder, npc);

	public bool HasDanceOutfit(string npc) => !string.IsNullOrWhiteSpace(npc) && File.Exists(Path.Combine(_helper.DirectoryPath, DanceFolder, npc + ".png"));

	public void WearDanceOutfit(NPC npc)
	{
		if (_disposed || !HasDanceOutfit(npc.Name) || !_dancers.Add(npc.Name))
		{
			return;
		}
		Refresh(npc.Name, includePortraits: false);
		_log.Debug(npc.Name + " 换上了花舞节的舞裙。");
	}

	/// <summary>批量设置当日帽饰，并合并为单次按需缓存失效以减少切换卡顿。</summary>
	public void SetDailyHats(IReadOnlyDictionary<string, string>? npcToHatQualifiedId)
	{
		if (_disposed)
		{
			return;
		}
		if (npcToHatQualifiedId == null || npcToHatQualifiedId.Count == 0)
		{
			ClearDailyHats();
			return;
		}

		Dictionary<string, string> next = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		foreach (KeyValuePair<string, string> kv in npcToHatQualifiedId)
		{
			if (string.IsNullOrWhiteSpace(kv.Key) || string.IsNullOrWhiteSpace(kv.Value))
			{
				continue;
			}
			string name = kv.Key.Trim();
			if (!SupportsHatOverlay(name))
			{
				continue;
			}
			next[name] = kv.Value.Trim();
		}

		HashSet<string> changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (KeyValuePair<string, string> oldEntry in _dailyHats)
		{
			if (!next.TryGetValue(oldEntry.Key, out string? newHat)
				|| !string.Equals(oldEntry.Value, newHat, StringComparison.Ordinal))
			{
				changed.Add(oldEntry.Key);
			}
		}
		foreach (KeyValuePair<string, string> newEntry in next)
		{
			if (!_dailyHats.ContainsKey(newEntry.Key))
			{
				changed.Add(newEntry.Key);
			}
		}

		_dailyHats.Clear();
		foreach (KeyValuePair<string, string> entry in next)
		{
			_dailyHats[entry.Key] = entry.Value;
		}

		if (changed.Count > 0)
		{
			RefreshMany(changed, includePortraits: false);
		}
	}

	/// <summary>为单个白名单 NPC 设置或移除当日帽饰（传 null/空白表示摘下）。</summary>
	public void SetDailyHat(string npcName, string? hatQualifiedId)
	{
		if (_disposed || string.IsNullOrWhiteSpace(npcName))
		{
			return;
		}
		string name = npcName.Trim();
		if (string.IsNullOrWhiteSpace(hatQualifiedId))
		{
			if (_dailyHats.Remove(name))
			{
				if (!_bakedOutfitSheets.ContainsKey(name))
				{
					_cleanFrontFrames.Remove(CleanFrameKey(name, false));
					_cleanFrontFrames.Remove(CleanFrameKey(name, true));
				}
				Refresh(name, includePortraits: false);
			}
			return;
		}
		if (!SupportsHatOverlay(name))
		{
			return;
		}
		string hatId = hatQualifiedId.Trim();
		if (_dailyHats.TryGetValue(name, out string? existing)
			&& string.Equals(existing, hatId, StringComparison.Ordinal))
		{
			return;
		}
		_dailyHats[name] = hatId;
		Refresh(name, includePortraits: false);
	}

	/// <summary>清空全部当日帽饰并合并一次刷新。</summary>
	public void ClearDailyHats()
	{
		if (_disposed || _dailyHats.Count == 0)
		{
			return;
		}
		HashSet<string> affected = new HashSet<string>(_dailyHats.Keys, StringComparer.OrdinalIgnoreCase);
		_dailyHats.Clear();
		foreach (string name in affected)
		{
			if (!_bakedOutfitSheets.ContainsKey(name))
			{
				_cleanFrontFrames.Remove(CleanFrameKey(name, false));
				_cleanFrontFrames.Remove(CleanFrameKey(name, true));
			}
		}
		RefreshMany(affected, includePortraits: false);
	}

	/// <summary>查询某 NPC 当前生效的当日帽饰限定 ID（未佩戴返回 null）。</summary>
	public string? GetDailyHat(string? npcName)
	{
		if (string.IsNullOrWhiteSpace(npcName))
		{
			return null;
		}
		return _dailyHats.TryGetValue(npcName.Trim(), out string? hatId) ? hatId : null;
	}

	/// <summary>若该 NPC 当前已被本类叠加当日帽饰，返回叠加前的原始 16x32 正面静立像素副本（避免看衣猜人预览双层叠帽）。</summary>
	public bool TryGetUnmodifiedFrontFrame(string? npcName, bool preferWinter, out Color[] pixels16x32)
	{
		pixels16x32 = Array.Empty<Color>();
		if (_disposed || string.IsNullOrWhiteSpace(npcName))
		{
			return false;
		}
		string name = npcName.Trim();
		if (!_dailyHats.ContainsKey(name) && !_bakedOutfitSheets.ContainsKey(name))
		{
			return false;
		}
		if (_cleanFrontFrames.TryGetValue(CleanFrameKey(name, preferWinter), out Color[]? exact)
			&& exact is { Length: >= WalkCellW * WalkCellH })
		{
			pixels16x32 = (Color[])exact.Clone();
			return true;
		}
		if (_cleanFrontFrames.TryGetValue(CleanFrameKey(name, !preferWinter), out Color[]? fallback)
			&& fallback is { Length: >= WalkCellW * WalkCellH })
		{
			pixels16x32 = (Color[])fallback.Clone();
			return true;
		}
		return false;
	}

	/// <summary>解析大世界 NPC 或舞会 StageClone 替身当前生效的帽饰限定 ID。</summary>
	public string? GetEffectiveHatForActor(NPC? npc)
	{
		string? resolved = ResolveActorName(npc);
		if (string.IsNullOrEmpty(resolved) || !SupportsHatOverlay(resolved))
		{
			return null;
		}
		return _dailyHats.TryGetValue(resolved, out string? hatId) ? hatId : null;
	}

	/// <summary>爆炸范围外再多一格内的村民都会沾上。</summary>
	public static float SootReach(int radius) => Math.Max(radius, 1) + 1;

	public void OnExplosion(GameLocation location, Vector2 tile, int radius)
	{
		if (_disposed)
		{
			return;
		}
		float reach = SootReach(radius);
		HashSet<string> fresh = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (NPC npc in location.characters.Where(n => n is { IsVillager: true } && Vector2.Distance(n.Tile, tile) <= reach))
		{
			if (!_soot.ContainsKey(npc.Name))
			{
				fresh.Add(npc.Name);
			}
			_soot[npc.Name] = SootTicks;
		}
		if (fresh.Count > 0)
		{
			RefreshMany(fresh, includePortraits: true);
		}
	}

	public void OnUpdateTicked()
	{
		if (_disposed || !Context.IsWorldReady)
		{
			return;
		}
		ProcessPendingOutfitBakes();
		if (_soot.Count == 0 || Game1.paused)
		{
			return;
		}
		foreach (string name in _soot.Keys.ToList())
		{
			if (--_soot[name] > 0)
			{
				continue;
			}
			_soot.Remove(name);
			Refresh(name, includePortraits: true);
			if (Game1.getCharacterFromName(name) is NPC said)
			{
				NpcSpeech.Say(said, Tr.Get("looks.soot.relief", "呼——干净了。"));
			}
		}
	}

	public void Reset()
	{
		if (_disposed)
		{
			return;
		}
		bool hadSoot = _soot.Count > 0;
		HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		names.UnionWith(_dancers);
		names.UnionWith(_soot.Keys);
		names.UnionWith(_dailyHats.Keys);
		CollectOutfitAffectedNpcs(names);

		_dancers.Clear();
		_soot.Clear();
		_dailyHats.Clear();
		ClearOutfitStateOnly();
		_cleanFrontFrames.Clear();
		DisposeOwnedTextures();

		if (names.Count > 0)
		{
			RefreshMany(names, includePortraits: hadSoot);
		}
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		_disposed = true;
		_dancers.Clear();
		_soot.Clear();
		_dailyHats.Clear();
		ClearOutfitStateOnly();
		_cleanFrontFrames.Clear();
		DisposeOwnedTextures();
	}

	public void OnAssetRequested(AssetRequestedEventArgs e)
	{
		if (_disposed
			|| (_dancers.Count == 0 && _soot.Count == 0 && _dailyHats.Count == 0 && _bakedOutfitSheets.Count == 0)
			|| !TryParse(e.NameWithoutLocale.BaseName, out bool portrait, out string npc, out bool variant))
		{
			return;
		}
		bool isWinter = IsWinterVariant(e.NameWithoutLocale.BaseName);
		bool dance = !portrait && !variant && _dancers.Contains(npc);
		Color[]? fullSheet = null;
		bool hasFullOutfit = !portrait
			&& (!variant || isWinter)
			&& !dance
			&& _bakedOutfitSheets.TryGetValue(npc, out fullSheet)
			&& fullSheet is { Length: WalkCols * WalkCellW * WalkRows * WalkCellH };
		string? hatId = !portrait && (!variant || isWinter) && SupportsHatOverlay(npc)
			&& _dailyHats.TryGetValue(npc, out string? dailyHat)
			&& !string.IsNullOrWhiteSpace(dailyHat)
			? dailyHat
			: null;
		bool soot = _soot.ContainsKey(npc);
		if (!dance && !hasFullOutfit && hatId == null && !soot)
		{
			return;
		}
		e.Edit(asset =>
		{
			IAssetDataForImage image = asset.AsImage();
			if (!portrait && !variant)
			{
				CaptureCleanBaseSheetIfEligible(image.Data, npc);
			}
			if (dance && Image(DanceFolder, npc) is Texture2D outfit)
			{
				if (image.Data.Height < DanceTop + outfit.Height || image.Data.Width < outfit.Width)
				{
					image.ExtendImage(Math.Max(image.Data.Width, outfit.Width), DanceTop + outfit.Height);
				}
				image.PatchImage(outfit, targetArea: new Rectangle(0, DanceTop, outfit.Width, outfit.Height), patchMode: PatchMode.Replace);
			}
			if (hasFullOutfit && fullSheet != null)
			{
				ApplyFullOutfitSheet(image, npc, fullSheet, isWinter);
			}
			else if (hatId != null)
			{
				OverlayHat(image, npc, hatId, isWinter);
			}
			if (soot)
			{
				(int w, int h) = portrait ? (64, 64) : FrameSize(npc);
				Blacken(image, w, h, Soot.Seed(npc));
			}
		}, AssetEditPriority.Late + 100);
	}

	private void DisposeOwnedTextures()
	{
		// 仅释放本类自建磁盘贴图；绝不释放 ItemRegistry 或游戏内容管理器的共享图集。
		foreach (Texture2D? tex in _images.Values)
		{
			if (tex is { IsDisposed: false })
			{
				tex.Dispose();
			}
		}
		_images.Clear();
	}

	private Texture2D? Image(string folder, string npc)
	{
		if (_disposed)
		{
			return null;
		}
		string path = Path.Combine(_helper.DirectoryPath, folder, npc + ".png");
		if (_images.TryGetValue(path, out Texture2D? cached) && cached is not { IsDisposed: true })
		{
			return cached;
		}
		Texture2D? image = null;
		if (File.Exists(path))
		{
			try
			{
				using FileStream stream = File.OpenRead(path);
				image = Texture2D.FromStream(Game1.graphics.GraphicsDevice, stream);
			}
			catch (Exception ex)
			{
				_log.Warn($"读不了 {folder}/{npc}.png：{ex.Message}");
			}
		}
		return _images[path] = image;
	}

	private static string CleanFrameKey(string npc, bool isWinter)
		=> isWinter ? npc + "_Winter" : npc;

	private void OverlayHat(IAssetDataForImage image, string npc, string hatQualifiedId, bool isWinter)
	{
		Texture2D? sheet = image.Data;
		if (sheet == null || sheet.IsDisposed || sheet.Format != SurfaceFormat.Color)
		{
			return;
		}

		ParsedItemData data = ItemRegistry.GetDataOrErrorItem(hatQualifiedId);
		if (data == null
			|| data.IsErrorItem
			|| !string.Equals(data.GetItemTypeId(), ItemRegistry.type_hat, StringComparison.Ordinal)
			|| data.SpriteIndex < 0)
		{
			return;
		}

		// 共享图集只借用读取，绝不 Dispose。
		Texture2D? hatTex = data.GetTexture();
		if (hatTex == null || hatTex.IsDisposed || hatTex.Format != SurfaceFormat.Color)
		{
			return;
		}

		int hatsPerRow = Math.Max(1, hatTex.Width / HatFrameSize);
		int srcBaseX = (data.SpriteIndex % hatsPerRow) * HatFrameSize;
		int srcBaseY = (data.SpriteIndex / hatsPerRow) * HatBlockHeight;
		if (srcBaseX < 0
			|| srcBaseY < 0
			|| srcBaseX + HatFrameSize > hatTex.Width
			|| srcBaseY + HatBlockHeight > hatTex.Height)
		{
			return;
		}

		int cols = Math.Min(WalkCols, sheet.Width / WalkCellW);
		int rows = Math.Min(WalkRows, sheet.Height / WalkCellH);
		if (cols <= 0 || rows <= 0)
		{
			return;
		}

		int regionW = cols * WalkCellW;
		int regionH = rows * WalkCellH;
		int sheetPixelCount = regionW * regionH;
		Rectangle sheetRect = new Rectangle(0, 0, regionW, regionH);
		Rectangle hatBlockRect = new Rectangle(srcBaseX, srcBaseY, HatFrameSize, HatBlockHeight);

		Color[] hatPixels = ArrayPool<Color>.Shared.Rent(HatBlockPixels);
		Color[] sheetPixels = ArrayPool<Color>.Shared.Rent(sheetPixelCount);
		try
		{
			hatTex.GetData(0, hatBlockRect, hatPixels, 0, HatBlockPixels);
			sheet.GetData(0, sheetRect, sheetPixels, 0, sheetPixelCount);

			// 叠帽前缓存正面静立第 0 格（col=0, row=0，16x32）原始像素，供看衣猜人预览规避双层叠帽。
			Color[] cleanFront = new Color[WalkCellW * WalkCellH];
			for (int y = 0; y < WalkCellH; y++)
			{
				Array.Copy(sheetPixels, y * regionW, cleanFront, y * WalkCellW, WalkCellW);
			}
			_cleanFrontFrames[CleanFrameKey(npc, isWinter)] = cleanFront;

			(int ox, int oy) = HatAnchor(npc);
			for (int row = 0; row < rows; row++)
			{
				// Characters 前 4 行顺序：下=0, 右=1, 上=2, 左=3；hats 顺序：下=0, 右=1, 左=2, 上=3。
				int hatRow = row switch
				{
					0 => 0,
					1 => 1,
					2 => 3,
					3 => 2,
					_ => 0
				};
				int hatRowBaseY = hatRow * HatFrameSize;
				int frameTop = row * WalkCellH;
				int frameBottom = frameTop + WalkCellH;

				for (int col = 0; col < cols; col++)
				{
					int bobY = (col == 1 || col == 3) ? 1 : 0;
					int frameLeft = col * WalkCellW;
					int frameRight = frameLeft + WalkCellW;
					int dstOriginX = frameLeft + ox;
					int dstOriginY = frameTop + oy + bobY;

					for (int hy = 0; hy < HatFrameSize; hy++)
					{
						int dy = dstOriginY + hy;
						if (dy < frameTop || dy >= frameBottom)
						{
							continue;
						}
						int srcRowOffset = (hatRowBaseY + hy) * HatFrameSize;
						int dstRowOffset = dy * regionW;

						for (int hx = 0; hx < HatFrameSize; hx++)
						{
							int dx = dstOriginX + hx;
							if (dx < frameLeft || dx >= frameRight)
							{
								continue;
							}
							Color src = hatPixels[srcRowOffset + hx];
							if (src.A == 0)
							{
								continue;
							}
							int dstIdx = dstRowOffset + dx;
							sheetPixels[dstIdx] = BlendOver(sheetPixels[dstIdx], src);
						}
					}
				}
			}

			sheet.SetData(0, sheetRect, sheetPixels, 0, sheetPixelCount);
		}
		catch (Exception ex)
		{
			_log.Warn($"叠绘帽饰 {hatQualifiedId} 到 {npc} 失败：{ex.Message}");
		}
		finally
		{
			ArrayPool<Color>.Shared.Return(sheetPixels);
			ArrayPool<Color>.Shared.Return(hatPixels);
		}
	}

	/// <summary>按原版 16x32 角色发高微调 20x20 帽饰锚点（水平居中 ox=-2，纵向复用 NpcOutfitCatalog.TryGetIdentity 的 HatAnchorY）。</summary>
	private static (int Ox, int Oy) HatAnchor(string npc)
	{
		return NpcOutfitCatalog.TryGetIdentity(npc, out NpcVanillaIdentity id)
			? (-2, id.HatAnchorY)
			: (npc.Equals("George", StringComparison.OrdinalIgnoreCase) ? (-2, -1) : (-2, -2));
	}

	/// <summary>MonoGame 预乘 Alpha src-over 混合，与 BlendState.AlphaBlend 保持一致。</summary>
	private static Color BlendOver(Color dst, Color src)
	{
		if (src.A == 0)
		{
			return dst;
		}
		if (src.A == 255 || dst.A == 0)
		{
			return src;
		}
		int invA = 255 - src.A;
		int r = src.R + ((dst.R * invA + 127) / 255);
		int g = src.G + ((dst.G * invA + 127) / 255);
		int b = src.B + ((dst.B * invA + 127) / 255);
		int a = src.A + ((dst.A * invA + 127) / 255);
		return new Color(
			r > 255 ? 255 : r,
			g > 255 ? 255 : g,
			b > 255 ? 255 : b,
			a > 255 ? 255 : a);
	}

	private static void Blacken(IAssetDataForImage image, int frameWidth, int frameHeight, int seed)
	{
		var data = image.Data;
		int width = data.Width;
		int height = data.Height;
		float[] mask = Soot.Mask(width, height, frameWidth, frameHeight, seed);
		int pixelCount = width * height;
		Rectangle rect = new Rectangle(0, 0, width, height);
		Color[] pixels = ArrayPool<Color>.Shared.Rent(pixelCount);
		try
		{
			data.GetData(0, rect, pixels, 0, pixelCount);
			for (int i = 0; i < pixelCount; i++)
			{
				Color c = pixels[i];
				if (c.A == 0)
				{
					continue;
				}
				(byte r, byte g, byte b) = Soot.Apply(c.R, c.G, c.B, mask[i]);
				pixels[i] = new Color(r, g, b, c.A);
			}
			data.SetData(0, rect, pixels, 0, pixelCount);
		}
		finally
		{
			ArrayPool<Color>.Shared.Return(pixels);
		}
	}

	private static (int W, int H) FrameSize(string npc)
	{
		NPC? n = Game1.getCharacterFromName(npc);
		return n?.Sprite is { SpriteWidth: > 0, SpriteHeight: > 0 } s ? (s.SpriteWidth, s.SpriteHeight) : (16, 32);
	}

	private void Refresh(string npc, bool includePortraits)
	{
		HashSet<string> single = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { npc };
		RefreshMany(single, includePortraits);
	}

	private void RefreshMany(HashSet<string> npcs, bool includePortraits)
	{
		if (npcs.Count == 0)
		{
			return;
		}
		_helper.GameContent.InvalidateCache(a =>
			TryParse(a.NameWithoutLocale.BaseName, out bool portrait, out string name, out bool variant)
			&& (includePortraits || (!portrait && (!variant || IsWinterVariant(a.NameWithoutLocale.BaseName))))
			&& npcs.Contains(name));

		HashSet<NPC>? refreshed = null;
		foreach (string name in npcs)
		{
			foreach (NPC n in Copies(name))
			{
				refreshed ??= new HashSet<NPC>();
				if (refreshed.Add(n))
				{
					ReloadSprite(n);
				}
			}
		}
		if (Game1.locations != null)
		{
			Utility.ForEachLocation(loc =>
			{
				RefreshLocationCharacters(loc, npcs, ref refreshed);
				return true;
			}, includeInteriors: true, includeGenerated: true);
		}
		if (Game1.currentLocation != null)
		{
			RefreshLocationCharacters(Game1.currentLocation, npcs, ref refreshed);
		}
	}

	private static void RefreshLocationCharacters(GameLocation? loc, HashSet<string> npcs, ref HashSet<NPC>? refreshed)
	{
		if (loc?.characters is not { Count: > 0 } chars)
		{
			return;
		}
		for (int i = 0; i < chars.Count; i++)
		{
			NPC? n = chars[i];
			string? realName = ResolveActorName(n);
			if (!string.IsNullOrEmpty(realName) && npcs.Contains(realName))
			{
				refreshed ??= new HashSet<NPC>();
				if (refreshed.Add(n!))
				{
					ReloadSprite(n!);
				}
			}
		}
	}

	private static void ReloadSprite(NPC n)
	{
		if (n.Sprite != null && !string.IsNullOrEmpty(n.Sprite.textureName.Value))
		{
			n.Sprite.loadedTexture = null;
			_ = n.Sprite.Texture;
		}
	}

	private static string? ResolveActorName(NPC? npc)
	{
		if (npc == null)
		{
			return null;
		}
		if (npc.modData != null
			&& npc.modData.TryGetValue(RealNpcModDataKey, out string realName)
			&& !string.IsNullOrWhiteSpace(realName))
		{
			return realName.Trim();
		}
		return string.IsNullOrWhiteSpace(npc.Name) ? null : npc.Name.Trim();
	}

	private static IEnumerable<NPC> Copies(string npc)
	{
		NPC? world = Game1.getCharacterFromName(npc);
		if (world != null)
		{
			yield return world;
		}
		NPC? actor = Game1.CurrentEvent?.getActorByName(npc);
		if (actor != null && actor != world)
		{
			yield return actor;
		}
	}

	/// <summary>严格识别原版 1.6 冬季日常行走图变体（Characters/&lt;Npc&gt;_Winter），排除立绘与海滩/医院等场合变体。</summary>
	private static bool IsWinterVariant(string baseName)
	{
		if (string.IsNullOrWhiteSpace(baseName)
			|| !baseName.StartsWith("Characters/", StringComparison.OrdinalIgnoreCase))
		{
			return false;
		}
		string rest = baseName["Characters/".Length..];
		if (rest.Length == 0 || rest.Contains('/'))
		{
			return false;
		}
		int cut = rest.LastIndexOf('_');
		return cut > 0 && string.Equals(rest[cut..], "_Winter", StringComparison.OrdinalIgnoreCase);
	}

	/// <summary>Characters/名字 或 Portraits/名字，支持含下划线的自定义 NPC ID（如 AISV_xxx）及其季节/场合变体（Abigail_Beach）。</summary>
	private bool TryParse(string baseName, out bool portrait, out string npc, out bool variant)
	{
		portrait = false;
		npc = "";
		variant = false;
		string rest;
		if (baseName.StartsWith("Characters/", StringComparison.OrdinalIgnoreCase))
		{
			rest = baseName["Characters/".Length..];
		}
		else if (baseName.StartsWith("Portraits/", StringComparison.OrdinalIgnoreCase))
		{
			portrait = true;
			rest = baseName["Portraits/".Length..];
		}
		else
		{
			return false;
		}
		if (rest.Length == 0 || rest.Contains('/'))
		{
			return false;
		}
		if (IsKnownNpcName(rest))
		{
			npc = rest;
			variant = false;
			return true;
		}
		// 从右向左找已知 NPC 前缀，避免 AISV_Lin_Xia_Winter 被第一个下划线误切。
		for (int idx = rest.LastIndexOf('_'); idx > 0; idx = rest.LastIndexOf('_', idx - 1))
		{
			string prefix = rest[..idx];
			if (IsKnownNpcName(prefix))
			{
				npc = prefix;
				variant = true;
				return true;
			}
		}
		// 角色表暂不可用时，仅剥离已知季节/场合后缀，避免误切自定义 ID。
		string cur = rest;
		bool foundVariant = false;
		while (true)
		{
			int idx = cur.LastIndexOf('_');
			if (idx <= 0 || idx >= cur.Length - 1)
			{
				break;
			}
			string suffix = cur[(idx + 1)..];
			if (!KnownVariantSuffixes.Contains(suffix))
			{
				break;
			}
			cur = cur[..idx];
			foundVariant = true;
		}
		npc = cur;
		variant = foundVariant;
		return npc.Length > 0;
	}

	private bool IsKnownNpcName(string name)
	{
		if (string.IsNullOrWhiteSpace(name))
		{
			return false;
		}
		return _dancers.Contains(name)
			|| _soot.ContainsKey(name)
			|| Game1.characterData?.ContainsKey(name) == true;
	}
}
