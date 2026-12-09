using System.Linq;
using System.Text.RegularExpressions;

namespace AISV.Core.Dialogue;

/// <summary>
/// 村民嘴里不该出现的话：AI 自报身份、客服套话（“希望对你有帮助”）、元叙事（“根据人设”“以下是回复”）和括号注释。
/// 提示词不让写，模型偶尔还写：显示前整句去掉。整段都是这种话时原样留着（总比不说话好，日志里看得出来）。
/// 只认很明显的说法：店主说“有什么需要吗”这种正常台词不动。只在 AI 对话出口用（回复解析、开场白整理），来信、周报、界面文字不过这一道。
/// </summary>
public static class DialogueGuard
{
	private static readonly Regex Sentence = new Regex(@"(?<=[。！？!?…～~])(?![。！？!?…～~”」』""'）)])|(?<=[.!?])(?=\s)", RegexOptions.Compiled);

	private static readonly Regex Note = new Regex(@"\s*[（(]\s*(?:注|备注|说明|旁白|OOC|Note|note)\s*[:：][^（）()]*[）)]\s*", RegexOptions.Compiled);

	// “以下是阿比盖尔的回复：……”“Here is Abigail's reply: …”：只去掉前面这截。
	private static readonly Regex Lead = new Regex(@"^\s*(?:(?:以下|下面)是.{0,12}(?:回复|回答|对话|台词)\s*[:：]|here(?:'s| is) .{0,24}(?:reply|response|answer|line)\s*:)\s*", RegexOptions.Compiled | RegexOptions.IgnoreCase);

	// 只认明确自报 AI 身份、明确在讲“提示词/人设”的说法。“随时来诊所”“很高兴为你服务”“角色扮演游戏”“按照设定的温度”这些
	// 村民本来就会说的话不算：宁可漏掉几句套话，也不误删正常台词。
	private static readonly Regex Bad = new Regex(string.Join("|", new[]
	{
		// AI 身份
		@"作为(?:一个|一名)?(?:AI|ＡＩ|人工智能|语言模型|大模型|AI ?助手|虚拟助手)",
		@"我(?:只)?(?:是|只是)(?:一个|一名)?(?:AI|ＡＩ|人工智能|语言模型|大模型|AI ?助手|虚拟助手|聊天机器人)",
		@"\bas an? (?:ai|language model|ai assistant)\b",
		@"\bi(?:['’]m| am) (?:just )?an? (?:ai|language model|virtual assistant|chatbot)\b",
		@"\bai language model\b",
		// 套话：只认 AI 收尾时那句
		@"希望(?:这|以上|我的(?:回答|建议))(?:些|个)?(?:信息|内容|回答)?(?:能)?对(?:你|您)有(?:所)?帮助",
		@"\bi hope (?:this|my (?:answer|response)) helps\b",
		// 元叙事
		@"(?:根据|按照)我的(?:人设|设定|角色设定)|系统提示词?|(?:我的|这段)提示词",
		@"以下是.{0,12}(?:回复|回答|对话|台词)\s*[:：]",
		@"\b(?:system prompt|my (?:character|persona) (?:card|prompt))\b"
	}), RegexOptions.Compiled | RegexOptions.IgnoreCase);

	public static string Clean(string? text)
	{
		string raw = (text ?? "").Trim();
		if (raw.Length == 0)
		{
			return raw;
		}
		string noted = Note.Replace(Lead.Replace(raw, ""), " ").Trim();
		string[] parts = Sentence.Split(noted);
		if (!parts.Any(p => Bad.IsMatch(p)))
		{
			return noted.Length > 0 ? noted : raw;
		}
		string kept = string.Concat(parts.Where(p => !Bad.IsMatch(p))).Trim();
		return kept.Length > 0 ? kept : raw;
	}
}
