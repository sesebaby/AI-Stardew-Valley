using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;

namespace AISV.Game.Social;

/// <summary>夏夜萤火虫星尘的两种光色：羁绊刻录（暖金）与跨季回忆（晴空蓝）。</summary>
public enum StardustKind
{
	Bond,
	Secret
}

/// <summary>
/// 记忆账本的「夏夜萤火虫」轻粒子效果（硬池化 24 颗值类型微粒，稳态零堆分配）。
/// 羁绊里程碑 / 置顶核心记忆触发暖金萤火，跨季旧事重提触发晴空蓝萤火。
/// </summary>
public sealed class MemoryStardust
{
	public const int MaxMotes = 24;

	private const float MoteLifeSeconds = 1.6f;

	private const long PerNpcCooldownMs = 2500;

	private const int MotesPerBurst = 5;

	private static readonly Color BondOuter = new(255, 214, 84);   // 暖金环境柔晕

	private static readonly Color BondOutline = new(92, 54, 12);   // 深褐高对比描边框

	private static readonly Color BondMid = new(255, 196, 46);     // 饱和暖金内环

	private static readonly Color BondCore = new(255, 250, 214);   // 暖白高光核心

	private static readonly Color SecretOuter = new(98, 198, 255); // 晴空蓝环境柔晕

	private static readonly Color SecretOutline = new(16, 62, 128); // 深宝蓝高对比描边框

	private static readonly Color SecretMid = new(64, 178, 255);   // 饱和晴空蓝内环

	private static readonly Color SecretCore = new(236, 250, 255); // 莹蓝高光核心

	private struct Mote
	{
		public bool Active;
		public StardustKind Kind;
		public int Sequence;
		public float BaseX;
		public Vector2 Pos;
		public float Vy;
		public float Amp;
		public float Freq;
		public float Phase;
		public float Age;
		public float Life;
	}

	private readonly Mote[] _pool = new Mote[MaxMotes];

	private readonly Dictionary<string, long> _cooldowns = new(StringComparer.OrdinalIgnoreCase);

	private readonly Random _rng = new();

	private GameLocation? _poolLocation;

	private int _seq;

	/// <summary>当前池中活跃微粒数（用于验证严格 ≤ 24）。</summary>
	public int ActiveCount
	{
		get
		{
			int count = 0;
			for (int i = 0; i < MaxMotes; i++)
			{
				if (_pool[i].Active)
				{
					count++;
				}
			}
			return count;
		}
	}

	/// <summary>在村民胸肩与上半身轮廓附近轻柔浮起 5 颗萤火微粒，并附带一声轻灵竖琴泛音。</summary>
	public void Spawn(NPC? npc, StardustKind kind, bool bypassCooldown = false)
	{
		if (npc == null || npc.currentLocation == null || npc.currentLocation != Game1.currentLocation)
		{
			return;
		}
		string key = npc.Name ?? "";
		long now = Environment.TickCount64;
		if (!bypassCooldown && key.Length > 0 && _cooldowns.TryGetValue(key, out long until) && now < until)
		{
			return;
		}
		if (key.Length > 0)
		{
			_cooldowns[key] = now + PerNpcCooldownMs;
		}
		if (_poolLocation != npc.currentLocation)
		{
			Array.Clear(_pool, 0, MaxMotes);
			_poolLocation = npc.currentLocation;
		}

		Vector2 basePos = npc.Position + new Vector2(32f, -44f);
		for (int i = 0; i < MotesPerBurst; i++)
		{
			float jitterX = ((float)_rng.NextDouble() * 2f - 1f) * 26f;
			float jitterY = ((float)_rng.NextDouble() * 2f - 1f) * 12f;
			float startX = basePos.X + jitterX;
			float startY = basePos.Y + jitterY;
			float vy = -26f - (float)_rng.NextDouble() * 16f;
			float amp = 8f + (float)_rng.NextDouble() * 7f;
			float freq = 3.2f + (float)_rng.NextDouble() * 1.4f;
			float phase = (float)(_rng.NextDouble() * MathF.PI * 2f);
			InsertMote(new Mote
			{
				Active = true,
				Kind = kind,
				BaseX = startX,
				Pos = new Vector2(startX, startY),
				Vy = vy,
				Amp = amp,
				Freq = freq,
				Phase = phase,
				Age = 0f,
				Life = MoteLifeSeconds
			});
		}

		try
		{
			npc.currentLocation.playSound("crystal", npc.Tile);
		}
		catch
		{
		}
	}

	/// <summary>按帧推进萤火微粒位置与生命周期（暂停时不推进，零堆分配）。</summary>
	public void Update(float dt)
	{
		if (dt <= 0f || Game1.paused)
		{
			return;
		}
		if (!Context.IsWorldReady || Game1.currentLocation == null)
		{
			if (_poolLocation != null)
			{
				Clear();
			}
			return;
		}
		if (_poolLocation != null && _poolLocation != Game1.currentLocation)
		{
			Clear();
			return;
		}
		for (int i = 0; i < MaxMotes; i++)
		{
			if (!_pool[i].Active)
			{
				continue;
			}
			ref Mote m = ref _pool[i];
			m.Age += dt;
			if (m.Age >= m.Life || m.Life <= 0f)
			{
				m.Active = false;
				continue;
			}
			m.Pos.Y += m.Vy * dt;
			m.Pos.X = m.BaseX + MathF.Sin(m.Age * m.Freq + m.Phase) * m.Amp;
		}
	}

	/// <summary>在世界坐标系绘制夏夜萤火虫微粒（栈上按 Y 排序，22×22 环境光晕 + 14×14 柔晕 + 10×10 深色描边 + 8×8 饱和内环 + 4×4 亮核，稳态零堆分配）。</summary>
	public void DrawWorld(SpriteBatch b)
	{
		if (b == null || !Context.IsWorldReady || Game1.currentLocation == null
			|| Game1.staminaRect == null || Game1.staminaRect.IsDisposed)
		{
			return;
		}
		if (_poolLocation != null && _poolLocation != Game1.currentLocation)
		{
			Clear();
			return;
		}
		Span<int> order = stackalloc int[MaxMotes];
		int count = 0;
		for (int i = 0; i < MaxMotes; i++)
		{
			if (_pool[i].Active && _pool[i].Life > 0f && _pool[i].Age >= 0f)
			{
				order[count++] = i;
			}
		}
		if (count == 0)
		{
			return;
		}
		for (int i = 1; i < count; i++)
		{
			int key = order[i];
			float keyY = _pool[key].Pos.Y;
			int keySeq = _pool[key].Sequence;
			int j = i - 1;
			while (j >= 0)
			{
				int prev = order[j];
				float prevY = _pool[prev].Pos.Y;
				if (prevY < keyY || (prevY == keyY && _pool[prev].Sequence <= keySeq))
				{
					break;
				}
				order[j + 1] = prev;
				j--;
			}
			order[j + 1] = key;
		}

		Texture2D pixel = Game1.staminaRect;
		for (int n = 0; n < count; n++)
		{
			ref Mote m = ref _pool[order[n]];
			float t = Math.Clamp(m.Age / m.Life, 0f, 1f);
			float envelope = t < 0.10f
				? t / 0.10f
				: MathF.Pow(1f - (t - 0.10f) / 0.90f, 1.35f);
			float pulse = 0.80f + 0.20f * MathF.Sin(m.Age * 9.5f + m.Phase);
			float alpha = Math.Clamp(envelope * pulse, 0f, 1f);
			if (alpha <= 0.01f)
			{
				continue;
			}

			bool isBond = m.Kind == StardustKind.Bond;
			Color outer = isBond ? BondOuter : SecretOuter;
			Color outline = isBond ? BondOutline : SecretOutline;
			Color mid = isBond ? BondMid : SecretMid;
			Color core = isBond ? BondCore : SecretCore;
			Vector2 screen = Game1.GlobalToLocal(Game1.viewport, m.Pos);
			int cx = (int)MathF.Round(screen.X);
			int cy = (int)MathF.Round(screen.Y);

			// 22×22 十字环境光晕（alpha * 0.24f）+ 14×14 柔光外晕（alpha * 0.42f）
			Color ambientCross = outer * (alpha * 0.24f);
			b.Draw(pixel, new Rectangle(cx - 11, cy - 8, 22, 16), null, ambientCross, 0f, Vector2.Zero, SpriteEffects.None, 0.984f);
			b.Draw(pixel, new Rectangle(cx - 8, cy - 11, 16, 22), null, ambientCross, 0f, Vector2.Zero, SpriteEffects.None, 0.984f);
			b.Draw(pixel, new Rectangle(cx - 7, cy - 7, 14, 14), null, outer * (alpha * 0.42f), 0f, Vector2.Zero, SpriteEffects.None, 0.985f);

			// 10×10 高对比深色外框（浅色木墙、雪地与沙地上同样醒目）
			b.Draw(pixel, new Rectangle(cx - 5, cy - 5, 10, 10), null, outline * (alpha * 0.88f), 0f, Vector2.Zero, SpriteEffects.None, 0.986f);

			// 8×8 饱和萤火内环
			b.Draw(pixel, new Rectangle(cx - 4, cy - 4, 8, 8), null, mid * (alpha * 0.96f), 0f, Vector2.Zero, SpriteEffects.None, 0.987f);

			// 4×4 中心高光亮核
			b.Draw(pixel, new Rectangle(cx - 2, cy - 2, 4, 4), null, core * alpha, 0f, Vector2.Zero, SpriteEffects.None, 0.988f);
		}
	}

	/// <summary>清空全部活跃微粒与冷却状态（切图、新的一天、回标题时调用）。</summary>
	public void Clear()
	{
		Array.Clear(_pool, 0, MaxMotes);
		_cooldowns.Clear();
		_poolLocation = null;
	}

	private void InsertMote(in Mote mote)
	{
		int slot = -1;
		int oldestSlot = 0;
		int oldestSeq = int.MaxValue;
		for (int i = 0; i < MaxMotes; i++)
		{
			if (!_pool[i].Active)
			{
				slot = i;
				break;
			}
			if (_pool[i].Sequence < oldestSeq)
			{
				oldestSeq = _pool[i].Sequence;
				oldestSlot = i;
			}
		}
		if (slot < 0)
		{
			slot = oldestSlot;
		}
		_pool[slot] = mote;
		_pool[slot].Active = true;
		_pool[slot].Sequence = ++_seq;
	}
}
