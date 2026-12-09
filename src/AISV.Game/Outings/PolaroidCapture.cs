using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AISV.Core.Diagnostics;
using AISV.Core.Romance;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;
using xTile;
using xTile.Layers;

namespace AISV.Game.Outings;

/// <summary>
/// 正式约会、求婚与全镇实景影像的拍立得场景抓拍器：
/// 1) 复用池化的 320x224 低分辨率 RenderTarget2D（仅在绘制外、当前地图同屏时安全抓拍，finally 严禁无条件 BeginScene）；
/// 2) 跨地图或命中黑帧时不切 RT，直接纯 CPU 合成复古拍立得明信片（季节+地点色调铺底 + 柔和相框 + 1–4 位 72–96px 居中立绘）；
/// 3) 支持 Data/polaroid-wall 与 Data/town-photos 双目录原子落盘、字节读取、跨目录复制与 32 张上限的延迟释放 LRU 缓存。
/// </summary>
public sealed class PolaroidCapture : IDisposable
{
	public const int Width = 320;

	public const int Height = 224;

	public const int MaxCached = 32;

	private const int CaptureWorldWidth = 640;

	private const int CaptureWorldHeight = 448;

	private const double BlackPixelRatioThreshold = 0.92;

	private const int BlackSumThreshold = 18;

	private const string PolaroidCachePrefix = "pol:";

	private const string TownCachePrefix = "town:";

	private const int MissingCacheTtlTicks = 180;

	private const int MaxMissingCacheEntries = 256;

	private static readonly HashSet<char> InvalidFileNameChars = new HashSet<char>(Path.GetInvalidFileNameChars());

	private static readonly Matrix ScaleHalf = Matrix.CreateScale(0.5f, 0.5f, 1f);

	private static readonly Color NightTint = new Color(18, 22, 58);

	private static readonly Color RainTint = new Color(70, 96, 150);

	private readonly string _root;

	private readonly string _townRoot;

	private readonly ILog _log;

	private readonly Dictionary<string, Texture2D> _cache = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);

	private readonly Dictionary<string, int> _missingUntilTick = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

	private readonly List<string> _lruOrder = new List<string>();

	private readonly Queue<Texture2D> _pendingDispose = new Queue<Texture2D>();

	private readonly HashSet<Texture2D> _pendingDisposeSet = new HashSet<Texture2D>();

	private readonly Color[] _pixelBuffer = new Color[Width * Height];

	private readonly SemaphoreSlim _ioLock = new SemaphoreSlim(1, 1);

	private bool _disposed;

	private RenderTarget2D? _pooledTarget;

	private GraphicsDevice? _targetDevice;

	private SpriteBatch? _batch;

	private GraphicsDevice? _batchDevice;

	private string? _activeFolder;

	public PolaroidCapture(string modDirectory, ILog log)
	{
		_root = Path.Combine(modDirectory, "Data", "polaroid-wall");
		_townRoot = Path.Combine(modDirectory, "Data", "town-photos");
		_log = log ?? NullLog.Instance;
	}

	private string Folder => Path.Combine(_root, ResolveSaveFolder());

	private string TownFolder => Path.Combine(_townRoot, ResolveSaveFolder());

	/// <summary>抓拍以情侣中点为中心的 320x224 拍立得照片，写入缓存并异步保存 PNG。</summary>
	public Texture2D? CaptureScene(GameLocation? location, Vector2 midpointWorld, FormalVenueId venue, NPC? npc, string entryId, out string fileName)
	{
		string cleanId = string.IsNullOrWhiteSpace(entryId) ? PolaroidBook.NewId(npc?.Name, 1) : entryId.Trim();
		fileName = NormalizeFileName(cleanId);

		GraphicsDevice? device = Game1.graphics?.GraphicsDevice;
		if (device == null || device.IsDisposed)
		{
			return null;
		}

		EnsureSameSaveFolder();
		Texture2D? photo = location != null && ReferenceEquals(location, Game1.currentLocation)
			? TryRenderWorldToTexture(device, location, midpointWorld)
			: null;
		if (photo == null)
		{
			photo = RenderFallbackPostcard(device, venue, npc);
		}

		string cacheKey = PolaroidCacheKey(fileName);
		_missingUntilTick.Remove(cacheKey);
		RememberInCache(cacheKey, photo);
		SavePngAsync(Folder, fileName, photo);
		return photo;
	}

	/// <summary>
	/// 抓拍或纯 CPU 合成 320x224 小镇实景照片：
	/// 仅在绘制外（UpdateTicked/TimeChanged/命令）调用；同地图且允许现场抓拍时走安全池化 RT，
	/// 否则或黑帧时直接纯 CPU 合成 1–4 人复古拍立得明信片，并原子落盘至 Data/town-photos/{saveFolder}/{fileName}。
	/// </summary>
	public Texture2D? CaptureTownPhoto(
		GameLocation? location,
		Vector2 centerWorld,
		IReadOnlyList<NPC> subjects,
		string locationName,
		string entryId,
		out string fileName,
		out byte[]? pngBytes,
		bool allowLiveWorldCapture = true)
	{
		string cleanId = string.IsNullOrWhiteSpace(entryId)
			? $"town_{Guid.NewGuid().ToString("N")[..8]}"
			: entryId.Trim();
		fileName = NormalizeFileName(cleanId);
		pngBytes = null;

		GraphicsDevice? device = Game1.graphics?.GraphicsDevice;
		if (device == null || device.IsDisposed)
		{
			return null;
		}

		EnsureSameSaveFolder();
		Texture2D? photo = null;
		if (allowLiveWorldCapture && location != null && ReferenceEquals(location, Game1.currentLocation))
		{
			photo = TryRenderWorldToTexture(device, location, centerWorld);
		}

		if (photo == null)
		{
			string locKey = !string.IsNullOrWhiteSpace(locationName)
				? locationName
				: location?.NameOrUniqueName ?? Game1.currentLocation?.NameOrUniqueName ?? "Town";
			photo = RenderTownPostcard(device, locKey, Game1.currentSeason ?? "spring", subjects);
		}

		pngBytes = EncodePng(photo, fileName);
		string cacheKey = TownCacheKey(fileName);
		_missingUntilTick.Remove(cacheKey);
		RememberInCache(cacheKey, photo);
		if (pngBytes is { Length: > 0 })
		{
			WriteBytesAtomic(TownFolder, fileName, pngBytes);
		}
		return photo;
	}

	/// <summary>按文件名从 LRU 缓存或磁盘读取约会拍立得墙纹理。</summary>
	public Texture2D? GetTexture(string? fileName)
		=> LoadCachedTexture(Folder, PolaroidCachePrefix, fileName);

	/// <summary>按文件名从 LRU 缓存或磁盘读取小镇实景相册纹理。</summary>
	public Texture2D? GetTownPhotoTexture(string? fileName)
		=> LoadCachedTexture(TownFolder, TownCachePrefix, fileName);

	/// <summary>检查指定小镇实景照片是否已落盘（不触发 GPU 解码；命中短时负缓存时跳过磁盘 IO）。</summary>
	public bool HasTownPhotoFile(string? fileName)
	{
		if (string.IsNullOrWhiteSpace(fileName) || _disposed)
		{
			return false;
		}
		EnsureSameSaveFolder();
		string key = NormalizeFileName(fileName);
		string cacheKey = TownCacheKey(key);
		int nowTick = Game1.ticks;
		if (IsNegativelyCached(cacheKey, nowTick))
		{
			return false;
		}
		try
		{
			if (File.Exists(Path.Combine(TownFolder, key)))
			{
				return true;
			}
			RememberMissing(cacheKey, nowTick);
			return false;
		}
		catch
		{
			return false;
		}
	}

	/// <summary>读取小镇实景照片原始 PNG 字节流（供联机 8 KB 分片推送）。</summary>
	public bool TryReadTownPhotoBytes(string? fileName, out byte[] bytes)
	{
		bytes = Array.Empty<byte>();
		if (string.IsNullOrWhiteSpace(fileName) || _disposed)
		{
			return false;
		}
		string key = NormalizeFileName(fileName);
		bool locked = false;
		try
		{
			_ioLock.Wait();
			locked = true;
			string fullPath = Path.Combine(TownFolder, key);
			if (!File.Exists(fullPath))
			{
				return false;
			}
			byte[] data = File.ReadAllBytes(fullPath);
			if (data.Length == 0)
			{
				return false;
			}
			bytes = data;
			return true;
		}
		catch (ObjectDisposedException)
		{
			return false;
		}
		catch (Exception ex)
		{
			_log.Debug($"读取小镇照片字节 {key} 失败：{ex.Message}");
			return false;
		}
		finally
		{
			if (locked)
			{
				try { _ioLock.Release(); } catch (ObjectDisposedException) { }
			}
		}
	}

	/// <summary>将联机收齐并校验完 SHA-256 的外部 PNG 字节原子写入小镇相册目录（.tmp 后原子替换）。</summary>
	public bool SaveExternalTownPhotoAtomic(string fileName, byte[] pngBytes)
	{
		if (string.IsNullOrWhiteSpace(fileName) || pngBytes == null || pngBytes.Length == 0 || _disposed)
		{
			return false;
		}
		EnsureSameSaveFolder();
		string key = NormalizeFileName(fileName);
		bool ok = WriteBytesAtomic(TownFolder, key, pngBytes);
		if (ok)
		{
			string cacheKey = TownCacheKey(key);
			_missingUntilTick.Remove(cacheKey);
			InvalidateCacheKeyDeferred(cacheKey);
		}
		return ok;
	}

	/// <summary>删除已被相册 LRU 淘汰的小镇实景照片文件，并延迟释放对应纹理缓存。</summary>
	public bool DeleteTownPhotoFile(string? fileName)
	{
		if (string.IsNullOrWhiteSpace(fileName) || _disposed)
		{
			return false;
		}
		string key = NormalizeFileName(fileName);
		InvalidateCacheKeyDeferred(TownCacheKey(key));
		bool locked = false;
		try
		{
			_ioLock.Wait();
			locked = true;
			string fullPath = Path.Combine(TownFolder, key);
			if (File.Exists(fullPath))
			{
				File.Delete(fullPath);
				return true;
			}
			return false;
		}
		catch (ObjectDisposedException)
		{
			return false;
		}
		catch (Exception ex)
		{
			_log.Debug($"清理淘汰小镇照片 {key} 失败：{ex.Message}");
			return false;
		}
		finally
		{
			if (locked)
			{
				try { _ioLock.Release(); } catch (ObjectDisposedException) { }
			}
		}
	}

	/// <summary>将小镇实景照片原子复制到农舍拍立得回忆墙目录，支持一键钉上农舍北墙。</summary>
	public bool CopyTownPhotoToPolaroidWall(string townFileName, string polaroidFileName)
	{
		if (string.IsNullOrWhiteSpace(townFileName) || string.IsNullOrWhiteSpace(polaroidFileName) || _disposed)
		{
			return false;
		}
		EnsureSameSaveFolder();
		string srcKey = NormalizeFileName(townFileName);
		string dstKey = NormalizeFileName(polaroidFileName);
		bool locked = false;
		string? tmpPath = null;
		try
		{
			_ioLock.Wait();
			locked = true;
			string srcPath = Path.Combine(TownFolder, srcKey);
			if (!File.Exists(srcPath))
			{
				return false;
			}
			string dstDir = Folder;
			Directory.CreateDirectory(dstDir);
			string dstPath = Path.Combine(dstDir, dstKey);
			tmpPath = dstPath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
			File.Copy(srcPath, tmpPath, overwrite: true);
			File.Move(tmpPath, dstPath, overwrite: true);
			tmpPath = null;
			string dstCacheKey = PolaroidCacheKey(dstKey);
			_missingUntilTick.Remove(dstCacheKey);
			InvalidateCacheKeyDeferred(dstCacheKey);
			return true;
		}
		catch (ObjectDisposedException)
		{
			return false;
		}
		catch (Exception ex)
		{
			_log.Warn($"复制小镇照片 {srcKey} 到拍立得墙 {dstKey} 失败：{ex.Message}");
			return false;
		}
		finally
		{
			if (tmpPath != null)
			{
				try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
			}
			if (locked)
			{
				try { _ioLock.Release(); } catch (ObjectDisposedException) { }
			}
		}
	}

	/// <summary>在 UpdateTicked 绘制外安全释放被 LRU 淘汰或刷新的旧纹理，彻底杜绝绘制期 ObjectDisposedException。</summary>
	public void DrainDeferredDisposals()
	{
		while (_pendingDispose.Count > 0)
		{
			Texture2D tex = _pendingDispose.Dequeue();
			_pendingDisposeSet.Remove(tex);
			if (!tex.IsDisposed)
			{
				try
				{
					tex.Dispose();
				}
				catch
				{
				}
			}
		}
	}

	/// <summary>检测抓拍缓冲是否超过 92% 为近黑像素（r+g+b &lt; 18）。</summary>
	public static bool IsBlackFrame(Color[]? pixels)
	{
		if (pixels == null || pixels.Length == 0)
		{
			return true;
		}
		int blackCount = 0;
		for (int i = 0; i < pixels.Length; i++)
		{
			Color c = pixels[i];
			if (c.A == 0 || c.R + c.G + c.B < BlackSumThreshold)
			{
				blackCount++;
			}
		}
		return (double)blackCount / pixels.Length > BlackPixelRatioThreshold;
	}

	/// <summary>CPU 合成复古明信片兜底图：场地天色/木质配色 + 村民立绘头像 + 暖色相框。</summary>
	public static Texture2D RenderFallbackPostcard(GraphicsDevice gd, FormalVenueId venue, NPC? npc)
	{
		(Color skyTop, Color skyBottom, Color groundTop, Color groundBottom, Color accent) = GetVenuePalette(venue);
		Color[] pixels = new Color[Width * Height];
		PaintPostcardBackdrop(pixels, skyTop, skyBottom, groundTop, groundBottom, accent, padSide: 10, padTop: 10, padBottom: 24, isIndoor: venue is FormalVenueId.SaloonBilliards or FormalVenueId.RainyMuseum);

		// 角落点缀星光/光斑
		DrawSoftDisc(pixels, Width - 58, 10 + 34, 16, accent, padSide: 10, padTop: 10, padBottom: 24);
		BlitNpcPortrait(pixels, npc);

		Texture2D card = new Texture2D(gd, Width, Height);
		card.SetData(pixels);
		return card;
	}

	/// <summary>
	/// 纯 CPU 合成 320x224 多人复古拍立得明信片：
	/// 按季节与地点色调铺底 + 暖奶油相框 + 柔光点缀 + 将 1–4 位参与者立绘缩放至 72–96px 居中并排绘制（2–4 人绝不溢出）。
	/// </summary>
	public static Texture2D RenderTownPostcard(
		GraphicsDevice gd,
		string? locationName,
		string? season,
		IReadOnlyList<NPC>? subjects)
	{
		const int padSide = 8;
		const int padTop = 10;
		const int padBottom = 26;

		(Color skyTop, Color skyBottom, Color groundTop, Color groundBottom, Color accent, bool isIndoor) =
			GetTownLocationPalette(locationName, season, Game1.timeOfDay);

		Color[] pixels = new Color[Width * Height];
		PaintPostcardBackdrop(pixels, skyTop, skyBottom, groundTop, groundBottom, accent, padSide, padTop, padBottom, isIndoor);

		// 柔光太阳 / 吊灯与微光散景
		DrawSoftDisc(pixels, Width - 52, padTop + 32, 18, accent, padSide, padTop, padBottom);
		DrawSoftDisc(pixels, 54, padTop + 28, 9, Color.Lerp(accent, Color.White, 0.35f), padSide, padTop, padBottom);
		DrawSoftDisc(pixels, Width - 96, padTop + 50, 6, Color.Lerp(accent, Color.White, 0.5f), padSide, padTop, padBottom);

		// 收集 1–4 位去重有效参与者立绘
		List<Texture2D> portraits = CollectSubjectPortraits(subjects, maxCount: 4);
		if (portraits.Count > 0)
		{
			(int destSize, int gap) = portraits.Count switch
			{
				1 => (96, 0),
				2 => (92, 18),
				3 => (84, 10),
				_ => (72, 3)
			};

			int count = portraits.Count;
			int totalW = count * destSize + (count - 1) * gap;
			int startX = (Width - totalW) / 2;
			int baseY = Height - padBottom - 7 - destSize;

			for (int i = 0; i < count; i++)
			{
				int px = startX + i * (destSize + gap);
				int stagger = count >= 3 && (i == 1 || (count == 4 && i == 2)) ? -3 : 0;
				int py = Math.Clamp(baseY + stagger, padTop + 4, Height - padBottom - destSize - 3);
				BlitFramedPortrait(pixels, portraits[i], px, py, destSize, padSide, padTop, padBottom);
			}
		}

		Texture2D card = new Texture2D(gd, Width, Height);
		card.SetData(pixels);
		return card;
	}

	public void DisposeAll()
	{
		foreach (Texture2D tex in _cache.Values)
		{
			if (!tex.IsDisposed)
			{
				try { tex.Dispose(); } catch { }
			}
		}
		_cache.Clear();
		_missingUntilTick.Clear();
		_lruOrder.Clear();
		DrainDeferredDisposals();

		if (_pooledTarget != null && !_pooledTarget.IsDisposed)
		{
			try { _pooledTarget.Dispose(); } catch { }
		}
		_pooledTarget = null;
		_targetDevice = null;

		if (_batch != null && !_batch.IsDisposed)
		{
			try { _batch.Dispose(); } catch { }
		}
		_batch = null;
		_batchDevice = null;
		_activeFolder = null;
	}

	public void Dispose()
	{
		_disposed = true;
		DisposeAll();
		_ioLock.Dispose();
	}

	private Texture2D? LoadCachedTexture(string directory, string cachePrefix, string? fileName)
	{
		if (string.IsNullOrWhiteSpace(fileName) || _disposed)
		{
			return null;
		}
		EnsureSameSaveFolder();
		string key = NormalizeFileName(fileName);
		string cacheKey = cachePrefix + key;
		if (_cache.TryGetValue(cacheKey, out Texture2D? cached))
		{
			if (!cached.IsDisposed)
			{
				TouchLru(cacheKey);
				return cached;
			}
			_cache.Remove(cacheKey);
			RemoveFromLru(cacheKey);
		}

		int nowTick = Game1.ticks;
		if (IsNegativelyCached(cacheKey, nowTick))
		{
			return null;
		}

		GraphicsDevice? device = Game1.graphics?.GraphicsDevice;
		if (device == null || device.IsDisposed)
		{
			return null;
		}

		Texture2D? loaded = null;
		bool fileMissing = false;
		bool locked = false;
		try
		{
			if (_disposed)
			{
				return null;
			}
			_ioLock.Wait();
			locked = true;
			string fullPath = Path.Combine(directory, key);
			if (File.Exists(fullPath))
			{
				using FileStream stream = File.OpenRead(fullPath);
				loaded = Texture2D.FromStream(device, stream);
			}
			else
			{
				fileMissing = true;
			}
		}
		catch (Exception ex)
		{
			_log.Debug($"读取拍立得照片 {key} 失败：{ex.Message}");
		}
		finally
		{
			if (locked)
			{
				try { _ioLock.Release(); } catch (ObjectDisposedException) { }
			}
		}

		if (loaded != null)
		{
			_missingUntilTick.Remove(cacheKey);
			RememberInCache(cacheKey, loaded);
		}
		else if (fileMissing)
		{
			RememberMissing(cacheKey, nowTick);
		}
		return loaded;
	}

	private Texture2D? TryRenderWorldToTexture(GraphicsDevice device, GameLocation? location, Vector2 midpointWorld)
	{
		Map? map = location?.Map;
		if (location == null || !ReferenceEquals(location, Game1.currentLocation) || map == null || Game1.mapDisplayDevice == null)
		{
			return null;
		}

		Layer? back = map.GetLayer("Back");
		int mapW = Math.Max(CaptureWorldWidth, (back?.LayerWidth ?? 0) * 64);
		int mapH = Math.Max(CaptureWorldHeight, (back?.LayerHeight ?? 0) * 64);
		int vx = Math.Clamp((int)midpointWorld.X - CaptureWorldWidth / 2, 0, Math.Max(0, mapW - CaptureWorldWidth));
		int vy = Math.Clamp((int)midpointWorld.Y - CaptureWorldHeight / 2, 0, Math.Max(0, mapH - CaptureWorldHeight));
		xTile.Dimensions.Rectangle view = new xTile.Dimensions.Rectangle(vx, vy, CaptureWorldWidth, CaptureWorldHeight);

		RenderTargetBinding[] previousTargets = device.GetRenderTargets();
		Viewport prevDeviceViewport = device.Viewport;
		xTile.Dimensions.Rectangle previousView = Game1.viewport;
		bool beganScene = false;
		try
		{
			RenderTarget2D target = EnsureTarget(device);
			SpriteBatch batch = EnsureBatch(device);
			map.LoadTileSheets(Game1.mapDisplayDevice);

			device.SetRenderTarget(target);
			device.Clear(Color.Black);
			Game1.viewport = view;
			Game1.mapDisplayDevice.BeginScene(batch);
			beganScene = true;

			DrawLocationScaled(batch, location, view);
			Game1.mapDisplayDevice.EndScene();
			beganScene = false;

			RestoreRenderTargets(device, previousTargets);
			device.Viewport = prevDeviceViewport;

			target.GetData(_pixelBuffer);
			if (IsBlackFrame(_pixelBuffer))
			{
				_log.Debug($"拍立得抓拍 {location.NameOrUniqueName} 为全黑帧，自动切换复古明信片兜底。");
				return null;
			}

			Texture2D result = new Texture2D(device, Width, Height);
			result.SetData(_pixelBuffer);
			return result;
		}
		catch (Exception ex)
		{
			_log.Debug($"拍立得抓拍 {location.NameOrUniqueName} 失败，改用明信片兜底：{ex.Message}");
			return null;
		}
		finally
		{
			if (beganScene)
			{
				try { Game1.mapDisplayDevice.EndScene(); } catch { }
			}
			Game1.viewport = previousView;
			RestoreRenderTargets(device, previousTargets);
			device.Viewport = prevDeviceViewport;
		}
	}

	private static void RestoreRenderTargets(GraphicsDevice device, RenderTargetBinding[] previousTargets)
	{
		if (previousTargets is { Length: > 0 })
		{
			device.SetRenderTargets(previousTargets);
		}
		else
		{
			device.SetRenderTarget(null);
		}
	}

	private void DrawLocationScaled(SpriteBatch b, GameLocation place, xTile.Dimensions.Rectangle view)
	{
		Pass(b, SpriteSortMode.Deferred, () => place.drawBackground(b));
		foreach (var layer in place.backgroundLayers)
		{
			Pass(b, SpriteSortMode.Texture, () => DrawLayer(layer.Key, view, -1f));
		}
		Pass(b, SpriteSortMode.Deferred, () => place.drawWater(b));
		Pass(b, SpriteSortMode.FrontToBack, () => place.drawFloorDecorations(b));
		Pass(b, SpriteSortMode.Deferred, () =>
		{
			if (!place.shouldHideCharacters())
			{
				foreach (NPC c in place.characters)
				{
					if (c != null && !c.swimming.Value && !c.HideShadow && !c.IsInvisible)
					{
						c.DrawShadow(b);
					}
				}
			}
			for (int i = 0; i < place.buildingLayers.Count; i++)
			{
				float depth = place.buildingLayers.Count > 1 ? 0.1f * i / (place.buildingLayers.Count - 1) : 0f;
				DrawLayer(place.buildingLayers[i].Key, view, depth);
			}
		});
		Pass(b, SpriteSortMode.FrontToBack, () =>
		{
			place.draw(b);
			for (int i = 0; i < place.frontLayers.Count; i++)
			{
				float depth = 64f + (place.frontLayers.Count > 1 ? 0.1f * i / (place.frontLayers.Count - 1) : 0f);
				DrawLayer(place.frontLayers[i].Key, view, depth);
			}
			place.drawAboveFrontLayer(b);
		});
		foreach (var layer in place.alwaysFrontLayers)
		{
			Pass(b, SpriteSortMode.Texture, () => DrawLayer(layer.Key, view, -1f));
		}
		Pass(b, SpriteSortMode.Deferred, () =>
		{
			Rectangle frame = new Rectangle(0, 0, CaptureWorldWidth, CaptureWorldHeight);
			int now = Utility.ConvertTimeToMinutes(Game1.timeOfDay);
			int dusk = Utility.ConvertTimeToMinutes(Game1.getStartingToGetDarkTime(place));
			int night = Utility.ConvertTimeToMinutes(Game1.getTrulyDarkTime(place));
			if (place.IsOutdoors)
			{
				float depth = Math.Clamp((now - dusk) / (float)Math.Max(1, night - dusk), 0f, 1f);
				if (depth > 0f)
				{
					b.Draw(Game1.staminaRect, frame, NightTint * (depth * 0.45f));
				}
				if (place.IsRainingHere())
				{
					b.Draw(Game1.staminaRect, frame, RainTint * 0.16f);
				}
			}
		});
	}

	private static void DrawLayer(Layer layer, xTile.Dimensions.Rectangle view, float depth)
		=> layer.Draw(Game1.mapDisplayDevice, view, xTile.Dimensions.Location.Origin, false, 4, depth);

	private void Pass(SpriteBatch b, SpriteSortMode mode, Action draw)
	{
		b.Begin(mode, BlendState.AlphaBlend, SamplerState.PointClamp, null, null, null, ScaleHalf);
		try
		{
			draw();
		}
		catch (Exception ex)
		{
			_log.Debug($"拍立得绘制图层跳过：{ex.Message}");
		}
		finally
		{
			try
			{
				b.End();
			}
			catch (Exception ex)
			{
				_log.Debug($"拍立得结束绘制批次跳过：{ex.Message}");
			}
		}
	}

	private RenderTarget2D EnsureTarget(GraphicsDevice device)
	{
		if (_pooledTarget == null || _pooledTarget.IsDisposed || _targetDevice != device)
		{
			if (_pooledTarget != null && !_pooledTarget.IsDisposed)
			{
				_pooledTarget.Dispose();
			}
			_pooledTarget = new RenderTarget2D(device, Width, Height, false, SurfaceFormat.Color, DepthFormat.None);
			_targetDevice = device;
		}
		return _pooledTarget;
	}

	private SpriteBatch EnsureBatch(GraphicsDevice device)
	{
		if (_batch == null || _batch.IsDisposed || _batchDevice != device)
		{
			if (_batch != null && !_batch.IsDisposed)
			{
				_batch.Dispose();
			}
			_batch = new SpriteBatch(device);
			_batchDevice = device;
		}
		return _batch;
	}

	private byte[]? EncodePng(Texture2D texture, string fileName)
	{
		try
		{
			using MemoryStream ms = new MemoryStream(16384);
			texture.SaveAsPng(ms, texture.Width, texture.Height);
			return ms.ToArray();
		}
		catch (Exception ex)
		{
			_log.Warn($"编码拍立得照片 {fileName} 失败：{ex.Message}");
			return null;
		}
	}

	private bool WriteBytesAtomic(string folder, string fileName, byte[] pngBytes)
	{
		if (_disposed)
		{
			return false;
		}
		bool locked = false;
		string? tmpPath = null;
		try
		{
			_ioLock.Wait();
			locked = true;
			Directory.CreateDirectory(folder);
			string fullPath = Path.Combine(folder, fileName);
			tmpPath = fullPath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
			File.WriteAllBytes(tmpPath, pngBytes);
			File.Move(tmpPath, fullPath, overwrite: true);
			tmpPath = null;
			return true;
		}
		catch (ObjectDisposedException)
		{
			return false;
		}
		catch (Exception ex)
		{
			_log.Warn($"原子保存拍立得照片 {fileName} 失败：{ex.Message}");
			return false;
		}
		finally
		{
			if (tmpPath != null)
			{
				try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
			}
			if (locked)
			{
				try { _ioLock.Release(); } catch (ObjectDisposedException) { }
			}
		}
	}

	private void SavePngAsync(string folder, string fileName, Texture2D texture)
	{
		byte[]? pngBytes = EncodePng(texture, fileName);
		if (pngBytes == null || pngBytes.Length == 0)
		{
			return;
		}
		string fullPath = Path.Combine(folder, fileName);
		_ = Task.Run(async () =>
		{
			if (_disposed)
			{
				return;
			}
			bool locked = false;
			string? tmpPath = null;
			try
			{
				await _ioLock.WaitAsync().ConfigureAwait(false);
				locked = true;
				Directory.CreateDirectory(folder);
				tmpPath = fullPath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
				await File.WriteAllBytesAsync(tmpPath, pngBytes).ConfigureAwait(false);
				File.Move(tmpPath, fullPath, overwrite: true);
				tmpPath = null;
			}
			catch (ObjectDisposedException)
			{
				// 实例已释放时静默退出。
			}
			catch (Exception ex)
			{
				_log.Warn($"异步保存拍立得照片 {fileName} 失败：{ex.Message}");
			}
			finally
			{
				if (tmpPath != null)
				{
					try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
				}
				if (locked)
				{
					try { _ioLock.Release(); } catch (ObjectDisposedException) { }
				}
			}
		});
	}

	private void EnsureSameSaveFolder()
	{
		string current = ResolveSaveFolder();
		if (string.Equals(_activeFolder, current, StringComparison.OrdinalIgnoreCase))
		{
			return;
		}
		foreach (Texture2D tex in _cache.Values)
		{
			QueueDeferredDispose(tex);
		}
		_cache.Clear();
		_missingUntilTick.Clear();
		_lruOrder.Clear();
		_activeFolder = current;
	}

	private void RememberInCache(string cacheKey, Texture2D tex)
	{
		_missingUntilTick.Remove(cacheKey);
		if (_cache.TryGetValue(cacheKey, out Texture2D? existing) && !ReferenceEquals(existing, tex))
		{
			QueueDeferredDispose(existing);
		}
		_cache[cacheKey] = tex;
		TouchLru(cacheKey);
		while (_lruOrder.Count > MaxCached)
		{
			string oldest = _lruOrder[0];
			_lruOrder.RemoveAt(0);
			if (_cache.Remove(oldest, out Texture2D? oldTex))
			{
				QueueDeferredDispose(oldTex);
			}
		}
	}

	private void InvalidateCacheKeyDeferred(string cacheKey)
	{
		RemoveFromLru(cacheKey);
		if (_cache.Remove(cacheKey, out Texture2D? existing))
		{
			QueueDeferredDispose(existing);
		}
	}

	private void QueueDeferredDispose(Texture2D? tex)
	{
		if (tex == null || tex.IsDisposed)
		{
			return;
		}
		if (_pendingDisposeSet.Add(tex))
		{
			_pendingDispose.Enqueue(tex);
		}
	}

	private void TouchLru(string cacheKey)
	{
		RemoveFromLru(cacheKey);
		_lruOrder.Add(cacheKey);
	}

	private void RemoveFromLru(string cacheKey)
	{
		int idx = _lruOrder.IndexOf(cacheKey);
		if (idx >= 0)
		{
			_lruOrder.RemoveAt(idx);
			return;
		}
		for (int i = _lruOrder.Count - 1; i >= 0; i--)
		{
			if (string.Equals(_lruOrder[i], cacheKey, StringComparison.OrdinalIgnoreCase))
			{
				_lruOrder.RemoveAt(i);
			}
		}
	}

	private bool IsNegativelyCached(string cacheKey, int nowTick)
	{
		if (!_missingUntilTick.TryGetValue(cacheKey, out int retryTick))
		{
			return false;
		}
		int remaining = retryTick - nowTick;
		if (remaining > 0 && remaining <= MissingCacheTtlTicks)
		{
			return true;
		}
		_missingUntilTick.Remove(cacheKey);
		return false;
	}

	private void RememberMissing(string cacheKey, int nowTick)
	{
		if (_missingUntilTick.Count >= MaxMissingCacheEntries)
		{
			_missingUntilTick.Clear();
		}
		_missingUntilTick[cacheKey] = nowTick + MissingCacheTtlTicks;
	}

	private static string PolaroidCacheKey(string normalizedFileName) => PolaroidCachePrefix + normalizedFileName;

	private static string TownCacheKey(string normalizedFileName) => TownCachePrefix + normalizedFileName;

	private static string NormalizeFileName(string fileName)
	{
		string name = Path.GetFileName(fileName.Trim());
		bool hasInvalid = false;
		for (int i = 0; i < name.Length; i++)
		{
			if (InvalidFileNameChars.Contains(name[i]))
			{
				hasInvalid = true;
				break;
			}
		}
		if (hasInvalid)
		{
			StringBuilder sb = new StringBuilder(name.Length);
			for (int i = 0; i < name.Length; i++)
			{
				char c = name[i];
				if (!InvalidFileNameChars.Contains(c))
				{
					sb.Append(c);
				}
			}
			name = sb.ToString().Trim();
		}
		if (string.IsNullOrWhiteSpace(name) || name == "." || name == ".." || string.Equals(name, ".png", StringComparison.OrdinalIgnoreCase))
		{
			name = "polaroid";
		}
		return name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? name : name + ".png";
	}

	private static string ResolveSaveFolder()
	{
		string candidate = !string.IsNullOrWhiteSpace(Constants.SaveFolderName)
			? Constants.SaveFolderName
			: !string.IsNullOrWhiteSpace(Constants.CurrentSavePath)
				? Path.GetFileName(Constants.CurrentSavePath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
				: $"save_{Game1.uniqueIDForThisGame}";

		if (string.IsNullOrWhiteSpace(candidate))
		{
			candidate = $"save_{Game1.uniqueIDForThisGame}";
		}
		bool hasInvalid = false;
		for (int i = 0; i < candidate.Length; i++)
		{
			if (InvalidFileNameChars.Contains(candidate[i]))
			{
				hasInvalid = true;
				break;
			}
		}
		if (!hasInvalid)
		{
			return candidate;
		}
		StringBuilder sb = new StringBuilder(candidate.Length);
		for (int i = 0; i < candidate.Length; i++)
		{
			char c = candidate[i];
			sb.Append(InvalidFileNameChars.Contains(c) ? '_' : c);
		}
		return sb.ToString();
	}

	private static (Color SkyTop, Color SkyBottom, Color GroundTop, Color GroundBottom, Color Accent) GetVenuePalette(FormalVenueId venue) => venue switch
	{
		FormalVenueId.SaloonBilliards => (new Color(74, 41, 29), new Color(138, 76, 44), new Color(46, 112, 68), new Color(89, 52, 32), new Color(255, 206, 120)),
		FormalVenueId.BeachSunset => (new Color(122, 74, 134), new Color(244, 146, 98), new Color(48, 108, 168), new Color(216, 182, 124), new Color(255, 224, 142)),
		FormalVenueId.WoodsPicnic => (new Color(44, 96, 62), new Color(118, 174, 96), new Color(72, 136, 64), new Color(196, 86, 86), new Color(246, 236, 168)),
		FormalVenueId.RainyMuseum => (new Color(68, 84, 108), new Color(116, 138, 164), new Color(144, 102, 64), new Color(96, 66, 42), new Color(238, 212, 148)),
		FormalVenueId.IslandGetaway => (new Color(52, 168, 214), new Color(152, 224, 236), new Color(36, 148, 172), new Color(234, 210, 152), new Color(255, 236, 160)),
		_ => (new Color(122, 74, 134), new Color(244, 146, 98), new Color(48, 108, 168), new Color(216, 182, 124), new Color(255, 224, 142))
	};

	private static (Color SkyTop, Color SkyBottom, Color GroundTop, Color GroundBottom, Color Accent, bool IsIndoor) GetTownLocationPalette(
		string? locationName,
		string? season,
		int timeOfDay)
	{
		string loc = (locationName ?? "").Trim();
		string s = (season ?? "spring").Trim().ToLowerInvariant();

		if (loc.Equals("Saloon", StringComparison.OrdinalIgnoreCase))
		{
			return (new Color(78, 42, 30), new Color(146, 82, 46), new Color(114, 68, 42), new Color(76, 44, 28), new Color(255, 212, 128), true);
		}
		if (loc.Equals("FarmHouse", StringComparison.OrdinalIgnoreCase)
			|| loc.Equals("SeedShop", StringComparison.OrdinalIgnoreCase)
			|| loc.Equals("HaleyHouse", StringComparison.OrdinalIgnoreCase)
			|| loc.Equals("CommunityCenter", StringComparison.OrdinalIgnoreCase)
			|| loc.Equals("ArchaeologyHouse", StringComparison.OrdinalIgnoreCase))
		{
			return (new Color(112, 86, 68), new Color(176, 140, 104), new Color(146, 106, 68), new Color(102, 72, 46), new Color(252, 226, 164), true);
		}
		if (loc.StartsWith("Island", StringComparison.OrdinalIgnoreCase))
		{
			return (new Color(44, 162, 214), new Color(148, 224, 238), new Color(38, 150, 174), new Color(234, 208, 148), new Color(255, 238, 164), false);
		}
		if (loc.Equals("Desert", StringComparison.OrdinalIgnoreCase) || loc.Equals("DesertFestival", StringComparison.OrdinalIgnoreCase))
		{
			return (new Color(98, 154, 214), new Color(242, 194, 132), new Color(224, 174, 104), new Color(192, 134, 76), new Color(255, 232, 152), false);
		}
		if (loc.Equals("Beach", StringComparison.OrdinalIgnoreCase))
		{
			return timeOfDay >= 1700
				? (new Color(114, 72, 136), new Color(244, 152, 102), new Color(54, 114, 172), new Color(220, 186, 132), new Color(255, 226, 146), false)
				: (new Color(64, 148, 214), new Color(162, 218, 240), new Color(46, 124, 182), new Color(228, 204, 148), new Color(255, 238, 174), false);
		}
		if (loc.Equals("Mountain", StringComparison.OrdinalIgnoreCase) || loc.Equals("Forest", StringComparison.OrdinalIgnoreCase) || loc.Equals("Woods", StringComparison.OrdinalIgnoreCase))
		{
			(Color st, Color sb, Color gt, Color gb, Color ac) = s switch
			{
				"summer" => (new Color(52, 134, 188), new Color(144, 204, 212), new Color(62, 132, 72), new Color(42, 92, 54), new Color(252, 236, 158)),
				"fall" => (new Color(116, 112, 154), new Color(232, 168, 114), new Color(178, 104, 54), new Color(122, 68, 42), new Color(254, 214, 134)),
				"winter" => (new Color(86, 124, 168), new Color(184, 210, 232), new Color(214, 228, 238), new Color(166, 192, 212), new Color(244, 248, 255)),
				_ => (new Color(74, 146, 192), new Color(164, 216, 214), new Color(82, 152, 86), new Color(56, 114, 68), new Color(255, 228, 186))
			};
			return (st, sb, gt, gb, ac, false);
		}

		// 默认：小镇广场 / 农场四季经典柔和配色
		(Color sTop, Color sBot, Color gTop, Color gBot, Color acc) = s switch
		{
			"summer" => (new Color(66, 154, 222), new Color(166, 222, 244), new Color(114, 176, 86), new Color(196, 168, 114), new Color(255, 236, 148)),
			"fall" => (new Color(124, 118, 164), new Color(242, 174, 116), new Color(198, 128, 66), new Color(148, 92, 54), new Color(255, 216, 138)),
			"winter" => (new Color(92, 132, 178), new Color(192, 216, 236), new Color(220, 232, 242), new Color(176, 198, 218), new Color(252, 246, 224)),
			_ => (new Color(98, 168, 220), new Color(204, 228, 240), new Color(118, 182, 98), new Color(194, 166, 126), new Color(255, 218, 226))
		};

		if (timeOfDay >= 1800)
		{
			sTop = Color.Lerp(sTop, new Color(46, 48, 96), 0.52f);
			sBot = Color.Lerp(sBot, new Color(216, 134, 98), 0.45f);
			gTop = Color.Lerp(gTop, new Color(58, 60, 82), 0.35f);
			gBot = Color.Lerp(gBot, new Color(42, 42, 62), 0.38f);
			acc = new Color(255, 218, 138);
		}

		return (sTop, sBot, gTop, gBot, acc, false);
	}

	private static void PaintPostcardBackdrop(
		Color[] pixels,
		Color skyTop,
		Color skyBottom,
		Color groundTop,
		Color groundBottom,
		Color accent,
		int padSide,
		int padTop,
		int padBottom,
		bool isIndoor)
	{
		Color outerEdge = new Color(216, 202, 178);
		Color frameColor = new Color(248, 241, 227);
		Color innerBorder = new Color(202, 182, 152);
		int innerW = Width - padSide * 2;
		int innerH = Height - padTop - padBottom;
		int horizonY = padTop + innerH * 56 / 100;
		float cx = Width * 0.5f;
		float cy = padTop + innerH * 0.5f;
		float maxDist = MathF.Sqrt((innerW * 0.5f) * (innerW * 0.5f) + (innerH * 0.5f) * (innerH * 0.5f));

		for (int y = 0; y < Height; y++)
		{
			for (int x = 0; x < Width; x++)
			{
				int idx = y * Width + x;
				if (x == 0 || y == 0 || x == Width - 1 || y == Height - 1)
				{
					pixels[idx] = outerEdge;
					continue;
				}
				if (x < padSide || x >= Width - padSide || y < padTop || y >= Height - padBottom)
				{
					pixels[idx] = frameColor;
					continue;
				}
				if (x == padSide || x == Width - padSide - 1 || y == padTop || y == Height - padBottom - 1)
				{
					pixels[idx] = innerBorder;
					continue;
				}

				Color c;
				if (y < horizonY)
				{
					float t = (float)(y - padTop) / Math.Max(1, horizonY - padTop);
					c = Color.Lerp(skyTop, skyBottom, t);
				}
				else
				{
					float t = (float)(y - horizonY) / Math.Max(1, Height - padBottom - horizonY);
					c = Color.Lerp(groundTop, groundBottom, t);
					if (y - horizonY < 3)
					{
						c = Color.Lerp(c, accent, 0.40f);
					}
					else if (isIndoor && (y - horizonY) % 14 == 0)
					{
						c = Color.Lerp(c, Color.Black, 0.12f);
					}
				}

				// 轻复古暗角，让中间人物与相纸层次更柔和
				float dx = x - cx;
				float dy = y - cy;
				float distNorm = MathF.Sqrt(dx * dx + dy * dy) / Math.Max(1f, maxDist);
				if (distNorm > 0.65f)
				{
					float vig = Math.Clamp((distNorm - 0.65f) / 0.35f, 0f, 1f) * 0.16f;
					c = Color.Lerp(c, new Color(28, 20, 16), vig);
				}

				pixels[idx] = c;
			}
		}
	}

	private static List<Texture2D> CollectSubjectPortraits(IReadOnlyList<NPC>? subjects, int maxCount)
	{
		List<Texture2D> result = new List<Texture2D>();
		if (subjects == null || subjects.Count == 0 || maxCount <= 0)
		{
			return result;
		}
		HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		for (int i = 0; i < subjects.Count && result.Count < maxCount; i++)
		{
			NPC? npc = subjects[i];
			if (npc == null || string.IsNullOrWhiteSpace(npc.Name) || !seen.Add(npc.Name))
			{
				continue;
			}
			Texture2D? tex = ResolvePortraitTexture(npc);
			if (tex != null)
			{
				result.Add(tex);
			}
		}
		return result;
	}

	private static Texture2D? ResolvePortraitTexture(NPC npc)
	{
		try
		{
			if (npc.Portrait is { IsDisposed: false } p && p.Width >= 16 && p.Height >= 16)
			{
				return p;
			}
		}
		catch
		{
		}

		try
		{
			Texture2D? loaded = Game1.content.Load<Texture2D>($"Portraits\\{npc.Name}");
			if (loaded != null && !loaded.IsDisposed && loaded.Width >= 16 && loaded.Height >= 16)
			{
				return loaded;
			}
		}
		catch
		{
		}
		return null;
	}

	private static void BlitFramedPortrait(
		Color[] pixels,
		Texture2D portrait,
		int destX,
		int destY,
		int destSize,
		int padSide,
		int padTop,
		int padBottom)
	{
		int minX = padSide + 1;
		int maxX = Width - padSide - 1;
		int minY = padTop + 1;
		int maxY = Height - padBottom - 1;

		try
		{
			int cellSize = portrait.Width < 128
				? Math.Max(1, Math.Min(portrait.Width, portrait.Height))
				: Math.Max(64, portrait.Width / 2);
			cellSize = Math.Max(1, Math.Min(cellSize, Math.Min(portrait.Width, portrait.Height)));

			int srcX = portrait.Width >= cellSize * 2 ? cellSize : 0;
			Rectangle cell = new Rectangle(srcX, 0, cellSize, cellSize);
			Color[] src = new Color[cellSize * cellSize];
			portrait.GetData(0, cell, src, 0, src.Length);

			// 若开心表情格透明则退回第 0 格常规表情
			if (srcX > 0 && IsTransparentBlock(src))
			{
				cell = new Rectangle(0, 0, cellSize, cellSize);
				portrait.GetData(0, cell, src, 0, src.Length);
			}

			// 轻投影 + 奶油小相框背板，多张并排时干净不粘连
			int border = destSize <= 74 ? 1 : 2;
			FillClampedRect(pixels, destX + 2, destY + 2, destSize, destSize, new Color(24, 18, 14), 0.28f, minX, maxX, minY, maxY);
			FillClampedRect(pixels, destX - border, destY - border, destSize + border * 2, destSize + border * 2, new Color(250, 244, 232), 0.92f, minX, maxX, minY, maxY);
			FillClampedRect(pixels, destX, destY, destSize, destSize, new Color(236, 224, 204), 0.85f, minX, maxX, minY, maxY);

			for (int dy = 0; dy < destSize; dy++)
			{
				int py = destY + dy;
				if (py < minY || py >= maxY)
				{
					continue;
				}
				int sy = dy * cellSize / destSize;
				for (int dx = 0; dx < destSize; dx++)
				{
					int px = destX + dx;
					if (px < minX || px >= maxX)
					{
						continue;
					}
					int sx = dx * cellSize / destSize;
					Color sc = src[sy * cellSize + sx];
					if (sc.A == 0)
					{
						continue;
					}
					float a = sc.A / 255f;
					int idx = py * Width + px;
					pixels[idx] = Color.Lerp(pixels[idx], new Color(sc.R, sc.G, sc.B, (byte)255), a);
				}
			}
		}
		catch
		{
			// 忽略单张立绘读取异常，保留底色明信片。
		}
	}

	private static bool IsTransparentBlock(Color[] pixels)
	{
		for (int i = 0; i < pixels.Length; i += 7)
		{
			if (pixels[i].A > 16)
			{
				return false;
			}
		}
		return true;
	}

	private static void FillClampedRect(
		Color[] pixels,
		int x,
		int y,
		int w,
		int h,
		Color color,
		float alpha,
		int minX,
		int maxX,
		int minY,
		int maxY)
	{
		int x0 = Math.Max(minX, x);
		int x1 = Math.Min(maxX, x + w);
		int y0 = Math.Max(minY, y);
		int y1 = Math.Min(maxY, y + h);
		for (int py = y0; py < y1; py++)
		{
			int row = py * Width;
			for (int px = x0; px < x1; px++)
			{
				int idx = row + px;
				pixels[idx] = Color.Lerp(pixels[idx], color, alpha);
			}
		}
	}

	private static void DrawSoftDisc(Color[] pixels, int cx, int cy, int radius, Color color, int padSide, int padTop, int padBottom)
	{
		int r2 = radius * radius;
		int minX = padSide + 1;
		int maxX = Width - padSide - 1;
		int minY = padTop + 1;
		int maxY = Height - padBottom - 1;

		for (int dy = -radius; dy <= radius; dy++)
		{
			int py = cy + dy;
			if (py < minY || py >= maxY)
			{
				continue;
			}
			for (int dx = -radius; dx <= radius; dx++)
			{
				int px = cx + dx;
				if (px < minX || px >= maxX)
				{
					continue;
				}
				int d2 = dx * dx + dy * dy;
				if (d2 <= r2)
				{
					float alpha = 0.65f * (1f - (float)d2 / r2);
					int idx = py * Width + px;
					pixels[idx] = Color.Lerp(pixels[idx], color, alpha);
				}
			}
		}
	}

	private static void BlitNpcPortrait(Color[] pixels, NPC? npc)
	{
		Texture2D? portrait = npc == null ? null : ResolvePortraitTexture(npc);
		if (portrait == null || portrait.IsDisposed || portrait.Width < 64 || portrait.Height < 64)
		{
			return;
		}
		try
		{
			int cellSize = portrait.Width < 128
				? Math.Max(1, Math.Min(portrait.Width, portrait.Height))
				: Math.Max(64, portrait.Width / 2);
			cellSize = Math.Max(1, Math.Min(cellSize, Math.Min(portrait.Width, portrait.Height)));
			Rectangle cell = new Rectangle(portrait.Width >= cellSize * 2 ? cellSize : 0, 0, cellSize, cellSize);
			Color[] src = new Color[cellSize * cellSize];
			portrait.GetData(0, cell, src, 0, src.Length);

			const int destSize = 128;
			int startX = (Width - destSize) / 2;
			int startY = Height - 24 - destSize;
			for (int dy = 0; dy < destSize; dy++)
			{
				int py = startY + dy;
				if (py < 11 || py >= Height - 25)
				{
					continue;
				}
				int sy = dy * cellSize / destSize;
				for (int dx = 0; dx < destSize; dx++)
				{
					int px = startX + dx;
					if (px < 11 || px >= Width - 11)
					{
						continue;
					}
					int sx = dx * cellSize / destSize;
					Color sc = src[sy * cellSize + sx];
					if (sc.A == 0)
					{
						continue;
					}
					float a = sc.A / 255f;
					int idx = py * Width + px;
					pixels[idx] = Color.Lerp(pixels[idx], new Color(sc.R, sc.G, sc.B, (byte)255), a);
				}
			}
		}
		catch
		{
			// 忽略立绘读取异常，保留底色明信片。
		}
	}
}
