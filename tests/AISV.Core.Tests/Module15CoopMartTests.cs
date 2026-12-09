using System.Collections.Generic;
using AISV.Core.Store;
using Xunit;

namespace AISV.Core.Tests;

public class Module15CoopMartTests
{
	[Fact]
	public void SlotLockBook_AcquireConflictRenewExpireAndRelease()
	{
		MartSlotLockBook book = new MartSlotLockBook();

		// Invalid inputs rejected.
		Assert.False(book.TryAcquire("", 0, 1L, "Host", 100, 1800, out _));
		Assert.False(book.TryAcquire("shelf-1", -1, 1L, "Host", 100, 1800, out _));

		// Farmer 1 acquires slot 0.
		Assert.True(book.TryAcquire("shelf-1", 0, 1001L, "Alice", 100, 1800, out string owner));
		Assert.Equal("Alice", owner);
		Assert.True(book.CanOperate("shelf-1", 0, 1001L, 500, out _));

		// Farmer 2 conflicts while lease active.
		Assert.False(book.TryAcquire("shelf-1", 0, 2002L, "Bob", 500, 1800, out owner));
		Assert.Equal("Alice", owner);
		Assert.False(book.CanOperate("shelf-1", 0, 2002L, 500, out owner));
		Assert.Equal("Alice", owner);

		// Different slot on same shelf is independent.
		Assert.True(book.TryAcquire("shelf-1", 1, 2002L, "Bob", 500, 1800, out owner));
		Assert.Equal("Bob", owner);

		// Same-farmer renewal extends ExpireTick.
		Assert.True(book.TryAcquire("shelf-1", 0, 1001L, "Alice", 1500, 1800, out owner));
		Assert.Equal("Alice", owner);
		MartSlotLease? renewed = book.GetLease("shelf-1", 0, 2000);
		Assert.NotNull(renewed);
		Assert.Equal(3300, renewed!.ExpireTick);

		// Non-owner release fails; owner release succeeds.
		Assert.False(book.Release("shelf-1", 0, 2002L));
		Assert.True(book.Release("shelf-1", 0, 1001L));
		Assert.Null(book.GetLease("shelf-1", 0, 2000));

		// Farmer 2 can now acquire slot 0.
		Assert.True(book.TryAcquire("shelf-1", 0, 2002L, "Bob", 2001, 500, out owner));
		Assert.Equal("Bob", owner);

		// TTL expiry evicts Bob's lease on slot 0 at tick 2501 (>= 2501).
		Assert.True(book.TryAcquire("shelf-1", 0, 1001L, "Alice", 2501, 1800, out owner));
		Assert.Equal("Alice", owner);

		// SweepExpired removes slot 1 (expired at 2300) and keeps slot 0 (expires at 4301).
		int swept = book.SweepExpired(2501);
		Assert.Equal(1, swept);
		Assert.Null(book.GetLease("shelf-1", 1, 2501));
		Assert.NotNull(book.GetLease("shelf-1", 0, 2501));
	}

	[Fact]
	public void SlotLockBook_ReleaseFarmerDisconnectReleasesAllOwnedSlots()
	{
		MartSlotLockBook book = new MartSlotLockBook();

		Assert.True(book.TryAcquire("shelf-a", 0, 1001L, "Alice", 10, out _));
		Assert.True(book.TryAcquire("shelf-a", 2, 1001L, "Alice", 10, out _));
		Assert.True(book.TryAcquire("shelf-b", 1, 2002L, "Bob", 10, out _));

		int released = book.ReleaseFarmer(1001L);
		Assert.Equal(2, released);
		Assert.Null(book.GetLease("shelf-a", 0, 20));
		Assert.Null(book.GetLease("shelf-a", 2, 20));
		Assert.NotNull(book.GetLease("shelf-b", 1, 20));

		Assert.True(book.TryAcquire("shelf-a", 0, 2002L, "Bob", 20, out string owner));
		Assert.Equal("Bob", owner);
	}

	[Fact]
	public void CashierLease_SingleClaimerDoubleClaimRejectionAndIdempotentSettle()
	{
		MartCashierLease lease = new MartCashierLease();

		// Claim by Farmer 1.
		Assert.True(lease.TryClaim("visit-1", 1001L, "Alice", 100, 1800, out string holder));
		Assert.Equal("Alice", holder);

		// Concurrent claim by Farmer 2 is rejected.
		Assert.False(lease.TryClaim("visit-1", 2002L, "Bob", 120, 1800, out holder));
		Assert.Equal("Alice", holder);

		// Farmer 2 cannot settle while Alice holds the claim.
		Assert.False(lease.TrySettle("visit-1", 2002L, out string reason));
		Assert.Equal("claimed_by_other", reason);

		// Farmer 1 settles atomically once.
		Assert.True(lease.TrySettle("visit-1", 1001L, out reason));
		Assert.Equal("", reason);
		Assert.Contains("visit-1", lease.SettledIds);

		// Duplicate RPC settle packet from Farmer 1 or Farmer 2 NEVER settles twice!
		Assert.False(lease.TrySettle("visit-1", 1001L, out reason));
		Assert.Equal("already_settled", reason);
		Assert.False(lease.TrySettle("visit-1", 2002L, out reason));
		Assert.Equal("already_settled", reason);

		// Re-claiming an already settled visit is rejected.
		Assert.False(lease.TryClaim("visit-1", 2002L, "Bob", 150, 1800, out _));
	}

	[Fact]
	public void CashierLease_ReleaseExpiryAndResetLifecycle()
	{
		MartCashierLease lease = new MartCashierLease();

		Assert.True(lease.TryClaim("visit-2", 1001L, "Alice", 100, 300, out _));
		// Release by wrong farmer fails; release by holder succeeds.
		Assert.False(lease.Release("visit-2", 2002L));
		Assert.True(lease.Release("visit-2", 1001L));

		// Bob claims and then lets TTL expire.
		Assert.True(lease.TryClaim("visit-2", 2002L, "Bob", 150, 300, out _));
		// Stale settle after TTL expiry (even before SweepExpired) is rejected as not_claimed.
		Assert.False(lease.TrySettle("visit-2", 2002L, 450, out string expiredReason));
		Assert.Equal("not_claimed", expiredReason);
		Assert.False(lease.IsSettled("visit-2"));

		// Re-claim and sweep expired.
		Assert.True(lease.TryClaim("visit-2", 2002L, "Bob", 460, 300, out _));
		List<string> expired = new List<string>();
		Assert.Equal(1, lease.SweepExpired(760, expired));
		Assert.Contains("visit-2", expired);

		// Unclaimed or released visit cannot settle.
		Assert.False(lease.TrySettle("visit-unclaimed", 1001L, out string unclaimedReason));
		Assert.Equal("not_claimed", unclaimedReason);

		// Alice claims multiple and disconnects.
		Assert.True(lease.TryClaim("visit-3", 1001L, "Alice", 500, out _));
		Assert.True(lease.TryClaim("visit-4", 1001L, "Alice", 500, out _));
		List<string> disconnected = new List<string>();
		Assert.Equal(2, lease.ReleaseFarmer(1001L, disconnected));
		Assert.Equal(2, disconnected.Count);

		// MarkSettled + Reset clears settled history for next day.
		lease.MarkSettled("visit-5");
		Assert.True(lease.IsSettled("visit-5"));
		Assert.False(lease.TrySettle("visit-5", 2002L, out string alreadyReason));
		Assert.Equal("already_settled", alreadyReason);
		lease.Reset();
		Assert.False(lease.IsSettled("visit-5"));
		Assert.Empty(lease.SettledIds);
		Assert.True(lease.TryClaim("visit-5", 2002L, "Bob", 600, out _));
		Assert.True(lease.TrySettle("visit-5", 2002L, 650, out string okReason));
		Assert.Equal("", okReason);
		Assert.False(lease.TrySettle("visit-5", 2002L, 660, out string dupReason));
		Assert.Equal("already_settled", dupReason);
	}
}
