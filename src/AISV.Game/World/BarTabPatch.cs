using System;
using AISV.Core.Diagnostics;
using HarmonyLib;
using StardewValley;
using StardewValley.Menus;

namespace AISV.Game.World;

/// <summary>在格斯的店里优先核销酒馆抵用券，钱不够时再记账：商店算钱时把可用抵用券与还能赊的额度一并算进去，扣钱时全同步零阻塞。</summary>
public static class BarTabPatch
{
	/// <summary>这家店现在还能赊多少（不能赊时为 0）。</summary>
	public static Func<string, int>? Room { get; set; }

	/// <summary>记账：店、金额。</summary>
	public static Action<string, int>? Charge { get; set; }

	/// <summary>这家店当前可用的酒馆抵用券余额（不适用时为 0）。</summary>
	public static Func<string, int>? VoucherRoom { get; set; }

	/// <summary>同步核销酒馆抵用券（店、最多需要金额 → 实际核销金额）。</summary>
	public static Func<string, int, int>? SpendVoucher { get; set; }

	private static ILog _log = NullLog.Instance;

	public static void Apply(Harmony harmony, ILog log)
	{
		_log = log;
		harmony.Patch(AccessTools.Method(typeof(ShopMenu), nameof(ShopMenu.getPlayerCurrencyAmount)), postfix: new HarmonyMethod(typeof(BarTabPatch), nameof(Amount)));
		harmony.Patch(AccessTools.Method(typeof(ShopMenu), nameof(ShopMenu.chargePlayer)), prefix: new HarmonyMethod(typeof(BarTabPatch), nameof(Pay)));
	}

	private static string? Shop(Farmer who, int currency) => currency == 0 && who.IsLocalPlayer && Game1.activeClickableMenu is ShopMenu m ? m.ShopId : null;

	private static void Amount(Farmer __0, int __1, ref int __result)
	{
		try
		{
			if (Shop(__0, __1) is string shop)
			{
				int room = Math.Max(0, Room?.Invoke(shop) ?? 0);
				int voucher = Math.Max(0, VoucherRoom?.Invoke(shop) ?? 0);
				long extra = (long)room + voucher;
				if (extra > 0)
				{
					__result = (int)Math.Min(int.MaxValue, (long)__result + extra);
				}
			}
		}
		catch (Exception ex)
		{
			_log.Warn("酒账：算钱出错：" + ex.Message);
		}
	}

	private static bool Pay(Farmer __0, int __1, int __2)
	{
		Farmer who = __0;
		int amount = __2;
		try
		{
			if (amount <= 0 || Shop(who, __1) is not string shop)
			{
				return true;
			}
			int voucherAvail = Math.Max(0, VoucherRoom?.Invoke(shop) ?? 0);
			int tabRoom = Math.Max(0, Room?.Invoke(shop) ?? 0);
			if (voucherAvail <= 0 && amount <= who.Money)
			{
				return true;
			}
			long totalFunds = (long)Math.Max(0, who.Money) + voucherAvail + tabRoom;
			if (amount > totalFunds)
			{
				return true;
			}
			int usedVoucher = voucherAvail > 0
				? Math.Clamp(SpendVoucher?.Invoke(shop, Math.Min(amount, voucherAvail)) ?? 0, 0, amount)
				: 0;
			int rem = amount - usedVoucher;
			if (rem <= who.Money)
			{
				who.Money -= rem;
				return false;
			}
			int owed = rem - who.Money;
			if (owed > tabRoom)
			{
				return true;
			}
			Charge?.Invoke(shop, owed);
			who.Money = 0;
			return false;
		}
		catch (Exception ex)
		{
			_log.Warn("酒账：记账出错：" + ex.Message);
			return true;
		}
	}
}
