using System;
using System.Collections.Generic;
using AISV.Core.Text;

namespace AISV.Core.Compat;

/// <summary>扩展模组在生态兼容诊断中的默认姿态。</summary>
public enum EcosystemPosture
{
	Unknown,
	ActiveCompatible,
	DefaultOptOut,
	Retired
}

/// <summary>已识别生态模组的纯元数据描述（不含角色人设与外部网址）。</summary>
public sealed record KnownEcosystemMod(
	string Key,
	string CanonicalModId,
	string DisplayName,
	EcosystemPosture Posture,
	IReadOnlyList<string> MatchTokens);

/// <summary>
/// 2025-2026 星露谷常见扩展模组的纯元数据与诊断辅助：
/// 区分默认兼容扩展、默认退出扩展与已退役模组，避免诊断页产生误报。
/// </summary>
public static class EcosystemCompat
{
	public static IReadOnlyList<KnownEcosystemMod> KnownMods { get; } = new KnownEcosystemMod[]
	{
		new("sunberry", "Skellady.SBVCP", "Sunberry Village", EcosystemPosture.ActiveCompatible,
			new[] { "Skellady.SBVCP", "Skellady.SBV", "Sunberry" }),
		new("mount_vapius", "Lumisteria.MtVapius", "Visit Mount Vapius", EcosystemPosture.ActiveCompatible,
			new[] { "Lumisteria.MtVapius", "MountVapius", "MtVapius" }),
		new("baldurs_village", "Xun.BV", "Baldur's Village", EcosystemPosture.ActiveCompatible,
			new[] { "Xun.BV", "BaldursVillage" }),
		new("ridgeside", "Rafseazz.RSVCP", "Ridgeside Village", EcosystemPosture.ActiveCompatible,
			new[] { "Rafseazz.RSVCP", "Rafseazz.RidgesideVillage", "Ridgeside" }),
		new("east_scarp", "LemurKat.EastScarp", "East Scarp", EcosystemPosture.DefaultOptOut,
			new[] { "LemurKat.EastScarp", "LemurKat.EastScarpCP", "EastScarp" }),
		new("passerby_cemetery", "PasserbyCemetery", "Passerby Cemetery", EcosystemPosture.Retired,
			new[] { "PasserbyCemetery", "Passerby" })
	};

	/// <summary>根据 Mod UniqueID 或文件夹名识别已知生态模组。</summary>
	public static KnownEcosystemMod? Identify(string? uniqueId, string? folderName = null)
	{
		string id = uniqueId?.Trim() ?? "";
		string folder = folderName?.Trim() ?? "";
		if (id.Length == 0 && folder.Length == 0)
		{
			return null;
		}
		if (IsRetiredMod(id, folder))
		{
			return KnownMods[5];
		}
		foreach (KnownEcosystemMod mod in KnownMods)
		{
			if (mod.Posture == EcosystemPosture.Retired)
			{
				continue;
			}
			if (MatchesAny(id, folder, mod.MatchTokens))
			{
				return mod;
			}
		}
		return null;
	}

	public static EcosystemPosture GetPosture(string? uniqueId, string? folderName = null)
		=> Identify(uniqueId, folderName)?.Posture ?? EcosystemPosture.Unknown;

	public static bool IsActiveCompatibleExpansion(string? uniqueId, string? folderName = null)
		=> GetPosture(uniqueId, folderName) == EcosystemPosture.ActiveCompatible;

	public static bool IsDefaultOptOutExpansion(string? uniqueId, string? folderName = null)
		=> GetPosture(uniqueId, folderName) == EcosystemPosture.DefaultOptOut;

	/// <summary>判断是否为已退役模组（如 Passerby Cemetery），用于诊断过滤避免误报。</summary>
	public static bool IsRetiredMod(string? uniqueId, string? folderName = null)
	{
		return ContainsToken(uniqueId, "PasserbyCemetery")
			|| ContainsToken(uniqueId, "Passerby")
			|| ContainsToken(folderName, "PasserbyCemetery")
			|| ContainsToken(folderName, "Passerby");
	}

	public static bool ShouldSkipDiagnosticAlert(string? uniqueId, string? folderName = null)
		=> IsRetiredMod(uniqueId, folderName);

	public static string DescribePosture(EcosystemPosture posture) => posture switch
	{
		EcosystemPosture.ActiveCompatible => Tr.Get("compat.eco.active", "已适配扩展模组，可按兼容模式参与山谷互动。"),
		EcosystemPosture.DefaultOptOut => Tr.Get("compat.eco.defaultOptOut", "默认尊重作者退出意愿；如需启用需手动覆盖设置。"),
		EcosystemPosture.Retired => Tr.Get("compat.eco.retired", "已退役扩展模组，诊断检查将自动跳过以避免误报。"),
		_ => Tr.Get("compat.eco.unknown", "常规模组，按当前村民范围设置处理。")
	};

	private static bool MatchesAny(string id, string folder, IReadOnlyList<string> tokens)
	{
		for (int i = 0; i < tokens.Count; i++)
		{
			string token = tokens[i];
			if (ContainsToken(id, token) || ContainsToken(folder, token))
			{
				return true;
			}
		}
		return false;
	}

	private static bool ContainsToken(string? input, string token)
	{
		if (string.IsNullOrWhiteSpace(input))
		{
			return false;
		}
		string trimmed = input.Trim();
		if (trimmed.Contains(token, StringComparison.OrdinalIgnoreCase))
		{
			return true;
		}
		string normalizedInput = CompactAlnum(trimmed);
		string normalizedToken = CompactAlnum(token);
		return normalizedToken.Length > 0 && normalizedInput.Contains(normalizedToken, StringComparison.OrdinalIgnoreCase);
	}

	private static string CompactAlnum(string text)
	{
		char[] buf = new char[text.Length];
		int n = 0;
		foreach (char c in text)
		{
			if (char.IsLetterOrDigit(c))
			{
				buf[n++] = c;
			}
		}
		return new string(buf, 0, n);
	}
}
