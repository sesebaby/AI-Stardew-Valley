using System;
using Microsoft.Xna.Framework;
using StardewValley;
using StardewValley.ItemTypeDefinitions;

namespace AISV.Game.Companions;

/// <summary>同伴干活时看得见、听得见的那一下：浇水的水花、清地的碎屑、收到东西时头顶冒出物品图标。只是画面和声音，不改地图。</summary>
internal static class ChoreEffects
{
	public static void Water(GameLocation loc, Vector2 tile)
	{
		if (loc != Game1.currentLocation)
		{
			return;
		}
		loc.playSound("wateringCan", tile);
		loc.temporarySprites.Add(new TemporaryAnimatedSprite(13, tile * 64f, Color.White, 10, Game1.random.NextDouble() < 0.5, 70f, 0, 64, (tile.Y * 64f + 32f) / 10000f - 0.01f, -1, 0));
	}

	public static void Harvest(GameLocation loc, Vector2 tile)
	{
		if (loc != Game1.currentLocation)
		{
			return;
		}
		loc.playSound("harvest", tile);
	}

	/// <summary>树枝砍、石头敲、杂草割，碎屑往四周飞。</summary>
	public static void Clear(GameLocation loc, Vector2 tile, StardewValley.Object what)
	{
		if (loc != Game1.currentLocation)
		{
			return;
		}
		if (what.IsTwig())
		{
			loc.playSound("axchop", tile);
			Game1.createRadialDebris(loc, 12, (int)tile.X, (int)tile.Y, 4, false, -1, false, null);
		}
		else if (what.IsBreakableStone())
		{
			loc.playSound("hammer", tile);
			Game1.createRadialDebris(loc, 14, (int)tile.X, (int)tile.Y, 4, false, -1, false, null);
		}
		else
		{
			loc.playSound("cut", tile);
		}
	}

	public static void Forage(GameLocation loc, Vector2 tile)
	{
		if (loc != Game1.currentLocation)
		{
			return;
		}
		loc.playSound("pickUpItem", tile);
	}

	public static void Pet(FarmAnimal animal)
	{
		GameLocation? loc = animal.currentLocation;
		if (loc == null || loc != Game1.currentLocation)
		{
			return;
		}
		animal.doEmote(Character.heartEmote, false);
		loc.playSound("dwop", animal.Tile);
	}

	/// <summary>收到的东西在村民头顶居中冒一下，带轻抛物线偏向玩家再淡掉。</summary>
	public static void Pop(NPC npc, Item item)
	{
		GameLocation? loc = npc.currentLocation;
		if (loc == null || loc != Game1.currentLocation)
		{
			return;
		}
		ParsedItemData data = ItemRegistry.GetDataOrErrorItem(item.QualifiedItemId);
		if (data.IsErrorItem)
		{
			return;
		}
		float driftX = 0f;
		if (Game1.player != null && Game1.player.currentLocation == loc)
		{
			float dx = Game1.player.Position.X - npc.Position.X;
			if (Math.Abs(dx) > 16f)
			{
				driftX = Math.Clamp(dx / 160f, -1.2f, 1.2f);
			}
		}
		loc.temporarySprites.Add(new TemporaryAnimatedSprite(data.GetTextureName(), data.GetSourceRect(), npc.Position + new Vector2(8f, -112f), false, 0f, Color.White)
		{
			motion = new Vector2(driftX, -2.6f),
			acceleration = new Vector2(0f, 0.08f),
			alphaFade = 0.018f,
			scale = 3f,
			layerDepth = 1f
		});
	}
}
