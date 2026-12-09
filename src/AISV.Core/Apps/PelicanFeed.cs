using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace AISV.Core.Apps;

public enum PostSource
{
	Gossip,
	Diary,
	Promo,
	Photo
}

/// <summary>可以发成帖子的一段内容。<see cref="Npc"/> 为空时由海莉来发。</summary>
public sealed record PostMemory(int TotalDay, int Day, string Season, int Year, string Text, string Npc = "", string Image = "", string Photographer = "", string CustomTag = "", int Likes = 0);

public sealed record PostComment(string Npc, string Text);

public sealed record PelicanPost(PostSource Source, string Npc, int Expression, int Day, string Season, int Year, string Caption, string Hashtag, int Likes, IReadOnlyList<PostComment> Comments, string Image = "", string Photographer = "");

/// <summary>鹈鹕图：把八卦、农夫日记和推广海报排成帖子，配上点赞数、标签和两条评论（都按内容固定）。</summary>
public static class PelicanFeed
{
	public const int MaxPosts = 24;

	public const int CaptionLength = 180;

	public const int CommentsPerPost = 2;

	public const int CommentLines = 18;

	public const int Hashtags = 12;

	public const int DiaryIntros = 8;

	public const int PromoCommentLines = 6;

	public const int PromoHashtags = 4;

	public const string Haley = "Haley";

	public static readonly IReadOnlyList<string> Commenters = new[] { "Haley", "Sebastian", "Sam", "Abigail", "Alex", "Emily", "Leah", "Maru" };

	/// <param name="text">按键取文字：(键, 序号) → 那一句（键是 diary / tag / comment / promo.comment / promo.tag）。</param>
	/// <param name="commenters">可选动态评论村民池（如全镇启用且非儿童村民）；为 null 或空时回退 <see cref="Commenters"/>。</param>
	public static IReadOnlyList<PelicanPost> Build(IEnumerable<PostMemory> gossip, IEnumerable<PostMemory> diary, IEnumerable<PostMemory> promo, Func<string, int, string> text, IReadOnlyList<string>? commenters = null) =>
		Build(gossip, diary, promo, Array.Empty<PostMemory>(), text, commenters);

	/// <param name="text">按键取文字：(键, 序号) → 那一句（键是 diary / tag / comment / promo.comment / promo.tag）。</param>
	/// <param name="commenters">可选动态评论村民池（如全镇启用且非儿童村民）；为 null 或空时回退 <see cref="Commenters"/>。</param>
	public static IReadOnlyList<PelicanPost> Build(IEnumerable<PostMemory> gossip, IEnumerable<PostMemory> diary, IEnumerable<PostMemory> promo, IEnumerable<PostMemory>? photos, Func<string, int, string> text, IReadOnlyList<string>? commenters = null)
	{
		IReadOnlyList<string> activeCommenters = ResolveCommenters(commenters);
		var all = (gossip ?? Enumerable.Empty<PostMemory>()).Where(Usable).Select(m => (Memory: m, Source: PostSource.Gossip))
			.Concat((diary ?? Enumerable.Empty<PostMemory>()).Where(Usable).Select(m => (Memory: m, Source: PostSource.Diary)))
			.Concat((promo ?? Enumerable.Empty<PostMemory>()).Where(Usable).Select(m => (Memory: m, Source: PostSource.Promo)))
			.Concat((photos ?? Enumerable.Empty<PostMemory>()).Where(Usable).Select(m => (Memory: m, Source: PostSource.Photo)))
			.OrderByDescending(p => p.Memory.TotalDay)
			.ThenBy(p => p.Source == PostSource.Promo ? 0 : p.Source == PostSource.Photo ? 1 : 2)
			.ThenBy(p => p.Source)
			.Take(MaxPosts);
		List<PelicanPost> posts = new List<PelicanPost>();
		int prevTagIdx = -1;
		int prevDiaryIdx = -1;
		HashSet<int> prevCommentIdxs = new HashSet<int>();
		int prevPromoTagIdx = -1;
		HashSet<int> prevPromoCommentIdxs = new HashSet<int>();
		foreach ((PostMemory m, PostSource source) in all)
		{
			uint seed = Seed(m);
			string poster = source == PostSource.Diary || string.IsNullOrWhiteSpace(m.Npc) ? Haley : m.Npc.Trim();
			string caption = Excerpt(m.Text, CaptionLength);
			string image = (m.Image ?? "").Trim();
			string photographer = (m.Photographer ?? "").Trim();
			if (source == PostSource.Promo)
			{
				int promoTagIdx = (int)((seed >> 6) % PromoHashtags);
				if (promoTagIdx == prevPromoTagIdx)
				{
					promoTagIdx = (promoTagIdx + 1) % PromoHashtags;
				}
				prevPromoTagIdx = promoTagIdx;
				List<PostComment> promoComments = PromoComments(poster, seed, text, activeCommenters, prevPromoCommentIdxs, out HashSet<int> usedPromo);
				prevPromoCommentIdxs = usedPromo;
				posts.Add(new PelicanPost(source, poster, 0, m.Day, m.Season, m.Year, caption, text("promo.tag", promoTagIdx), (int)(20 + seed % 60), promoComments, image, photographer));
				continue;
			}
			if (source == PostSource.Diary)
			{
				int diaryIdx = (int)((seed >> 3) % DiaryIntros);
				if (diaryIdx == prevDiaryIdx)
				{
					diaryIdx = (diaryIdx + 1) % DiaryIntros;
				}
				prevDiaryIdx = diaryIdx;
				caption = text("diary", diaryIdx) + caption;
			}
			string hashtag;
			string customTag = Clean(m.CustomTag);
			if (customTag.Length > 0)
			{
				hashtag = customTag;
			}
			else
			{
				int tagIdx = (int)((seed >> 6) % Hashtags);
				if (tagIdx == prevTagIdx)
				{
					tagIdx = (tagIdx + 1) % Hashtags;
				}
				prevTagIdx = tagIdx;
				hashtag = text("tag", tagIdx);
			}
			IReadOnlyList<PostComment> comments = Comments(poster, seed, text, activeCommenters, prevCommentIdxs, out HashSet<int> usedComments);
			prevCommentIdxs = usedComments;
			int likes = (int)(3 + seed % 140) + Math.Max(0, m.Likes);
			posts.Add(new PelicanPost(source, poster, (int)(seed % 2), m.Day, m.Season, m.Year, caption, hashtag, likes, comments, image, photographer));
		}
		return posts;
	}

	/// <summary>两条评论：评论的人不是发帖人，也不重复。</summary>
	public static IReadOnlyList<PostComment> Comments(string poster, uint seed, Func<string, int, string> text, IReadOnlyList<string>? commenters = null) =>
		Comments(poster, seed, text, ResolveCommenters(commenters), null, out _);

	private static IReadOnlyList<string> ResolveCommenters(IReadOnlyList<string>? commenters)
	{
		if (commenters == null || commenters.Count == 0)
		{
			return Commenters;
		}
		List<string> cleaned = commenters.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
		return cleaned.Count > 0 ? cleaned : Commenters;
	}

	private static IReadOnlyList<PostComment> Comments(string poster, uint seed, Func<string, int, string> text, IReadOnlyList<string> source, HashSet<int>? avoid, out HashSet<int> used)
	{
		List<string> pool = source.Where(n => !Same(n, poster)).ToList();
		List<PostComment> list = new List<PostComment>();
		used = new HashSet<int>();
		int start = (int)((seed >> 9) % CommentLines);
		for (int k = 0; k < CommentsPerPost && pool.Count > 0; k++)
		{
			string who = pool[(int)((seed >> (12 + k * 5)) % (uint)pool.Count)];
			pool.Remove(who);
			int idx = (start + k * 3) % CommentLines;
			for (int step = 0; step < CommentLines && (used.Contains(idx) || (avoid != null && avoid.Contains(idx))); step++)
			{
				idx = (idx + 1) % CommentLines;
			}
			used.Add(idx);
			list.Add(new PostComment(who, text("comment", idx)));
		}
		return list;
	}

	private static List<PostComment> PromoComments(string poster, uint seed, Func<string, int, string> text, IReadOnlyList<string> source, HashSet<int>? avoid, out HashSet<int> used)
	{
		List<string> filtered = source.Where(n => !Same(n, poster)).ToList();
		List<string> people = new List<string>(CommentsPerPost);
		if (filtered.Count > 0)
		{
			int offset = ReferenceEquals(source, Commenters) && filtered.Count >= 6
				? (int)(seed % 5u)
				: (int)(seed % (uint)filtered.Count);
			int take = Math.Min(CommentsPerPost, filtered.Count);
			for (int k = 0; k < take; k++)
			{
				people.Add(filtered[(offset + k) % filtered.Count]);
			}
		}
		List<PostComment> list = new List<PostComment>(people.Count);
		used = new HashSet<int>();
		int start = (int)((seed >> 9) % PromoCommentLines);
		for (int k = 0; k < people.Count; k++)
		{
			int idx = (start + k * 2) % PromoCommentLines;
			for (int step = 0; step < PromoCommentLines && (used.Contains(idx) || (avoid != null && avoid.Contains(idx))); step++)
			{
				idx = (idx + 1) % PromoCommentLines;
			}
			used.Add(idx);
			list.Add(new PostComment(people[k], text("promo.comment", idx)));
		}
		return list;
	}

	public static string Excerpt(string? text, int max)
	{
		string clean = Clean(text);
		if (clean.Length <= max)
		{
			return clean;
		}
		string cut = clean.Substring(0, Math.Max(1, max - 2));
		int space = cut.LastIndexOf(' ');
		if (space > max / 2)
		{
			cut = cut.Substring(0, space);
		}
		return cut.TrimEnd(' ', ',', ';', ':', '.', '-', '，', '；', '：', '。') + "……";
	}

	/// <summary>去掉表情符号，空白合成一个空格。</summary>
	public static string Clean(string? text)
	{
		static bool Decoration(char c) => char.IsSurrogate(c) || c == '\uFE0F' || c == '\u200D' || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.OtherSymbol;
		string kept = new string((text ?? "").Where(c => !Decoration(c)).ToArray());
		return string.Join(' ', kept.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
	}

	public static uint Seed(PostMemory m)
	{
		uint h = 2166136261u;
		foreach (char c in Clean(m.Text) + "|" + m.TotalDay.ToString(CultureInfo.InvariantCulture))
		{
			h ^= c;
			h *= 16777619;
		}
		return h;
	}

	/// <summary>翻页：循环到头尾。</summary>
	public static int Step(int index, int delta, int count) => count > 0 ? ((index + delta) % count + count) % count : 0;

	private static bool Usable(PostMemory? m) => m != null && Clean(m.Text).Length > 0;

	private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
