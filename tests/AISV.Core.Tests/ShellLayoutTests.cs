using System;
using System.Collections.Generic;
using System.Linq;
using AISV.Core.Apps;
using Xunit;

namespace AISV.Core.Tests;

public class ShellLayoutTests
{
	private static readonly string[] AllAppsPageIds =
	{
		"messenger", "where", "mood", "pelican", "gossip", "web", "family", "reviews", "year",
		"agenda", "horoscope", "sky", "mart", "help", "chores", "ads", "whosaid", "junimo",
		"perfection", "todo", "focus", "birthdays", "aquarium", "cookbook", "museum", "author", "thanks"
	};

	[Fact]
	public void All27AppsAreCoveredWithoutDuplicatesOrOmissions()
	{
		Assert.Equal(27, AllAppsPageIds.Length);
		Assert.Empty(ShellLayout.ValidateAppCoverage(AllAppsPageIds));

		HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (ShellEntrySpec spec in ShellLayout.AllEntries)
		{
			Assert.True(seen.Add(spec.Id), $"Duplicate shell entry ID: {spec.Id}");
		}

		Assert.Equal(8, ShellLayout.PrimaryEntries.Count);
		Assert.Equal(24, ShellLayout.TownLifeEntries.Count);
		Assert.Equal(15, ShellLayout.UtilityBoxEntries.Count);
		Assert.Equal(47, ShellLayout.AllEntries.Count);

		foreach (string appId in AllAppsPageIds)
		{
			Assert.Contains(appId, seen, StringComparer.OrdinalIgnoreCase);
			ShellFolder folder = AppShelf.FolderOf(appId);
			Assert.Contains(ShellLayout.EntriesForFolder(folder), e => string.Equals(e.Id, appId, StringComparison.OrdinalIgnoreCase));
		}
	}

	[Fact]
	public void FamilyJournalIsRegisteredInTownLife()
	{
		ShellEntrySpec? spec = ShellLayout.EntryOf("family_journal");
		Assert.NotNull(spec);
		Assert.Equal(ShellFolder.TownLife, spec!.Folder);
		Assert.Equal(ShellEntryKind.App, spec.Kind);
		Assert.Equal("family_journal", spec.RouteArg);
		Assert.Equal(ShellFolder.TownLife, AppShelf.FolderOf("family_journal"));
	}

	[Fact]
	public void AuctionIsRegisteredInTownLife()
	{
		ShellEntrySpec? spec = ShellLayout.EntryOf("auction");
		Assert.NotNull(spec);
		Assert.Equal(ShellFolder.TownLife, spec!.Folder);
		Assert.Equal(ShellEntryKind.App, spec.Kind);
		Assert.Equal("auction", spec.RouteArg);
		Assert.Equal(ShellFolder.TownLife, AppShelf.FolderOf("auction"));
	}

	[Fact]
	public void ElectionIsRegisteredInTownLife()
	{
		ShellEntrySpec? spec = ShellLayout.EntryOf("election");
		Assert.NotNull(spec);
		Assert.Equal(ShellFolder.TownLife, spec!.Folder);
		Assert.Equal(ShellEntryKind.App, spec.Kind);
		Assert.Equal("election", spec.RouteArg);
		Assert.Equal(ShellFolder.TownLife, AppShelf.FolderOf("election"));
	}

	[Fact]
	public void CourtIsRegisteredInTownLife()
	{
		ShellEntrySpec? spec = ShellLayout.EntryOf("court");
		Assert.NotNull(spec);
		Assert.Equal(ShellFolder.TownLife, spec!.Folder);
		Assert.Equal(ShellEntryKind.App, spec.Kind);
		Assert.Equal("court", spec.RouteArg);
		Assert.Equal(ShellFolder.TownLife, AppShelf.FolderOf("court"));
	}

	[Fact]
	public void OutfitGuessIsRegisteredInTownLife()
	{
		ShellEntrySpec? spec = ShellLayout.EntryOf("outfitguess");
		Assert.NotNull(spec);
		Assert.Equal(ShellFolder.TownLife, spec!.Folder);
		Assert.Equal(ShellEntryKind.App, spec.Kind);
		Assert.Equal("outfitguess", spec.RouteArg);
		Assert.Equal(ShellFolder.TownLife, AppShelf.FolderOf("outfitguess"));
		Assert.Contains(ShellLayout.TownLifeEntries, e => string.Equals(e.Id, "outfitguess", StringComparison.Ordinal));
	}

	[Fact]
	public void PrimaryEntriesAndUnknownFallbackMapDeterministically()
	{
		Assert.Equal(new[] { "messenger", "residents", "today", "mart", "news", "contacts", "studio", "aistatus" },
			ShellLayout.PrimaryEntries.Select(e => e.Id).ToArray());

		Assert.Equal(ShellEntryKind.SocialTab, ShellLayout.EntryOf("messenger")?.Kind);
		Assert.Equal(ShellEntryKind.SocialTab, ShellLayout.EntryOf("residents")?.Kind);
		Assert.Equal(ShellEntryKind.ShellTab, ShellLayout.EntryOf("today")?.Kind);
		Assert.Equal(ShellEntryKind.App, ShellLayout.EntryOf("mart")?.Kind);
		Assert.Equal(ShellEntryKind.WorldTab, ShellLayout.EntryOf("news")?.Kind);
		Assert.Equal(ShellEntryKind.SocialTab, ShellLayout.EntryOf("contacts")?.Kind);
		Assert.Equal(ShellEntryKind.App, ShellLayout.EntryOf("studio")?.Kind);
		Assert.Equal(ShellEntryKind.Action, ShellLayout.EntryOf("aistatus")?.Kind);

		Assert.Equal(ShellFolder.Primary, AppShelf.FolderOf("MESSENGER"));
		Assert.Equal(ShellFolder.Primary, AppShelf.FolderOf("CONTACTS"));
		Assert.Equal(ShellFolder.Primary, AppShelf.FolderOf("STUDIO"));
		Assert.Equal(ShellFolder.TownLife, AppShelf.FolderOf("pelican"));
		Assert.Equal(ShellFolder.UtilityBox, AppShelf.FolderOf("todo"));
		Assert.Equal(ShellFolder.UtilityBox, AppShelf.FolderOf("some.mod.custom.app"));
		Assert.Equal(ShellFolder.UtilityBox, ShellLayout.FolderOf(null));
		Assert.Equal(ShellFolder.UtilityBox, ShellLayout.FolderOf("  "));
		Assert.Single(ShellLayout.ValidateAppCoverage(new[] { "mart", "custom.mod.app" }));
	}

	[Fact]
	public void DndModeParsesKnownAndFallbackValues()
	{
		Assert.Equal(NoticeDndMode.All, ShellLayout.ParseDndMode("all"));
		Assert.Equal(NoticeDndMode.StrongOnly, ShellLayout.ParseDndMode("strong_only"));
		Assert.Equal(NoticeDndMode.StrongOnly, ShellLayout.ParseDndMode(" StrongOnly "));
		Assert.Equal(NoticeDndMode.Off, ShellLayout.ParseDndMode("off"));
		Assert.Equal(NoticeDndMode.All, ShellLayout.ParseDndMode(null));
		Assert.Equal(NoticeDndMode.All, ShellLayout.ParseDndMode("unknown"));
	}

	[Fact]
	public void NoticeFeedHoldsStrong4Point2AndSilent2Point0Seconds()
	{
		NoticeFeed feed = new NoticeFeed();
		NoticeItem? strong = feed.Enqueue(NoticeTier.Strong, "强提醒", "内容", "messenger", NoticeDndMode.All);
		NoticeItem? silent = feed.Enqueue(NoticeTier.Silent, "轻提醒", "内容", "news", NoticeDndMode.All);

		Assert.NotNull(strong);
		Assert.NotNull(silent);
		Assert.Equal(4.2f, strong!.HoldSeconds);
		Assert.Equal(2.0f, silent!.HoldSeconds);
		Assert.Equal(2, feed.ActiveSnapshot.Count);

		feed.Tick(0.5f);
		Assert.Equal(1f, strong.SlideProgress);
		Assert.Equal(1f, strong.Alpha);
		Assert.Equal(2, feed.ActiveSnapshot.Count);

		feed.Tick(1.5f); // total = 2.0f -> silent expires, strong remains
		Assert.False(silent.IsActive);
		Assert.True(strong.IsActive);
		Assert.Single(feed.ActiveSnapshot);
		Assert.Equal(strong.Id, feed.ActiveSnapshot[0].Id);

		feed.Tick(2.19f); // total = 4.19f -> strong fading out, still active
		Assert.True(strong.IsActive);
		Assert.InRange(strong.Alpha, 0.01f, 0.1f);
		Assert.Single(feed.ActiveSnapshot);

		feed.Tick(0.02f); // total >= 4.2f -> strong expires
		Assert.False(strong.IsActive);
		Assert.Empty(feed.ActiveSnapshot);
	}

	[Fact]
	public void NoticeFeedFiltersByDndAndDeduplicatesWithinOneSecond()
	{
		NoticeFeed feed = new NoticeFeed();

		Assert.Null(feed.Enqueue(NoticeTier.Strong, "关闭", "不会进", "today", NoticeDndMode.Off));
		Assert.Null(feed.Enqueue(NoticeTier.Silent, "仅强提醒时丢弃", "不会进", "news", NoticeDndMode.StrongOnly));
		Assert.Empty(feed.ActiveSnapshot);
		Assert.Equal(0, feed.UnreadStrongCount);

		NoticeItem? first = feed.Enqueue(NoticeTier.Strong, "重复标题", "内容", "messenger", NoticeDndMode.StrongOnly);
		Assert.NotNull(first);
		Assert.Equal(1, feed.UnreadStrongCount);

		Assert.Null(feed.Enqueue(NoticeTier.Strong, "重复标题", "内容", "messenger", NoticeDndMode.All));
		Assert.Single(feed.ActiveSnapshot);
		Assert.Equal(1, feed.UnreadStrongCount);

		feed.Tick(1.05f);
		NoticeItem? second = feed.Enqueue(NoticeTier.Strong, "重复标题", "内容", "messenger", NoticeDndMode.All);
		Assert.NotNull(second);
		Assert.Equal(2, feed.ActiveSnapshot.Count);
		Assert.Equal(2, feed.UnreadStrongCount);
	}

	[Fact]
	public void NoticeFeedCapsAt16AndTracksUnreadStrongCountAccurately()
	{
		NoticeFeed feed = new NoticeFeed();
		List<int> ids = new List<int>();

		for (int i = 0; i < 20; i++)
		{
			NoticeItem? item = feed.Enqueue(NoticeTier.Strong, $"强提醒 {i}", $"正文 {i}", "messenger", NoticeDndMode.All);
			Assert.NotNull(item);
			ids.Add(item!.Id);
		}
		NoticeItem? silent = feed.Enqueue(NoticeTier.Silent, "轻提醒", "不计入未读", "news", NoticeDndMode.All);
		Assert.NotNull(silent);

		Assert.Equal(NoticeFeed.MaxCapacity, feed.ActiveSnapshot.Count);
		// Oldest active strong items were recycled as capacity capped at 16, and 1 silent slot took the 16th slot -> 15 unread strong
		Assert.Equal(15, feed.UnreadStrongCount);

		// MarkRead on recycled/missing id is a safe no-op
		feed.MarkRead(ids[0]);
		Assert.Equal(15, feed.UnreadStrongCount);

		// MarkRead on silent item does not change UnreadStrongCount
		feed.MarkRead(silent!.Id);
		Assert.Equal(15, feed.UnreadStrongCount);

		// MarkRead on remaining strong item decrements once and is idempotent
		int activeStrongId = ids[19];
		feed.MarkRead(activeStrongId);
		feed.MarkRead(activeStrongId);
		Assert.Equal(14, feed.UnreadStrongCount);

		feed.Clear();
		Assert.Empty(feed.ActiveSnapshot);
		Assert.Equal(0, feed.UnreadStrongCount);
	}

	[Fact]
	public void StudioAndContactsAreRegisteredInPrimary()
	{
		ShellEntrySpec? studio = ShellLayout.EntryOf("studio");
		Assert.NotNull(studio);
		Assert.Equal(ShellFolder.Primary, studio!.Folder);
		Assert.Equal(ShellEntryKind.App, studio.Kind);
		Assert.Equal("studio", studio.RouteArg);
		Assert.Equal(ShellFolder.Primary, ShellLayout.FolderOf("STUDIO"));
		Assert.Equal(ShellFolder.Primary, AppShelf.FolderOf("studio"));
		Assert.Contains(ShellLayout.PrimaryEntries, e => string.Equals(e.Id, "studio", StringComparison.Ordinal));
		Assert.DoesNotContain(ShellLayout.UtilityBoxEntries, e => string.Equals(e.Id, "studio", StringComparison.Ordinal));

		ShellEntrySpec? contacts = ShellLayout.EntryOf("contacts");
		Assert.NotNull(contacts);
		Assert.Equal(ShellFolder.Primary, contacts!.Folder);
		Assert.Equal(ShellEntryKind.SocialTab, contacts.Kind);
		Assert.Equal("Contacts", contacts.RouteArg);
		Assert.Equal(ShellFolder.Primary, ShellLayout.FolderOf("CONTACTS"));
		Assert.Equal(ShellFolder.Primary, AppShelf.FolderOf("contacts"));
		Assert.Contains(ShellLayout.PrimaryEntries, e => string.Equals(e.Id, "contacts", StringComparison.Ordinal));
		Assert.DoesNotContain(ShellLayout.TownLifeEntries, e => string.Equals(e.Id, "contacts", StringComparison.Ordinal));
	}

	[Fact]
	public void NoticeFeedIgnoresNonPositiveNaNAndInfinityDeltas()
	{
		NoticeFeed feed = new NoticeFeed();
		NoticeItem? item = feed.Enqueue(NoticeTier.Strong, "标题", "正文", "messenger", NoticeDndMode.All);
		Assert.NotNull(item);

		feed.Tick(float.NaN);
		feed.Tick(float.PositiveInfinity);
		feed.Tick(float.NegativeInfinity);
		feed.Tick(0f);
		feed.Tick(-1.5f);

		Assert.True(item!.IsActive);
		Assert.Equal(0f, item.ElapsedSeconds);
		Assert.Equal(0f, item.Alpha);
		Assert.Equal(0f, item.SlideProgress);
		Assert.Single(feed.ActiveSnapshot);
		Assert.Equal(1, feed.UnreadStrongCount);

		feed.MarkRead(0);
		feed.MarkRead(-5);
		Assert.Equal(1, feed.UnreadStrongCount);

		feed.Tick(0.18f);
		Assert.Equal(0.18f, item.ElapsedSeconds, precision: 4);
		Assert.Equal(1f, item.SlideProgress);
		Assert.Equal(1f, item.Alpha);
	}
}
