using System;
using System.Collections.Generic;
using AISV.Core.Store;
using AISV.Game.Npcs;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.ItemTypeDefinitions;

namespace AISV.Game.Store;

/// <summary>
/// 柜台边当场拆盒：把盒子举过头顶摇 0.6 秒 → 飞出三颗银、金、铱星（被骗冒一缕绿烟）→ 开出的东西在头顶停 1.2 秒 →
/// 然后才冒大爱心 / 生气这类表情、说一句。一个人买了几盒就一盒一盒拆；不暂停游戏，不挡你走动。
/// </summary>
internal sealed class BlindBoxShow
{
	internal sealed class Act
	{
		public NPC Npc = null!;

		public int Sprite;

		public Item? Prize;

		public string Tier = BoxTiers.Even;

		public string Line = "";

		/// <summary>AI 照性子写的那句（来得及就用它）。</summary>
		public string? AiLine;

		/// <summary>只说一句、不拆盒（"再来一盒！"）。</summary>
		public bool SayOnly;

		/// <summary>晃盒结束、亮出奖品那一刻触发的后果回调（若演出被打断或清理也会兜底执行且只执行一次）。</summary>
		public Action? OnRevealed;

		public int T;

		private bool _revealed;

		public bool HasPendingReveal => !_revealed && OnRevealed != null;

		public void FireRevealed()
		{
			if (_revealed)
			{
				return;
			}
			_revealed = true;
			Action? callback = OnRevealed;
			OnRevealed = null;
			callback?.Invoke();
		}
	}

	private const int ShakeEnd = 36;

	private const int RevealEnd = ShakeEnd + 72;

	/// <summary>表情冒出来 0.7 秒后再说话（不然气泡把表情盖住）。</summary>
	private const int SayAt = RevealEnd + 40;

	/// <summary>话留 2.5 秒再拆下一盒、出门。</summary>
	private const int End = SayAt + 150;

	private static readonly Rectangle[] Stars =
	{
		new Rectangle(338, 400, 8, 8),
		new Rectangle(346, 400, 8, 8),
		new Rectangle(346, 392, 8, 8)
	};

	private readonly List<Act> _acts = new List<Act>();

	private readonly List<NPC> _tickNpcs = new List<NPC>();

	public Act Start(NPC npc, int sprite, Item? prize, string tier, string line, Action? onRevealed = null)
	{
		Act a = new Act { Npc = npc, Sprite = sprite, Prize = prize, Tier = tier, Line = line, OnRevealed = onRevealed };
		_acts.Add(a);
		return a;
	}

	/// <summary>拆完这一盒再说一句（不拆盒）。</summary>
	public void Then(NPC npc, string line) => _acts.Add(new Act { Npc = npc, Line = line, SayOnly = true });

	public bool Busy(NPC npc)
	{
		for (int i = 0; i < _acts.Count; i++)
		{
			if (_acts[i].Npc == npc)
			{
				return true;
			}
		}
		return false;
	}

	/// <summary>立刻结束某位 NPC 的拆盒演出；flush 为 true 时按原顺序兜底执行尚未触发的揭晓回调。</summary>
	public void Cancel(NPC npc, bool flush = true)
	{
		List<Act>? pending = null;
		for (int i = _acts.Count - 1; i >= 0; i--)
		{
			if (_acts[i].Npc == npc)
			{
				Act a = _acts[i];
				_acts.RemoveAt(i);
				if (flush && a.HasPendingReveal)
				{
					pending ??= new List<Act>();
					pending.Add(a);
				}
			}
		}
		if (pending != null)
		{
			for (int i = pending.Count - 1; i >= 0; i--)
			{
				pending[i].FireRevealed();
			}
		}
	}

	/// <summary>清掉所有拆盒演出；flush 为 true 时兜底触发尚未执行的揭晓回调。</summary>
	public void Clear(bool flush = true)
	{
		if (_acts.Count == 0)
		{
			return;
		}
		List<Act>? pending = null;
		if (flush)
		{
			for (int i = 0; i < _acts.Count; i++)
			{
				if (_acts[i].HasPendingReveal)
				{
					pending ??= new List<Act>();
					pending.Add(_acts[i]);
				}
			}
		}
		_acts.Clear();
		if (pending != null)
		{
			for (int i = 0; i < pending.Count; i++)
			{
				pending[i].FireRevealed();
			}
		}
	}

	public void Tick()
	{
		if (_acts.Count == 0 || !Context.IsWorldReady || (!Context.IsMultiplayer && (Game1.activeClickableMenu != null || Game1.paused)))
		{
			return;
		}
		_tickNpcs.Clear();
		for (int i = 0; i < _acts.Count; i++)
		{
			NPC npc = _acts[i].Npc;
			if (!_tickNpcs.Contains(npc))
			{
				_tickNpcs.Add(npc);
			}
		}
		for (int i = 0; i < _tickNpcs.Count; i++)
		{
			NPC npc = _tickNpcs[i];
			Act? a = FirstAct(npc);
			if (a == null)
			{
				continue;
			}
			if (npc.currentLocation == null || npc.currentLocation != Game1.currentLocation)
			{
				Cancel(npc, flush: true);
				continue;
			}
			if (a.SayOnly)
			{
				if (a.T++ == 0)
				{
					npc.doEmote(16);
					NpcSpeech.Say(npc, a.Line, 2000);
				}
				if (a.T > 130)
				{
					_acts.Remove(a);
				}
				continue;
			}
			Step(a);
			if (++a.T > End)
			{
				a.FireRevealed();
				_acts.Remove(a);
			}
		}
	}

	private Act? FirstAct(NPC npc)
	{
		for (int i = 0; i < _acts.Count; i++)
		{
			if (_acts[i].Npc == npc)
			{
				return _acts[i];
			}
		}
		return null;
	}

	private static void Step(Act a)
	{
		NPC npc = a.Npc;
		GameLocation at = npc.currentLocation;
		// 头顶上方（盒子、开出的东西都画在这里，不挡脸）。
		Vector2 head = npc.Position + new Vector2(0f, -npc.Sprite.SpriteHeight * 4 - 4f);
		bool bad = a.Tier is BoxTiers.Scam or BoxTiers.Stolen;
		switch (a.T)
		{
			case 0:
				npc.Halt();
				npc.faceDirection(2);
				npc.shake(600);
				at.playSound("leafrustle", npc.Tile);
				at.temporarySprites.Add(new TemporaryAnimatedSprite(BlindBoxContent.BoxTexture, new Rectangle(a.Sprite * 16, 0, 16, 16), 999f, 1, 0, head, false, false, 0.99f, 0f, Color.White, 4f, 0f, 0f, 0f)
				{
					shakeIntensity = 1.5f,
					interval = ShakeEnd * 1000f / 60f
				});
				break;
			case ShakeEnd:
				Burst(at, head + new Vector2(24f, 24f), bad, a.Tier);
				Pop(at, a.Prize, head);
				a.FireRevealed();
				break;
			case RevealEnd:
				npc.doEmote(a.Tier switch
				{
					BoxTiers.Jackpot => 20,
					BoxTiers.Win => 32,
					BoxTiers.Even => 40,
					BoxTiers.Loss => 28,
					BoxTiers.Stolen => 16,
					_ => 12
				});
				break;
			case SayAt:
				NpcSpeech.Say(npc, a.AiLine ?? a.Line, 3000);
				break;
		}
	}

	/// <summary>三颗星往外飞（银、金、铱），被骗时换成往上飘的绿烟。</summary>
	private static void Burst(GameLocation at, Vector2 from, bool bad, string tier)
	{
		if (bad)
		{
			at.playSound(tier == BoxTiers.Stolen ? "cancel" : "trashcan");
			for (int i = 0; i < 3; i++)
			{
				at.temporarySprites.Add(new TemporaryAnimatedSprite("LooseSprites\\Cursors", new Rectangle(372, 1956, 10, 10), from + new Vector2(-16 + i * 12, 0f), false, 0.008f, new Color(120, 200, 90))
				{
					motion = new Vector2((i - 1) * 0.3f, -1.1f - i * 0.2f),
					scale = 3f,
					scaleChange = 0.02f,
					layerDepth = 1f,
					delayBeforeAnimationStart = i * 120
				});
			}
			return;
		}
		at.playSound(tier switch
		{
			BoxTiers.Jackpot => "reward",
			BoxTiers.Win => "coin",
			BoxTiers.Loss => "breathout",
			_ => "smallSelect"
		});
		for (int i = 0; i < Stars.Length; i++)
		{
			at.temporarySprites.Add(new TemporaryAnimatedSprite("LooseSprites\\Cursors", Stars[i], 2000f, 1, 0, from, false, false, 1f, 0.02f, Color.White, 3f, 0f, 0f, 0.05f)
			{
				motion = new Vector2((i - 1) * 2.2f, -3.2f + Math.Abs(i - 1) * 0.8f),
				acceleration = new Vector2(0f, 0.12f)
			});
		}
	}

	/// <summary>开出来的东西在头顶停一会儿再淡掉（空盒什么都不冒）。</summary>
	private static void Pop(GameLocation at, Item? prize, Vector2 head)
	{
		if (prize == null)
		{
			return;
		}
		ParsedItemData data = ItemRegistry.GetDataOrErrorItem(prize.QualifiedItemId);
		if (data.IsErrorItem)
		{
			return;
		}
		at.temporarySprites.Add(new TemporaryAnimatedSprite(data.GetTextureName(), data.GetSourceRect(), head, false, 0f, Color.White)
		{
			motion = new Vector2(0f, -0.35f),
			scale = 4f,
			layerDepth = 0.99f,
			interval = (RevealEnd - ShakeEnd) * 1000f / 60f,
			animationLength = 1,
			totalNumberOfLoops = 0,
			alphaFade = 0f,
			alphaFadeFade = 0f
		});
	}
}
