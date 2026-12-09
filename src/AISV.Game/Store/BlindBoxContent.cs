using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Store;
using AISV.Core.Text;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.GameData.Objects;
using StardewValley.GameData.Shops;

namespace AISV.Game.Store;

/// <summary>
/// 盲盒要的游戏数据：三种盒子各是一样物品（福袋、一番赏礼盒、黑心盒，ID 不同，放在一起不会叠成一摞），
/// Robin 店里卖的打包台（家具），镇长为黑心盒写的信。贴图是 mod 自带的画（assets/store）。
/// </summary>
public sealed class BlindBoxContent
{
	public const string FairId = "AIStardewValley.Core_BlindBoxFair";

	public const string LuckyId = "AIStardewValley.Core_BlindBoxLucky";

	public const string ShadyId = "AIStardewValley.Core_BlindBoxShady";

	public const string TableId = "AIStardewValley.Core_PackingTable";

	public const string TableQualified = "(F)" + TableId;

	public const string BoxTexture = "Mods/AIStardewValley.Core/BlindBoxes";

	/// <summary>家具数据用 / 分段，所以贴图名里只能用反斜杠。</summary>
	public const string TableTexture = "Mods\\AIStardewValley.Core\\PackingTable";

	public const string WarningMail = "AIStardewValley.Core_BlindBoxWarning";

	public const int TablePrice = 1200;

	private readonly IModHelper _helper;

	private string? _objectsLocale;

	private string? _furnitureLocale;

	public BlindBoxContent(IModHelper helper)
	{
		_helper = helper;
		_helper.Events.Content.LocaleChanged += OnLocaleChanged;
		_helper.Events.GameLoop.SaveLoaded += OnSaveLoaded;
	}

	private string CurrentLocale => _helper.Translation.Locale ?? "";

	private void OnLocaleChanged(object? sender, LocaleChangedEventArgs e) => RefreshLocalizedAssets();

	private void OnSaveLoaded(object? sender, SaveLoadedEventArgs e)
	{
		string locale = CurrentLocale;
		if (_objectsLocale != locale)
		{
			_helper.GameContent.InvalidateAllLocales("Data/Objects");
		}
		if (_furnitureLocale != null && _furnitureLocale != locale)
		{
			_helper.GameContent.InvalidateAllLocales("Data/Furniture");
		}
		SyncExistingBoxes();
	}

	/// <summary>语言切换或资产与当前语言不一致时失效缓存，确保背包、货架与获得提示即时显示当前语言的物品名与描述。</summary>
	public void RefreshLocalizedAssets()
	{
		_helper.GameContent.InvalidateAllLocales("Data/Objects");
		_helper.GameContent.InvalidateAllLocales("Data/Furniture");
		_helper.GameContent.InvalidateAllLocales("Data/Mail");
		if (Context.IsWorldReady)
		{
			SyncExistingBoxes();
		}
	}

	private static void SyncExistingBoxes()
	{
		Utility.ForEachItem(item =>
		{
			if (IsBox(item))
			{
				item.ResetParentSheetIndex();
			}
			return true;
		});
	}

	/// <summary>关掉时 Robin 不再卖打包台；已有的盒子、打包台照样有数据。</summary>
	public bool Enabled { get; set; } = true;

	public static string ItemId(string kind) => kind switch
	{
		BoxKinds.Lucky => LuckyId,
		BoxKinds.Shady => ShadyId,
		_ => FairId
	};

	public static string Qualified(string kind) => "(O)" + ItemId(kind);

	/// <summary>这样东西是哪种盲盒（不是盲盒返回 null）。</summary>
	public static string? KindOf(Item? item) => item?.QualifiedItemId switch
	{
		"(O)" + FairId => BoxKinds.Fair,
		"(O)" + LuckyId => BoxKinds.Lucky,
		"(O)" + ShadyId => BoxKinds.Shady,
		_ => null
	};

	public static bool IsBox(Item? item) => KindOf(item) != null;

	public static bool IsBoxId(string? qualifiedItemId) => qualifiedItemId is "(O)" + FairId or "(O)" + LuckyId or "(O)" + ShadyId;

	/// <summary>贴图里第几格：0 = 朴素棕色牛皮纸麻绳盒（黑心盒）、1 = 暖奶油冬日星红丝带礼盒（良心福袋）、2 = 铱星紫金星芒匣（一番赏礼盒）。</summary>
	public static int Sprite(string kind) => kind switch
	{
		BoxKinds.Lucky => 2,
		BoxKinds.Shady => 0,
		_ => 1
	};

	public static string Name(string kind) => kind switch
	{
		BoxKinds.Lucky => Tr.Get("blindbox.kind.lucky", "一番赏礼盒"),
		BoxKinds.Shady => Tr.Get("blindbox.kind.shady", "黑心盒"),
		_ => Tr.Get("blindbox.kind.fair", "福袋")
	};

	/// <summary>镇上的人眼里的叫法：黑心盒从外面看就是普通盲盒。</summary>
	public static string PublicName(string kind) => kind == BoxKinds.Shady ? Tr.Get("blindbox.kind.public", "盲盒") : Name(kind);

	public void OnAssetRequested(AssetRequestedEventArgs e)
	{
		if (e.NameWithoutLocale.IsEquivalentTo("Data/Objects"))
		{
			e.Edit(asset =>
			{
				_objectsLocale = CurrentLocale;
				IDictionary<string, ObjectData> data = asset.AsDictionary<string, ObjectData>().Data;
				foreach (string kind in BoxKinds.All)
				{
					data[ItemId(kind)] = new ObjectData
					{
						Name = "AIStardewValley BlindBox " + kind,
						DisplayName = Name(kind),
						Description = kind switch
						{
							BoxKinds.Lucky => Tr.Get("blindbox.desc.lucky", "铱星紫金匣，里面藏着一件值钱的头奖。摆上小超市的货架卖，或者拿在手上点一下自己拆开。"),
							BoxKinds.Shady => Tr.Get("blindbox.desc.shady", "牛皮纸包着、麻绳捆着，里面装的东西不值这个价。卖出去被拆穿，镇上的人会知道。"),
							_ => Tr.Get("blindbox.desc.fair", "系着红丝带的暖色礼盒。摆上小超市的货架卖，或者拿在手上点一下自己拆开。")
						},
						Type = "Basic",
						Category = 0,
						Price = 0,
						Edibility = -300,
						Texture = BoxTexture,
						SpriteIndex = Sprite(kind),
						CanBeGivenAsGift = false,
						CanBeTrashed = false,
						ExcludeFromFishingCollection = true,
						ExcludeFromShippingCollection = true,
						ExcludeFromRandomSale = true,
						ContextTags = new List<string> { "aisv_blindbox", "not_giftable", "not_placeable" }
					};
				}
			}, AssetEditPriority.Late);
		}
		else if (e.NameWithoutLocale.IsEquivalentTo(BoxTexture))
		{
			e.LoadFrom(() => Load("blind_boxes.png"), AssetLoadPriority.Exclusive);
		}
		else if (e.NameWithoutLocale.IsEquivalentTo(TableTexture))
		{
			e.LoadFrom(() => Load("packing_table.png"), AssetLoadPriority.Exclusive);
		}
		else if (e.NameWithoutLocale.IsEquivalentTo("Data/Furniture"))
		{
			e.Edit(asset =>
			{
				_furnitureLocale = CurrentLocale;
				asset.AsDictionary<string, string>().Data[TableId] =
					$"{TableId}/other/2 2/2 1/1/{TablePrice}/-1/{Tr.Get("blindbox.table", "盲盒打包台").Replace("/", " ")}/0/{TableTexture}/true";
			}, AssetEditPriority.Late);
		}
		else if (e.NameWithoutLocale.IsEquivalentTo("Data/Shops") && Enabled)
		{
			e.Edit(asset =>
			{
				if (asset.AsDictionary<string, ShopData>().Data.TryGetValue("Carpenter", out ShopData? shop) && shop.Items.All(i => i.Id != TableQualified))
				{
					shop.Items.Add(new ShopItemData { Id = TableQualified, ItemId = TableQualified, Price = TablePrice });
				}
			}, AssetEditPriority.Late);
		}
		else if (e.NameWithoutLocale.IsEquivalentTo("Data/Mail"))
		{
			e.Edit(asset => asset.AsDictionary<string, string>().Data[WarningMail] = Tr.Get("blindbox.warningMail", "@：^这几天好几位镇民来找我，说你店里的盲盒拆开全是不值钱的东西。^做买卖讲的是信用。盒子里装什么你自己清楚，别把大家当傻子。^再这样下去，就没人进你的店了。^   -刘易斯镇长").Replace("\n", "^"), AssetEditPriority.Late);
		}
	}

	private Texture2D Load(string file)
	{
		using System.IO.FileStream stream = System.IO.File.OpenRead(System.IO.Path.Combine(_helper.DirectoryPath, "assets", "store", file));
		Texture2D tex = Texture2D.FromStream(Game1.graphics.GraphicsDevice, stream);
		Color[] px = new Color[tex.Width * tex.Height];
		tex.GetData(px);
		for (int i = 0; i < px.Length; i++)
		{
			px[i] = px[i].A == 255 ? px[i] : Color.FromNonPremultiplied(px[i].R, px[i].G, px[i].B, px[i].A);
		}
		tex.SetData(px);
		return tex;
	}
}
