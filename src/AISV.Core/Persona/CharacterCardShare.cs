using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace AISV.Core.Persona;

public enum ShareCodeError
{
	None,
	Empty,
	InvalidPrefix,
	InvalidChecksum,
	TooLarge,
	CorruptPayload
}

/// <summary>
/// 角色卡分享码编解码器。
/// 线格式：<c>AISV1:&lt;Base64Url(Gzip(compactUtf8Json))&gt;.&lt;CRC16&gt;</c>
/// 其中 <c>&lt;CRC16&gt;</c> 为对 Base64Url 载荷 UTF-8 字节计算的 CRC-16/CCITT-FALSE（初值 0xFFFF，多项式 0x1021）的 4 位大写十六进制。
/// 解码时对 Gzip 解压输出强制设置 32,768 字节硬上限，防止压缩炸弹攻击。
/// </summary>
public static class CharacterCardShare
{
	public const string Prefix = "AISV1:";

	public const int MaxDecompressedBytes = 32768;

	private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

	private static readonly Regex LegacyChildHintRegex = new(
		@"\b(child|teen|teenager|minor)\b|儿童|少年|未成年|小孩|幼童|小学生",
		RegexOptions.IgnoreCase | RegexOptions.Compiled);

	private static readonly JsonSerializerOptions CompactJson = new JsonSerializerOptions
	{
		WriteIndented = false,
		PropertyNameCaseInsensitive = true,
		Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
	};

	private sealed class StudioSharePayload
	{
		public string Personality { get; set; } = "";
		public string Appearance { get; set; } = "";
		public string Lore { get; set; } = "";
		public string SocialTags { get; set; } = "";
		public string Speech { get; set; } = "";
		public string DisplayName { get; set; } = "";
		public List<string> Examples { get; set; } = new();

		[JsonPropertyName("studio")]
		public CustomNpcDraft? Studio { get; set; }
	}

	public static string Encode(CharacterCard card)
	{
		if (card == null)
		{
			throw new ArgumentNullException(nameof(card));
		}
		CharacterCard clean = CleanCard(card);
		byte[] jsonBytes = StrictUtf8.GetBytes(JsonSerializer.Serialize(clean, CompactJson));
		return PackBytes(jsonBytes);
	}

	/// <summary>
	/// 编码带工坊外观与生活设定的向后兼容 AISV1: 分享码：
	/// 在标准 7 字段旁内嵌可选 "studio" 块，剥离所有本地 PNG 路径；若未压缩 JSON 超过 32 KB 返回空串与 TooLarge。
	/// </summary>
	public static string EncodeStudio(CharacterCard card, CustomNpcDraft draft) =>
		EncodeStudio(card, draft, out _);

	/// <summary>编码带 "studio" 块的分享码并输出错误码（超过 MaxDecompressedBytes 返回 ShareCodeError.TooLarge）。</summary>
	public static string EncodeStudio(CharacterCard card, CustomNpcDraft draft, out ShareCodeError error)
	{
		TryEncodeStudio(card, draft, out string code, out error);
		return code;
	}

	/// <summary>尝试编码带 "studio" 块的分享码（若超 32 KB 返回 false 且 error = TooLarge）。</summary>
	public static bool TryEncodeStudio(CharacterCard card, CustomNpcDraft draft, out string code, out ShareCodeError error)
	{
		if (card == null)
		{
			throw new ArgumentNullException(nameof(card));
		}
		if (draft == null)
		{
			throw new ArgumentNullException(nameof(draft));
		}

		CharacterCard cleanCard = CleanCard(card);
		CustomNpcDraft cleanDraft = StripLocalPaths(CustomNpcStudioRules.NormalizeDraft(draft));

		StudioSharePayload payloadObj = new()
		{
			Personality = cleanCard.Personality,
			Appearance = cleanCard.Appearance,
			Lore = cleanCard.Lore,
			SocialTags = cleanCard.SocialTags,
			Speech = cleanCard.Speech,
			DisplayName = cleanCard.DisplayName,
			Examples = cleanCard.Examples,
			Studio = cleanDraft
		};

		byte[] jsonBytes = StrictUtf8.GetBytes(JsonSerializer.Serialize(payloadObj, CompactJson));
		if (jsonBytes.Length > MaxDecompressedBytes)
		{
			code = "";
			error = ShareCodeError.TooLarge;
			return false;
		}
		code = PackBytes(jsonBytes);
		error = ShareCodeError.None;
		return true;
	}

	public static CharacterCard? Decode(string? code) => TryDecode(code, out CharacterCard? card, out _) ? card : null;

	public static bool TryDecode(string? code, out CharacterCard? card, out ShareCodeError error)
	{
		card = null;
		if (!TryDecompressJson(code, out string json, out error))
		{
			return false;
		}
		CharacterCard? parsed = CharacterCard.FromJson(json);
		if (parsed == null)
		{
			error = ShareCodeError.CorruptPayload;
			return false;
		}
		card = parsed;
		error = ShareCodeError.None;
		return true;
	}

	/// <summary>
	/// 解码工坊分享码（兼容旧版无 "studio" 块的 AISV1: 码）：
	/// 解码后无条件清空本地 PNG 路径字段并执行 NormalizeDraft；旧版分享码自动从 CharacterCard 合成安全起手草稿（hasStudioAppearance = false）。
	/// </summary>
	public static bool TryDecodeStudio(
		string? code,
		out CharacterCard? card,
		out CustomNpcDraft? draft,
		out bool hasStudioAppearance,
		out ShareCodeError error)
	{
		card = null;
		draft = null;
		hasStudioAppearance = false;

		if (!TryDecompressJson(code, out string json, out error))
		{
			return false;
		}

		CharacterCard? parsedCard = CharacterCard.FromJson(json);
		if (parsedCard == null)
		{
			error = ShareCodeError.CorruptPayload;
			return false;
		}

		CustomNpcDraft? studioDraft = null;
		bool foundStudio = false;
		try
		{
			using JsonDocument doc = JsonDocument.Parse(json);
			if (doc.RootElement.ValueKind != JsonValueKind.Object)
			{
				error = ShareCodeError.CorruptPayload;
				return false;
			}
			foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
			{
				if (string.Equals(prop.Name, "studio", StringComparison.OrdinalIgnoreCase)
					&& prop.Value.ValueKind == JsonValueKind.Object)
				{
					CustomNpcDraft? raw = JsonSerializer.Deserialize<CustomNpcDraft>(prop.Value.GetRawText(), CompactJson);
					if (raw != null)
					{
						studioDraft = StripLocalPaths(CustomNpcStudioRules.NormalizeDraft(StripLocalPaths(raw)));
						foundStudio = true;
					}
					break;
				}
			}
		}
		catch (JsonException)
		{
			error = ShareCodeError.CorruptPayload;
			return false;
		}

		card = parsedCard;
		if (foundStudio && studioDraft != null)
		{
			draft = studioDraft;
			hasStudioAppearance = true;
		}
		else
		{
			draft = SynthesizeStarterDraftFromCard(parsedCard);
			hasStudioAppearance = false;
		}

		error = ShareCodeError.None;
		return true;
	}

	private static CharacterCard CleanCard(CharacterCard card) => new CharacterCard
	{
		Personality = card.Personality ?? "",
		Appearance = card.Appearance ?? "",
		Lore = card.Lore ?? "",
		SocialTags = card.SocialTags ?? "",
		Speech = card.Speech ?? "",
		DisplayName = card.DisplayName ?? "",
		Examples = card.Examples != null ? new List<string>(card.Examples) : new List<string>()
	}.Normalized();

	private static CustomNpcDraft StripLocalPaths(CustomNpcDraft draft)
	{
		draft.CustomSpriteBaseName = "";
		draft.CustomPortraitBaseName = "";
		draft.Appearance ??= new CustomNpcAppearance();
		draft.Appearance.CustomSpritePngPath = "";
		draft.Appearance.CustomPortraitPngPath = "";
		return draft;
	}

	private static CustomNpcDraft SynthesizeStarterDraftFromCard(CharacterCard card)
	{
		CustomNpcDraft starter = CustomNpcStudioRules.CreateStarterDraft();
		string shown = string.IsNullOrWhiteSpace(card.DisplayName) ? starter.DisplayName : card.DisplayName.Trim();
		starter.DisplayName = shown;
		starter.NpcId = CustomNpcStudioRules.SanitizeNpcId(shown);
		starter.Personality = card.Personality ?? "";
		starter.Lore = card.Lore ?? "";
		starter.SpeechStyle = card.Speech ?? "";
		starter.Examples = card.Examples != null ? new List<string>(card.Examples) : new List<string>();

		List<string> tags = new();
		if (!string.IsNullOrWhiteSpace(card.SocialTags))
		{
			foreach (string part in card.SocialTags.Split(new[] { '、', ',', '，', '/', '|' }, StringSplitOptions.RemoveEmptyEntries))
			{
				string clean = part.Trim();
				if (clean.Length > 0 && !tags.Contains(clean, StringComparer.OrdinalIgnoreCase))
				{
					tags.Add(clean);
				}
			}
		}
		if (tags.Count > 0)
		{
			starter.Occupation = tags[0];
			starter.Traits = tags.Take(CustomNpcStudioRules.MaxTraits).ToList();
		}

		string combinedText = $"{card.Personality} {card.Appearance} {card.Lore}";
		if (ChildSafety.IsChildCoded(starter.NpcId, null, combinedText) || LegacyChildHintRegex.IsMatch(combinedText))
		{
			starter.Appearance.Age = "Child";
			starter.CanRomance = false;
		}
		return StripLocalPaths(CustomNpcStudioRules.NormalizeDraft(starter));
	}

	private static string PackBytes(byte[] jsonBytes)
	{
		byte[] compressed;
		using (MemoryStream ms = new MemoryStream())
		{
			using (GZipStream gz = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
			{
				gz.Write(jsonBytes, 0, jsonBytes.Length);
			}
			compressed = ms.ToArray();
		}
		string payload = Base64UrlEncode(compressed);
		ushort crc = Crc16CcittFalse(Encoding.UTF8.GetBytes(payload));
		return $"{Prefix}{payload}.{crc:X4}";
	}

	private static bool TryDecompressJson(string? code, out string json, out ShareCodeError error)
	{
		json = "";
		if (string.IsNullOrWhiteSpace(code))
		{
			error = ShareCodeError.Empty;
			return false;
		}
		string compact = StripWhitespace(code);
		if (compact.Length == 0)
		{
			error = ShareCodeError.Empty;
			return false;
		}
		if (!compact.StartsWith(Prefix, StringComparison.Ordinal))
		{
			error = ShareCodeError.InvalidPrefix;
			return false;
		}
		string body = compact.Substring(Prefix.Length);
		int dot = body.IndexOf('.');
		if (dot <= 0 || dot != body.LastIndexOf('.'))
		{
			error = ShareCodeError.CorruptPayload;
			return false;
		}
		string payload = body.Substring(0, dot);
		string checksumText = body.Substring(dot + 1);
		if (checksumText.Length != 4 || !ushort.TryParse(checksumText, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort expectedCrc))
		{
			error = ShareCodeError.InvalidChecksum;
			return false;
		}
		ushort actualCrc = Crc16CcittFalse(Encoding.UTF8.GetBytes(payload));
		if (actualCrc != expectedCrc)
		{
			error = ShareCodeError.InvalidChecksum;
			return false;
		}
		if (!TryBase64UrlDecode(payload, out byte[] compressed))
		{
			error = ShareCodeError.CorruptPayload;
			return false;
		}
		byte[] decompressed;
		try
		{
			using MemoryStream input = new MemoryStream(compressed);
			using GZipStream gz = new GZipStream(input, CompressionMode.Decompress);
			using MemoryStream output = new MemoryStream();
			byte[] buffer = new byte[2048];
			int total = 0;
			int read;
			while ((read = gz.Read(buffer, 0, buffer.Length)) > 0)
			{
				total += read;
				if (total > MaxDecompressedBytes)
				{
					error = ShareCodeError.TooLarge;
					return false;
				}
				output.Write(buffer, 0, read);
			}
			decompressed = output.ToArray();
		}
		catch (Exception ex) when (ex is InvalidDataException or IOException)
		{
			error = ShareCodeError.CorruptPayload;
			return false;
		}
		try
		{
			json = StrictUtf8.GetString(decompressed);
		}
		catch (DecoderFallbackException)
		{
			error = ShareCodeError.CorruptPayload;
			return false;
		}
		error = ShareCodeError.None;
		return true;
	}

	internal static ushort Crc16CcittFalse(ReadOnlySpan<byte> data)
	{
		ushort crc = 0xFFFF;
		foreach (byte b in data)
		{
			crc ^= (ushort)(b << 8);
			for (int i = 0; i < 8; i++)
			{
				crc = (crc & 0x8000) != 0 ? (ushort)((crc << 1) ^ 0x1021) : (ushort)(crc << 1);
			}
		}
		return crc;
	}

	private static string StripWhitespace(string raw)
	{
		StringBuilder sb = new StringBuilder(raw.Length);
		foreach (char c in raw)
		{
			if (!char.IsWhiteSpace(c))
			{
				sb.Append(c);
			}
		}
		return sb.ToString();
	}

	private static string Base64UrlEncode(byte[] bytes) =>
		Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_').TrimEnd('=');

	private static bool TryBase64UrlDecode(string text, out byte[] bytes)
	{
		bytes = Array.Empty<byte>();
		if (text.Length == 0 || text.Length % 4 == 1)
		{
			return false;
		}
		foreach (char c in text)
		{
			bool validUrlChar = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
			if (!validUrlChar)
			{
				return false;
			}
		}
		string b64 = text.Replace('-', '+').Replace('_', '/');
		b64 = (b64.Length % 4) switch
		{
			2 => b64 + "==",
			3 => b64 + "=",
			_ => b64
		};
		try
		{
			bytes = Convert.FromBase64String(b64);
			return true;
		}
		catch (FormatException)
		{
			return false;
		}
	}
}
