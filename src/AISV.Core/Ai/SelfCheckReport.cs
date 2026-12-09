using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace AISV.Core.Ai;

/// <summary>Self-check diagnostic severity levels.</summary>
public enum TrafficLight
{
	Green = 0,
	Yellow = 1,
	Red = 2
}

/// <summary>Single diagnostic item produced by self-check.</summary>
public sealed record SelfCheckItem(
	string Id,
	string Title,
	TrafficLight Light,
	string Summary,
	string FixHint,
	int? LatencyMs = null,
	string? ActionRoute = null);

/// <summary>Aggregated self-check report with redacted export text.</summary>
public sealed class SelfCheckSnapshot
{
	private readonly IReadOnlyList<SelfCheckItem> _items = Array.Empty<SelfCheckItem>();
	private readonly string _redactedReportText = string.Empty;

	public SelfCheckSnapshot()
	{
	}

	public SelfCheckSnapshot(DateTime generatedUtc, IReadOnlyList<SelfCheckItem>? items, string? rawReportText = null)
	{
		GeneratedUtc = generatedUtc;
		Items = items ?? Array.Empty<SelfCheckItem>();
		RedactedReportText = rawReportText ?? string.Empty;
	}

	public DateTime GeneratedUtc { get; init; } = DateTime.UtcNow;

	public IReadOnlyList<SelfCheckItem> Items
	{
		get => _items;
		init => _items = value ?? Array.Empty<SelfCheckItem>();
	}

	public int GreenCount => CountByLight(TrafficLight.Green);

	public int YellowCount => CountByLight(TrafficLight.Yellow);

	public int RedCount => CountByLight(TrafficLight.Red);

	public TrafficLight OverallLight
	{
		get
		{
			bool hasYellow = false;
			for (int i = 0; i < _items.Count; i++)
			{
				TrafficLight light = _items[i].Light;
				if (light == TrafficLight.Red)
				{
					return TrafficLight.Red;
				}
				if (light == TrafficLight.Yellow)
				{
					hasYellow = true;
				}
			}
			return hasYellow ? TrafficLight.Yellow : TrafficLight.Green;
		}
	}

	public string RedactedReportText
	{
		get => _redactedReportText;
		init => _redactedReportText = SelfCheckSanitizer.Redact(value);
	}

	private int CountByLight(TrafficLight target)
	{
		int count = 0;
		for (int i = 0; i < _items.Count; i++)
		{
			if (_items[i].Light == target)
			{
				count++;
			}
		}
		return count;
	}
}

/// <summary>Scrubs secrets, personal home directory paths, and email addresses from diagnostic text.</summary>
public static class SelfCheckSanitizer
{
	private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);

	private static readonly Regex BearerRegex = new(
		@"\bBearer[ \t]+[A-Za-z0-9._~+/=-]+",
		RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
		RegexTimeout);

	private static readonly Regex QueryParamSecretRegex = new(
		@"((?<=[?&])(?:key|api[_-]?key|token|access_token)=)(?!\[REDACTED_KEY\])([^&\s#""'\r\n]+)",
		RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
		RegexTimeout);

	private static readonly Regex SkKeyRegex = new(
		@"sk-[A-Za-z0-9_-]{8,}",
		RegexOptions.Compiled | RegexOptions.CultureInvariant,
		RegexTimeout);

	private static readonly Regex QuotedSecretRegex = new(
		@"((?:api[_-]?key|token|secret|password|authorization)[""']?[ \t]*[:=][ \t]*)([""'])(?!\[REDACTED_KEY\])([^""'\r\n]+)\2",
		RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
		RegexTimeout);

	private static readonly Regex UnquotedSecretRegex = new(
		@"((?:api[_-]?key|token|secret|password|authorization)[ \t]*[:=][ \t]*)(?!\[REDACTED_KEY\])([^\s""'&#\r\n,;}\]]+)",
		RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
		RegexTimeout);

	private static readonly Regex WindowsUserPathRegex = new(
		@"([A-Za-z]):\\Users\\(?:[^\\/:*?""<>|\r\n\t,;]+(?=[\\/])|[^\s\\/:*?""<>|,;]+(?: +[^\s\\/:*?""<>|,;]+)*(?=[ \t]*(?:$|[\r\n""'\t,;)\]])))",
		RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
		RegexTimeout);

	private static readonly Regex WindowsSlashUserPathRegex = new(
		@"([A-Za-z]):/Users/(?:[^\\/:*?""<>|\r\n\t,;]+(?=[\\/])|[^\s\\/:*?""<>|,;]+(?: +[^\s\\/:*?""<>|,;]+)*(?=[ \t]*(?:$|[\r\n""'\t,;)\]])))",
		RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
		RegexTimeout);

	private static readonly Regex LinuxHomePathRegex = new(
		@"/home/(?:[^\\/:*?""<>|\r\n\t,;]+(?=/)|[^\s\\/:*?""<>|,;]+(?: +[^\s\\/:*?""<>|,;]+)*(?=[ \t]*(?:$|[\r\n""'\t,;)\]])))",
		RegexOptions.Compiled | RegexOptions.CultureInvariant,
		RegexTimeout);

	private static readonly Regex MacUserPathRegex = new(
		@"(?<![A-Za-z]:)/Users/(?:[^\\/:*?""<>|\r\n\t,;]+(?=/)|[^\s\\/:*?""<>|,;]+(?: +[^\s\\/:*?""<>|,;]+)*(?=[ \t]*(?:$|[\r\n""'\t,;)\]])))",
		RegexOptions.Compiled | RegexOptions.CultureInvariant,
		RegexTimeout);

	private static readonly Regex EmailRegex = new(
		@"(?<![A-Za-z0-9._%+-])[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}",
		RegexOptions.Compiled | RegexOptions.CultureInvariant,
		RegexTimeout);

	public static string Redact(string? input)
	{
		if (string.IsNullOrEmpty(input))
		{
			return string.Empty;
		}

		string text = input;
		try
		{
			text = BearerRegex.Replace(text, "[REDACTED_KEY]");
			text = QueryParamSecretRegex.Replace(text, static m =>
			{
				string val = m.Groups[2].Value.Trim();
				if (string.Equals(val, "[REDACTED_KEY]", StringComparison.Ordinal))
				{
					return m.Value;
				}
				return string.Concat(m.Groups[1].Value, "[REDACTED_KEY]");
			});
			text = SkKeyRegex.Replace(text, "[REDACTED_KEY]");
			text = QuotedSecretRegex.Replace(text, static m =>
			{
				string val = m.Groups[3].Value.Trim();
				if (string.Equals(val, "[REDACTED_KEY]", StringComparison.Ordinal))
				{
					return m.Value;
				}
				string quote = m.Groups[2].Value;
				return string.Concat(m.Groups[1].Value, quote, "[REDACTED_KEY]", quote);
			});
			text = UnquotedSecretRegex.Replace(text, static m =>
			{
				string val = m.Groups[2].Value.Trim();
				if (string.Equals(val, "[REDACTED_KEY]", StringComparison.Ordinal))
				{
					return m.Value;
				}
				return string.Concat(m.Groups[1].Value, "[REDACTED_KEY]");
			});
			text = WindowsUserPathRegex.Replace(text, @"$1:\Users\<user>");
			text = WindowsSlashUserPathRegex.Replace(text, "$1:/Users/<user>");
			text = LinuxHomePathRegex.Replace(text, "/home/<user>");
			text = MacUserPathRegex.Replace(text, "/Users/<user>");
			text = EmailRegex.Replace(text, "[REDACTED_EMAIL]");
		}
		catch (RegexMatchTimeoutException)
		{
			return "[REDACTED_TRUNCATED]";
		}

		return text;
	}
}
