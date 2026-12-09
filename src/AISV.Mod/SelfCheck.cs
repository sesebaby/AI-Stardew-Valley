using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AISV.Core.Ai;
using AISV.Core.Compat;
using AISV.Core.Config;
using AISV.Core.Diagnostics;
using AISV.Game;
using AISV.Game.Dialogue;
using AISV.Game.Persona;
using HarmonyLib;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Mod;

/// <summary>
/// 自检：AI 能不能来回一次、存档数据、素材、Harmony 补丁、兼容 mod、配置、各功能的状态、联机对方的版本。
/// 结果写到 debug/selfcheck.txt，玩家报问题时把这个文件发过来就够了。
/// </summary>
internal sealed class SelfCheck
{
	public enum Level
	{
		Ok,
		Warn,
		Fail
	}

	public sealed record Section(string Title, Func<(Level Level, string Text)> Run);

	/// <summary>认识的兼容 mod：id → 名字。没装的不算问题，只列出来。</summary>
	private static readonly (string Id, string Name)[] KnownMods =
	{
		("FlashShifter.StardewValleyExpandedCP", "Stardew Valley Expanded（CP）"),
		("FlashShifter.SVECode", "Stardew Valley Expanded（代码）"),
		("sdvhead.LawAndOrderSV.cs", "Law and Order SV"),
		("bubuge.StardewThief", "Stardew Thief"),
		("bubuge.CommercializationOfStardewValley", "Commercialization of Stardew Valley"),
		("ThaliaFawnheart.TheStardewSquad", "The Stardew Squad"),
		("spacechase0.GenericModConfigMenu", "Generic Mod Config Menu"),
		("Pathoschild.ContentPatcher", "Content Patcher"),
		("CJBok.CheatsMenu", "CJB Cheats Menu")
	};

	/// <summary>少了就有功能不能用的补丁："类型.方法"。</summary>
	private static readonly string[] CorePatches = { "NPC.checkAction", "Child.checkAction", "Child.reloadSprite" };

	private static bool IsSecret(string name) => name.EndsWith("ApiKey", StringComparison.Ordinal) || name.EndsWith("Token", StringComparison.Ordinal) || name.Contains("Password", StringComparison.Ordinal) || name.Contains("Secret", StringComparison.Ordinal);

	private readonly IModHelper _helper;

	private readonly IManifest _manifest;

	private readonly Harmony _harmony;

	private readonly AiService _ai;

	private readonly Func<ModConfig> _config;

	private readonly ILog _log;

	private int _running;

	private int _structuredRunning;

	private int _runGeneration;

	private int _structuredGeneration;

	private long _runStartedTicksUtc;

	private long _structuredStartedTicksUtc;

	private readonly object _structuredLock = new();

	private readonly List<Action<SelfCheckSnapshot>> _structuredWaiters = new();

	public SelfCheckSnapshot? LastSnapshot { get; private set; }

	public SelfCheck(IModHelper helper, IManifest manifest, Harmony harmony, AiService ai, Func<ModConfig> config, ILog log)
	{
		_helper = helper;
		_manifest = manifest;
		_harmony = harmony;
		_ai = ai;
		_config = config;
		_log = log;
	}

	/// <summary>各功能的状态，由 ModEntry 按进没进存档给出。</summary>
	public Func<IEnumerable<Section>> Features { get; set; } = Enumerable.Empty<Section>;

	public string FilePath => Path.Combine(_helper.DirectoryPath, "debug", "selfcheck.txt");

	/// <summary>清理未完成的自检占用标记（用于切日或返回标题时防止 MainThread.Clear 导致卡死）。</summary>
	public void ResetPending()
	{
		Interlocked.Increment(ref _runGeneration);
		Interlocked.Increment(ref _structuredGeneration);
		Interlocked.Exchange(ref _running, 0);
		Interlocked.Exchange(ref _structuredRunning, 0);
		Interlocked.Exchange(ref _runStartedTicksUtc, 0);
		Interlocked.Exchange(ref _structuredStartedTicksUtc, 0);
		lock (_structuredLock)
		{
			_structuredWaiters.Clear();
		}
	}

	/// <summary>跑一遍。AI 那一项要等网络，回来以后在主线程调 done（正常几项、要看的几项）。</summary>
	public void Run(Action<int, int>? done = null)
	{
		if (Volatile.Read(ref _running) == 1)
		{
			long started = Interlocked.Read(ref _runStartedTicksUtc);
			if (started > 0 && DateTime.UtcNow.Ticks - started > TimeSpan.FromSeconds(45).Ticks)
			{
				Interlocked.Increment(ref _runGeneration);
				Interlocked.Exchange(ref _running, 0);
				Interlocked.Exchange(ref _runStartedTicksUtc, 0);
			}
		}
		if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
		{
			return;
		}
		int gen = Interlocked.Increment(ref _runGeneration);
		Interlocked.Exchange(ref _runStartedTicksUtc, DateTime.UtcNow.Ticks);
		ModConfig config = _config();
		Stopwatch clock = Stopwatch.StartNew();
		Task.Run(async () =>
		{
			(Level, string) ai;
			if (!config.AiOn)
			{
				ai = (Level.Warn, "AI 功能关着，没测。");
			}
			else
			{
				try
				{
					AiResult r = await _ai.SendAsync(new ChatRequest("connection_test", "这是一次连通测试。", "只回一个字：好", 64, 0.1)).ConfigureAwait(false);
					ai = r.Ok
						? (Level.Ok, $"通了，{clock.ElapsedMilliseconds} 毫秒，模型回了：{(r.Text ?? "").Trim()}")
						: (Level.Fail, $"没通（{r.Failure}）：{r.Message}");
				}
				catch (Exception ex)
				{
					ai = (Level.Fail, "出错：" + ex.Message);
				}
			}
			MainThread.Run(() =>
			{
				if (gen != Volatile.Read(ref _runGeneration))
				{
					return;
				}
				int ok, bad;
				try
				{
					(ok, bad) = Write(ai);
				}
				finally
				{
					if (gen == Volatile.Read(ref _runGeneration))
					{
						Interlocked.Exchange(ref _running, 0);
						Interlocked.Exchange(ref _runStartedTicksUtc, 0);
					}
				}
				done?.Invoke(ok, bad);
			});
		});
	}

	/// <summary>运行结构化六项红绿灯自检并生成脱敏诊断报告。</summary>
	public void RunStructured(Action<SelfCheckSnapshot>? done)
	{
		if (Volatile.Read(ref _structuredRunning) == 1)
		{
			long started = Interlocked.Read(ref _structuredStartedTicksUtc);
			if (started > 0 && DateTime.UtcNow.Ticks - started > TimeSpan.FromSeconds(45).Ticks)
			{
				ResetPending();
			}
		}
		if (Interlocked.CompareExchange(ref _structuredRunning, 1, 0) != 0)
		{
			bool joined = false;
			lock (_structuredLock)
			{
				if (Volatile.Read(ref _structuredRunning) == 1)
				{
					if (done != null)
					{
						_structuredWaiters.Add(done);
					}
					joined = true;
				}
			}
			if (joined)
			{
				return;
			}
			if (Interlocked.CompareExchange(ref _structuredRunning, 1, 0) != 0)
			{
				if (LastSnapshot != null)
				{
					done?.Invoke(LastSnapshot);
				}
				else
				{
					lock (_structuredLock)
					{
						if (done != null)
						{
							_structuredWaiters.Add(done);
						}
					}
				}
				return;
			}
		}

		int gen;
		lock (_structuredLock)
		{
			gen = Interlocked.Increment(ref _structuredGeneration);
			Interlocked.Exchange(ref _structuredStartedTicksUtc, DateTime.UtcNow.Ticks);
			if (done != null)
			{
				_structuredWaiters.Add(done);
			}
		}
		ModConfig config = _config();
		Task.Run(async () =>
		{
			SelfCheckItem aiItem;
			(Level, string) aiLegacy;
			try
			{
				(aiItem, aiLegacy) = await CheckAiConnectivityAsync(config).ConfigureAwait(false);
			}
			catch (Exception ex)
			{
				aiItem = new SelfCheckItem("ai_connectivity", "AI 连通性", TrafficLight.Red, "测试时出错：" + ex.Message, "请检查网关 URL / API 密钥与本地网络环境。", null, "gateway");
				aiLegacy = (Level.Fail, "出错：" + ex.Message);
			}
			MainThread.Run(() =>
			{
				SelfCheckSnapshot? snapshot = null;
				List<Action<SelfCheckSnapshot>> waiters;
				try
				{
					if (gen != Volatile.Read(ref _structuredGeneration))
					{
						return;
					}
					snapshot = BuildStructuredSnapshot(config, aiItem, aiLegacy);
					TryWriteRedactedReport(snapshot.RedactedReportText);
					LastSnapshot = snapshot;
				}
				finally
				{
					lock (_structuredLock)
					{
						if (gen == Volatile.Read(ref _structuredGeneration))
						{
							waiters = new List<Action<SelfCheckSnapshot>>(_structuredWaiters);
							_structuredWaiters.Clear();
							Interlocked.Exchange(ref _structuredRunning, 0);
							Interlocked.Exchange(ref _structuredStartedTicksUtc, 0);
						}
						else
						{
							waiters = new List<Action<SelfCheckSnapshot>>();
						}
					}
				}
				if (snapshot != null)
				{
					foreach (Action<SelfCheckSnapshot> w in waiters)
					{
						w(snapshot);
					}
				}
			});
		});
	}

	private async Task<(SelfCheckItem Item, (Level Level, string Text) Legacy)> CheckAiConnectivityAsync(ModConfig config)
	{
		if (!config.AiOn)
		{
			return (
				new SelfCheckItem("ai_connectivity", "AI 连通性", TrafficLight.Red, "AI 功能已关闭。", "请在设置中开启 AI 功能开关。", null, "settings"),
				(Level.Warn, "AI 功能关着，没测。")
			);
		}
		if (string.IsNullOrWhiteSpace(config.CustomLlmBaseUrl) || string.IsNullOrWhiteSpace(config.CustomLlmModel))
		{
			return (
				new SelfCheckItem("ai_connectivity", "AI 连通性", TrafficLight.Red, "尚未配置网关 URL 或模型名称。", "请在 AI 连接设置中填写有效的网关 URL / API 密钥与模型名称。", null, "gateway"),
				(Level.Warn, "网关 URL 或模型没填，没测。")
			);
		}
		if (_ai.IsGatewayOffline)
		{
			return (
				new SelfCheckItem("ai_connectivity", "AI 连通性", TrafficLight.Yellow, "AI 网关连续失败，正处于 60 秒离线冷却中。", "请检查网络或网关服务状态，等待冷却结束后重试。", null, "gateway"),
				(Level.Warn, "网关离线冷却中。")
			);
		}

		Stopwatch clock = Stopwatch.StartNew();
		try
		{
			AiResult r = await _ai.SendAsync(new ChatRequest("connection_test", "这是一次连通测试。", "只回一个字：好", 64, 0.1)).ConfigureAwait(false);
			int elapsedMs = (int)Math.Clamp(clock.ElapsedMilliseconds, 0, int.MaxValue);
			if (r.Ok)
			{
				bool fast = elapsedMs < 3000;
				TrafficLight light = fast ? TrafficLight.Green : TrafficLight.Yellow;
				string summary = fast ? $"连接正常，延迟 {elapsedMs} ms。" : $"连接成功但响应偏慢（{elapsedMs} ms）。";
				string fixHint = fast ? "" : "建议检查网络状态或换用响应更快的模型。";
				return (
					new SelfCheckItem("ai_connectivity", "AI 连通性", light, summary, fixHint, elapsedMs, fast ? null : "gateway"),
					(Level.Ok, $"通了，{elapsedMs} 毫秒，模型回了：{(r.Text ?? "").Trim()}")
				);
			}
			string failMsg = string.IsNullOrWhiteSpace(r.Message) ? r.Failure.ToString() : r.Message;
			return (
				new SelfCheckItem("ai_connectivity", "AI 连通性", TrafficLight.Red, $"连接失败（{r.Failure}）：{failMsg}", "请检查网关 URL / API 密钥、模型名称及网络连通性。", elapsedMs, "gateway"),
				(Level.Fail, $"没通（{r.Failure}）：{r.Message}")
			);
		}
		catch (Exception ex)
		{
			int elapsedMs = (int)Math.Clamp(clock.ElapsedMilliseconds, 0, int.MaxValue);
			return (
				new SelfCheckItem("ai_connectivity", "AI 连通性", TrafficLight.Red, "测试时出错：" + ex.Message, "请检查网关 URL / API 密钥与本地网络环境。", elapsedMs, "gateway"),
				(Level.Fail, "出错：" + ex.Message)
			);
		}
	}

	private SelfCheckSnapshot BuildStructuredSnapshot(ModConfig config, SelfCheckItem aiItem, (Level Level, string Text) aiLegacy)
	{
		(SelfCheckItem saveItem, (Level Level, string Text)? saveLegacy) = CheckSaveIntegrity();
		(SelfCheckItem patchItem, (Level, string) assets, (Level, string) translations, (Level, string) harmony) = CheckPatchAndAssetConflicts();
		SelfCheckItem ecoItem = CheckOptOutAndEcosystem();
		SelfCheckItem budgetItem = CheckCacheAndBudget(config);
		SelfCheckItem customNpcItem = CheckCustomNpcsPack();

		SelfCheckItem[] items =
		{
			aiItem,
			saveItem,
			patchItem,
			ecoItem,
			budgetItem,
			customNpcItem
		};

		StringBuilder report = new StringBuilder();
		report.AppendLine($"AI星露谷 结构化自检  {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
		report.AppendLine();
		report.AppendLine("== 六项核心状态 ==");
		foreach (SelfCheckItem item in items)
		{
			string tag = item.Light switch
			{
				TrafficLight.Green => "绿灯",
				TrafficLight.Yellow => "黄灯",
				_ => "红灯"
			};
			string latency = item.LatencyMs.HasValue ? $" ({item.LatencyMs.Value} ms)" : "";
			report.AppendLine($"[{tag}] {item.Title}{latency}：{item.Summary}");
			if (!string.IsNullOrWhiteSpace(item.FixHint))
			{
				report.AppendLine($"      建议：{item.FixHint}");
			}
		}

		List<Section> sections = new List<Section>
		{
			new("版本", Versions),
			new("AI 来回一次", () => aiLegacy),
			new("配置", Config),
			new("素材文件", () => assets),
			new("多语言文件", () => translations),
			new("Harmony 补丁", () => harmony),
			new("兼容 mod", Mods)
		};
		if (saveLegacy.HasValue)
		{
			sections.Add(new("存档数据", () => saveLegacy.Value));
		}
		sections.AddRange(Features().Where(s => s.Title != "存档数据"));
		AppendSections(report, sections, out _, out _);

		string redacted = SelfCheckSanitizer.Redact(report.ToString());
		return new SelfCheckSnapshot(DateTime.UtcNow, items, redacted);
	}

	private (SelfCheckItem Item, (Level Level, string Text)? SaveFilesResult) CheckSaveIntegrity()
	{
		if (!Context.IsWorldReady)
		{
			return (
				new SelfCheckItem("save_integrity", "存档完整性", TrafficLight.Yellow, "当前处于标题界面，尚未加载存档。", "进入存档后再运行一次自检，即可校验存档数据目录。"),
				null
			);
		}
		(Level level, string summary) = SaveFiles();
		bool worldOk = Game1.player != null && !string.IsNullOrWhiteSpace(SaveData.FolderName());
		if (!worldOk || level == Level.Fail)
		{
			return (
				new SelfCheckItem("save_integrity", "存档完整性", TrafficLight.Red, summary, "请备份当前存档，并查看自检报告中的损坏文件名。"),
				(level, summary)
			);
		}
		return (
			new SelfCheckItem("save_integrity", "存档完整性", TrafficLight.Green, $"{summary}（第 {Game1.year} 年 {Game1.currentSeason} {Game1.dayOfMonth} 日）", ""),
			(level, summary)
		);
	}

	private (SelfCheckItem Item, (Level, string) AssetsResult, (Level, string) TranslationsResult, (Level, string) HarmonyResult) CheckPatchAndAssetConflicts()
	{
		(Level, string) assets = Assets();
		(Level, string) translations = Translations();
		(Level, string) harmony = HarmonyPatches();

		bool coreShared = false;
		foreach (MethodBase m in _harmony.GetPatchedMethods())
		{
			string fullName = $"{m.DeclaringType?.Name}.{m.Name}";
			if (!CorePatches.Contains(fullName, StringComparer.Ordinal))
			{
				continue;
			}
			Patches? info = Harmony.GetPatchInfo(m);
			if (info != null && info.Owners.Any(o => o != _harmony.Id))
			{
				coreShared = true;
				break;
			}
		}

		if (harmony.Item1 == Level.Fail || assets.Item1 == Level.Fail || translations.Item1 == Level.Fail)
		{
			List<string> failedParts = new List<string>();
			if (harmony.Item1 == Level.Fail)
			{
				failedParts.Add("Harmony 核心补丁缺失");
			}
			if (assets.Item1 == Level.Fail)
			{
				failedParts.Add("素材文件损坏或缺失");
			}
			if (translations.Item1 == Level.Fail)
			{
				failedParts.Add("多语言文件读取失败");
			}
			return (
				new SelfCheckItem("patch_conflicts", "补丁与资源冲突", TrafficLight.Red, string.Join("；", failedParts) + "。", "请确认模组文件完整解压，并查看自检报告详情。"),
				assets,
				translations,
				harmony
			);
		}

		if (translations.Item1 == Level.Warn || coreShared)
		{
			List<string> warns = new List<string>();
			if (coreShared)
			{
				warns.Add("存在其他 Mod 共同挂载核心交互补丁");
			}
			if (translations.Item1 == Level.Warn)
			{
				warns.Add("部分语言文件存在缺条或未译条目");
			}
			return (
				new SelfCheckItem("patch_conflicts", "补丁与资源冲突", TrafficLight.Yellow, string.Join("；", warns) + "。", "如遇异常可在自检报告中核对共同修改补丁的 Mod 列表。"),
				assets,
				translations,
				harmony
			);
		}

		return (
			new SelfCheckItem("patch_conflicts", "补丁与资源冲突", TrafficLight.Green, "Harmony 核心补丁完整，assets 与 i18n 资源正常。", ""),
			assets,
			translations,
			harmony
		);
	}

	private SelfCheckItem CheckOptOutAndEcosystem()
	{
		int dynamicOptOutCount = CountDynamicOptOuts();

		List<string> expansions = new List<string>();
		HashSet<string> seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (IModInfo mod in _helper.ModRegistry.GetAll())
		{
			string uniqueId = mod.Manifest.UniqueID;
			string name = mod.Manifest.Name;
			if (EcosystemCompat.IsRetiredMod(uniqueId, name))
			{
				continue;
			}
			KnownEcosystemMod? known = EcosystemCompat.Identify(uniqueId, name);
			if (known == null || !seenKeys.Add(known.Key))
			{
				continue;
			}
			string tag = known.Posture == EcosystemPosture.DefaultOptOut ? "（默认退出）" : "";
			expansions.Add(known.DisplayName + tag);
		}

		string ecoText = expansions.Count > 0
			? "已识别扩展：" + string.Join("、", expansions)
			: "未安装已知大型扩展";
		string summary = $"{ecoText}；开放 API 动态排除 {dynamicOptOutCount} 位角色。";
		return new SelfCheckItem("opt_out_ecosystem", "扩展生态与排除", TrafficLight.Green, summary, "", null, "npcCompat");
	}

	private static int CountDynamicOptOuts()
	{
		OpenApiRegistry reg = OpenApiRegistry.Shared;
		if (typeof(OpenApiRegistry).GetField("_optOuts", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(reg)
			is System.Collections.ICollection optOuts)
		{
			object? gate = typeof(OpenApiRegistry).GetField("_gate", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(reg);
			if (gate != null)
			{
				lock (gate)
				{
					return optOuts.Count;
				}
			}
			return optOuts.Count;
		}

		HashSet<string> candidateNpcs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		if (Game1.characterData != null)
		{
			foreach (string key in Game1.characterData.Keys)
			{
				if (!string.IsNullOrWhiteSpace(key))
				{
					candidateNpcs.Add(key);
				}
			}
		}
		if (Context.IsWorldReady)
		{
			foreach (NPC npc in Utility.getAllCharacters())
			{
				if (npc != null && !string.IsNullOrWhiteSpace(npc.Name))
				{
					candidateNpcs.Add(npc.Name);
				}
			}
		}
		int count = 0;
		foreach (string name in candidateNpcs)
		{
			if (reg.IsOptedOut(name, out _))
			{
				count++;
			}
		}
		return count;
	}

	private SelfCheckItem CheckCacheAndBudget(ModConfig config)
	{
		long tokensToday = _ai.TokensToday;
		int budget = Math.Max(0, config.DailyTokenBudget);
		float hitRatePct = _ai.CacheHitRate * 100f;
		if (budget <= 0)
		{
			return new SelfCheckItem(
				"cache_budget",
				"缓存与预算",
				TrafficLight.Green,
				$"今日已用 {tokensToday:N0} Token（预算不限），缓存命中率 {hitRatePct:0.#}%。",
				"",
				null,
				"settings");
		}

		double ratio = (double)tokensToday / budget;
		double pct = ratio * 100.0;
		TrafficLight light = ratio >= 1.0 ? TrafficLight.Red : ratio >= 0.80 ? TrafficLight.Yellow : TrafficLight.Green;
		string fixHint = light switch
		{
			TrafficLight.Red => "今日消耗已达预算上限，非关键后台生成将暂停，可在设置中调高预算。",
			TrafficLight.Yellow => "今日消耗已接近预算上限，可开启省流模式或适当调高预算。",
			_ => ""
		};
		return new SelfCheckItem(
			"cache_budget",
			"缓存与预算",
			light,
			$"今日已用 {tokensToday:N0} / {budget:N0} Token（{pct:0.#}%），缓存命中率 {hitRatePct:0.#}%。",
			fixHint,
			null,
			"settings");
	}

	private SelfCheckItem CheckCustomNpcsPack()
	{
		string packDir = CustomNpcPackExporter.ResolvePackRoot(_helper.DirectoryPath);
		string contentPath = Path.Combine(packDir, "content.json");
		string manifestPath = Path.Combine(packDir, "manifest.json");
		bool packExists = Directory.Exists(packDir) && (File.Exists(contentPath) || File.Exists(manifestPath));
		bool cpLoaded = _helper.ModRegistry.IsLoaded("Pathoschild.ContentPatcher");

		if (!packExists)
		{
			return new SelfCheckItem(
				"custom_npcs",
				"自定义 NPC 扩展包",
				TrafficLight.Green,
				$"尚未生成自定义 NPC 扩展包（Content Patcher：{(cpLoaded ? "已加载" : "未加载")}）。",
				"",
				null,
				"studio");
		}

		int npcCount = CountCustomNpcsInContentJson(contentPath, out bool parseFailed);
		if (parseFailed)
		{
			return new SelfCheckItem(
				"custom_npcs",
				"自定义 NPC 扩展包",
				TrafficLight.Yellow,
				"检测到自定义 NPC 扩展包，但 content.json 无法解析。",
				"请在捏人工作台重新导出扩展包以修复配置文件。",
				null,
				"studio");
		}

		if (!cpLoaded)
		{
			return new SelfCheckItem(
				"custom_npcs",
				"自定义 NPC 扩展包",
				TrafficLight.Yellow,
				$"已检测到 {npcCount} 位自定义 NPC，但未加载 Content Patcher。",
				"请安装并启用 Pathoschild.ContentPatcher 后重启游戏。",
				null,
				"studio");
		}

		return new SelfCheckItem(
			"custom_npcs",
			"自定义 NPC 扩展包",
			TrafficLight.Green,
			$"已检测到 {npcCount} 位自定义 NPC，Content Patcher 已就绪。",
			"",
			null,
			"studio");
	}

	private static int CountCustomNpcsInContentJson(string contentPath, out bool parseFailed)
	{
		parseFailed = false;
		if (!File.Exists(contentPath))
		{
			return 0;
		}
		try
		{
			using JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(contentPath), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
			if (!doc.RootElement.TryGetProperty("Changes", out JsonElement changes) || changes.ValueKind != JsonValueKind.Array)
			{
				return 0;
			}
			int count = 0;
			foreach (JsonElement change in changes.EnumerateArray())
			{
				if (!change.TryGetProperty("Target", out JsonElement targetEl) || targetEl.ValueKind != JsonValueKind.String)
				{
					continue;
				}
				if (!string.Equals(targetEl.GetString(), "Data/Characters", StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}
				if (change.TryGetProperty("Entries", out JsonElement entries) && entries.ValueKind == JsonValueKind.Object)
				{
					foreach (JsonProperty _ in entries.EnumerateObject())
					{
						count++;
					}
				}
			}
			return count;
		}
		catch
		{
			parseFailed = true;
			return 0;
		}
	}

	private void WriteReportAtomically(string content)
	{
		string dir = Path.GetDirectoryName(FilePath)!;
		Directory.CreateDirectory(dir);
		string tmpPath = FilePath + ".tmp";
		File.WriteAllText(tmpPath, content, new UTF8Encoding(false));
		File.Move(tmpPath, FilePath, overwrite: true);
	}

	private void TryWriteRedactedReport(string redactedReport)
	{
		try
		{
			WriteReportAtomically(redactedReport);
		}
		catch (Exception ex)
		{
			_log.Warn("写入脱敏自检报告失败：" + ex.Message);
		}
	}

	private (int Ok, int Bad) Write((Level, string) ai)
	{
		List<Section> sections = new List<Section>
		{
			new("版本", Versions),
			new("AI 来回一次", () => ai),
			new("配置", Config),
			new("素材文件", Assets),
			new("多语言文件", Translations),
			new("Harmony 补丁", HarmonyPatches),
			new("兼容 mod", Mods)
		};
		sections.AddRange(Features());
		StringBuilder text = new StringBuilder();
		text.AppendLine($"AI星露谷 自检  {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
		AppendSections(text, sections, out int ok, out int bad);
		WriteReportAtomically(SelfCheckSanitizer.Redact(text.ToString()));
		_log.Info($"自检完了：{ok} 项正常，{bad} 项要看看，写到了 debug/selfcheck.txt");
		return (ok, bad);
	}

	private static void AppendSections(StringBuilder text, IEnumerable<Section> sections, out int ok, out int bad)
	{
		ok = 0;
		bad = 0;
		foreach (Section s in sections)
		{
			(Level level, string body) result;
			try
			{
				result = s.Run();
			}
			catch (Exception ex)
			{
				result = (Level.Fail, "检查时出错：" + ex.GetType().Name + "：" + ex.Message);
			}
			if (result.level == Level.Ok)
			{
				ok++;
			}
			else
			{
				bad++;
			}
			text.AppendLine();
			text.AppendLine($"== {s.Title}：{Word(result.level)} ==");
			text.AppendLine(result.body.TrimEnd());
		}
	}

	private static string Word(Level level) => level switch
	{
		Level.Ok => "正常",
		Level.Warn => "注意",
		_ => "出错"
	};

	private (Level, string) Versions()
	{
		string lang = LocalizedContentManager.CurrentLanguageCode.ToString();
		return (Level.Ok, $"AI星露谷 {_manifest.Version}，SMAPI {Constants.ApiVersion}，星露谷 {Game1.version}，{Constants.TargetPlatform}，游戏语言 {lang}"
			+ (Context.IsWorldReady ? $"\n存档：{SaveData.FolderName()}，{(Context.IsMainPlayer ? "房主" : "农场帮手")}，{(Context.IsMultiplayer ? "联机" : "单人")}，第 {Game1.year} 年 {Game1.currentSeason} {Game1.dayOfMonth} 日" : "\n还没进存档（存档数据和各功能的状态进存档后再查一次）。"));
	}

	/// <summary>所有配置项；密钥、口令只说填没填。</summary>
	private (Level, string) Config()
	{
		ModConfig c = _config();
		List<string> lines = new List<string>();
		foreach (PropertyInfo p in typeof(ModConfig).GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanRead && p.GetIndexParameters().Length == 0))
		{
			object? value = p.GetValue(c);
			string shown = IsSecret(p.Name) && value is string s
				? (string.IsNullOrWhiteSpace(s) ? "（没填）" : "（已填）")
				: value is string url && p.Name.EndsWith("Url", StringComparison.Ordinal) && url.Contains('?') ? url[..url.IndexOf('?')] + "?…"
				: value is string or null ? $"{value}" : value is System.Collections.IEnumerable e ? "[" + string.Join(", ", e.Cast<object>()) + "]" : value.ToString() ?? "";
			lines.Add($"{p.Name} = {shown}");
		}
		bool gateway = !c.AiOn || !string.IsNullOrWhiteSpace(c.CustomLlmBaseUrl);
		return (gateway ? Level.Ok : Level.Warn, (gateway ? "" : "用自己的 AI 网关但没填地址。\n") + string.Join("\n", lines));
	}

	/// <summary>assets 下每个 json 能读、每张 png 是真图片。</summary>
	private (Level, string) Assets()
	{
		string root = Path.Combine(_helper.DirectoryPath, "assets");
		if (!Directory.Exists(root))
		{
			return (Level.Fail, "没有 assets 文件夹，mod 没装完整。");
		}
		List<string> broken = new List<string>();
		int json = 0, png = 0;
		foreach (string file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
		{
			string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
			if (file.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
			{
				json++;
				if (!ParsesAsJson(file, out string? error))
				{
					broken.Add($"{rel}：{error}");
				}
			}
			else if (file.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
			{
				png++;
				if (!IsPng(file))
				{
					broken.Add(rel + "：不是 png 图片");
				}
			}
		}
		List<string> dirs = Directory.GetDirectories(root).Select(Path.GetFileName).Where(d => d != null).Select(d => d!).OrderBy(d => d).ToList();
		string summary = $"{dirs.Count} 个文件夹（{string.Join("、", dirs)}），json {json} 个，png {png} 张。";
		return broken.Count == 0 ? (Level.Ok, summary) : (Level.Fail, summary + "\n读不了的：\n" + string.Join("\n", broken.Take(40)));
	}

	/// <summary>每种语言的键和中文一样多；还没翻译（和中文一字不差）的数一下。</summary>
	private (Level, string) Translations()
	{
		string dir = Path.Combine(_helper.DirectoryPath, "i18n");
		Dictionary<string, string>? zh = ReadStrings(Path.Combine(dir, "zh.json"));
		if (zh == null)
		{
			return (Level.Fail, "zh.json 读不了。");
		}
		List<string> lines = new List<string>();
		Level level = Level.Ok;
		foreach (string file in Directory.GetFiles(dir, "*.json").OrderBy(f => f))
		{
			string name = Path.GetFileNameWithoutExtension(file);
			if (name == "zh")
			{
				continue;
			}
			if (ReadStrings(file) is not { } other)
			{
				lines.Add(name + "：读不了");
				level = Level.Fail;
				continue;
			}
			int missing = zh.Keys.Count(k => !other.ContainsKey(k));
			int same = zh.Count(kv => other.TryGetValue(kv.Key, out string? v) && v == kv.Value && kv.Value.Any(ch => ch >= '一' && ch <= '鿿'));
			int limit = name == "ja" ? 80 : 0;
			if (missing > 0 || same > limit)
			{
				level = level == Level.Fail ? level : Level.Warn;
			}
			lines.Add($"{name}：{other.Count} 条，缺 {missing}，还是中文 {same}");
		}
		return (level, $"zh：{zh.Count} 条\n" + string.Join("\n", lines));
	}

	/// <summary>我们打上的补丁，和同一处还有哪些 mod 也打了（排查冲突用）。</summary>
	private (Level, string) HarmonyPatches()
	{
		List<MethodBase> methods = _harmony.GetPatchedMethods().ToList();
		List<string> lines = new List<string>();
		HashSet<string> names = new HashSet<string>();
		foreach (MethodBase m in methods.OrderBy(m => m.DeclaringType?.Name).ThenBy(m => m.Name))
		{
			string name = $"{m.DeclaringType?.Name}.{m.Name}";
			names.Add(name);
			Patches? info = Harmony.GetPatchInfo(m);
			List<string> others = info?.Owners.Where(o => o != _harmony.Id).ToList() ?? new List<string>();
			lines.Add(name + (others.Count > 0 ? "（也被 " + string.Join("、", others) + " 改了）" : ""));
		}
		List<string> missing = CorePatches.Where(p => !names.Contains(p)).ToList();
		string head = $"打上了 {methods.Count} 处。" + (missing.Count > 0 ? "\n少了：" + string.Join("、", missing) : "");
		return (missing.Count > 0 ? Level.Fail : Level.Ok, head + "\n" + string.Join("\n", lines));
	}

	private (Level, string) Mods()
	{
		List<string> lines = new List<string>();
		foreach ((string id, string name) in KnownMods)
		{
			IModInfo? mod = _helper.ModRegistry.Get(id);
			lines.Add($"{name}：{(mod == null ? "没装" : mod.Manifest.Version.ToString())}");
		}
		List<IModInfo> all = _helper.ModRegistry.GetAll().OrderBy(m => m.Manifest.Name).ToList();
		lines.Add($"\n一共装了 {all.Count} 个 mod：");
		lines.AddRange(all.Select(m => $"  {m.Manifest.Name} {m.Manifest.Version}（{m.Manifest.UniqueID}）"));
		return (Level.Ok, string.Join("\n", lines));
	}

	/// <summary>当前存档的数据文件都能读。</summary>
	public (Level, string) SaveFiles()
	{
		string dir = Path.Combine(_helper.DirectoryPath, "Data", SaveData.FolderName());
		if (!Directory.Exists(dir))
		{
			return (Level.Ok, "这个存档还没存过 mod 数据（第一次保存后才有）。");
		}
		List<string> broken = new List<string>();
		int count = 0;
		long bytes = 0;
		foreach (string file in Directory.EnumerateFiles(dir, "*.json", SearchOption.AllDirectories))
		{
			count++;
			bytes += new FileInfo(file).Length;
			if (!ParsesAsJson(file, out string? error))
			{
				broken.Add($"{Path.GetRelativePath(dir, file)}：{error}");
			}
		}
		string summary = $"Data/{SaveData.FolderName()}：{count} 个文件，{bytes / 1024} KB。";
		return broken.Count == 0 ? (Level.Ok, summary) : (Level.Fail, summary + "\n读不了的：\n" + string.Join("\n", broken));
	}

	/// <summary>联机时每位对方装的 AI星露谷 版本。</summary>
	public (Level, string) Peers(string sync)
	{
		if (!Context.IsMultiplayer)
		{
			return (Level.Ok, "单人游戏。");
		}
		List<string> lines = new List<string>();
		Level level = Level.Ok;
		foreach (IMultiplayerPeer peer in _helper.Multiplayer.GetConnectedPlayers())
		{
			string who = Game1.GetPlayer(peer.PlayerID)?.Name ?? peer.PlayerID.ToString();
			IMultiplayerPeerMod? mod = peer.GetMod(_manifest.UniqueID);
			string version = !peer.HasSmapi ? "没装 SMAPI" : mod == null ? "没装 AI星露谷" : mod.Version.ToString();
			if (mod == null || !mod.Version.Equals(_manifest.Version))
			{
				level = Level.Warn;
			}
			lines.Add($"{who}{(peer.IsHost ? "（房主）" : "")}：{version}");
		}
		return (level, (lines.Count == 0 ? "现在没有别的玩家连着。" : string.Join("\n", lines)) + "\n\n" + sync);
	}

	private static bool ParsesAsJson(string file, out string? error)
	{
		try
		{
			using JsonDocument _ = JsonDocument.Parse(File.ReadAllBytes(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
			error = null;
			return true;
		}
		catch (Exception ex)
		{
			error = ex.Message;
			return false;
		}
	}

	private static bool IsPng(string file)
	{
		byte[] head = new byte[8];
		using FileStream s = File.OpenRead(file);
		return s.Read(head, 0, 8) == 8 && head[0] == 0x89 && head[1] == (byte)'P' && head[2] == (byte)'N' && head[3] == (byte)'G';
	}

	private static Dictionary<string, string>? ReadStrings(string file)
	{
		try
		{
			string text = File.ReadAllText(file, Encoding.UTF8).TrimStart('﻿');
			return JsonSerializer.Deserialize<Dictionary<string, string>>(text, new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
		}
		catch
		{
			return null;
		}
	}
}
