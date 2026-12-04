using System.Globalization;

namespace VoltageServer.Data;

/// <summary>A report that someone's review is inappropriate, for the server's owner to look at.</summary>
/// <param name="Comment">The review's comment when it was reported (it may have changed since).</param>
public sealed record Report(string Id, string Reporter, string Author, string DrinkId, string Reason, string Comment, double Score, long CreatedAt);

/// <summary>All open reports about one review, as the server window lists them.</summary>
/// <param name="Comment">The comment as it is now, or as it was reported if the review is gone.</param>
public sealed record ReportGroup(string Author, string DrinkId, string DrinkName, string Comment, double Score, bool ReviewExists,
    IReadOnlyList<string> Reasons, IReadOnlyList<string> Reporters, long LastAt);

/// <summary>
/// Account deletion, blocking and reporting (needed for Google Play, and useful anyway).
/// <list type="bullet">
/// <item>Deleting an account removes everything about the person: the account, their ratings and
/// comments, friendships both ways, security questions, sign-ins, blocks and reports.</item>
/// <item>A block hides two people's reviews from each other and ends any friendship between them;
/// neither can add the other as a friend or find them in search while it lasts.</item>
/// <item>Reports wait on the server until its owner removes the review or dismisses the report.</item>
/// </list>
/// </summary>
public sealed partial class Store
{
    private readonly List<(string User, string Blocked)> _blocks = [];
    private readonly List<Report> _reports = [];

    private static readonly string[] ReportCols = ["id", "reporter", "author", "drink_id", "reason", "comment", "score", "created_at"];

    /// <summary>Report reasons the apps offer (anything else is stored as "Other").</summary>
    public static readonly string[] ReportReasons = ["Offensive or hateful", "Harassment or bullying", "Spam or advertising", "Personal information", "Other"];

    private void LoadModeration()
    {
        foreach (var b in _secure.Read("blocks"))
            if (_users.ContainsKey(b["username"]) && _users.ContainsKey(b["blocked"]) && !_blocks.Contains((b["username"], b["blocked"])))
                _blocks.Add((b["username"], b["blocked"]));
        foreach (var r in _secure.Read("reports"))
            _reports.Add(new Report(r["id"], r["reporter"], r["author"], r["drink_id"], r.GetValueOrDefault("reason", "Other"),
                r.GetValueOrDefault("comment", ""),
                double.TryParse(r.GetValueOrDefault("score"), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? s : 0,
                long.TryParse(r.GetValueOrDefault("created_at"), out var t) ? t : 0));
    }

    private void SaveBlocks() => _secure.Write("blocks", ["username", "blocked"],
        _blocks.Select(b => (IReadOnlyList<string>)[b.User, b.Blocked]));

    private void SaveReports() => _secure.Write("reports", ReportCols, _reports.Select(r => (IReadOnlyList<string>)[
        r.Id, r.Reporter, r.Author, r.DrinkId, r.Reason, r.Comment, r.Score.ToString("0.0", CultureInfo.InvariantCulture), r.CreatedAt.ToString()]));

    // ---- deleting an account -----------------------------------------------------------------

    /// <summary>The person deletes their own account; their current password confirms it.</summary>
    public void DeleteOwnAccount(string username, string password)
    {
        var name = Canonical(username);
        UserRec? u;
        lock (_lock) u = _users.GetValueOrDefault(name);
        if (u == null) throw new StoreException("No such user", 404);
        // 403, not 401: the apps treat 401 as "signed out".
        if (!PasswordHasher.Verify(password, u.Salt, u.Hash)) throw new StoreException("Wrong password", 403);
        DeleteUser(name);
    }

    /// <summary>Removes the account and everything about it (also used by the server's owner).</summary>
    public void DeleteUser(string username)
    {
        var name = Canonical(username);
        lock (_lock)
        {
            if (!_users.Remove(name)) throw new StoreException("No such user", 404);
            _ratings.RemoveAll(r => r.Username == name);
            _friends.RemoveAll(f => f.User == name || f.Friend == name);
            _security.Remove(name);
            foreach (var t in _sessions.Where(s => s.Value == name).Select(s => s.Key).ToList()) _sessions.Remove(t);
            _blocks.RemoveAll(b => b.User == name || b.Blocked == name);
            _reports.RemoveAll(r => r.Reporter == name || r.Author == name);
            _recoveryFails.Remove(name);
            _loginFails.Remove("user:" + name);
            SaveUsers(); SaveRatings(); SaveFriends(); SaveSecurity(); SaveSessions(); SaveBlocks(); SaveReports();
        }
        Notify();
    }

    // ---- blocking ----------------------------------------------------------------------------

    /// <summary>The people <paramref name="user"/> has blocked.</summary>
    public List<string> Blocked(string user)
    {
        var u = Canonical(user);
        lock (_lock) return _blocks.Where(b => b.User == u).Select(b => b.Blocked).Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>True when either of the two has blocked the other.</summary>
    public bool IsBlockedEitherWay(string a, string b)
    {
        lock (_lock) return BlockedEitherWay(a, b);
    }

    private bool BlockedEitherWay(string a, string b) =>
        _blocks.Any(x => (x.User.Equals(a, StringComparison.OrdinalIgnoreCase) && x.Blocked.Equals(b, StringComparison.OrdinalIgnoreCase)) ||
                         (x.User.Equals(b, StringComparison.OrdinalIgnoreCase) && x.Blocked.Equals(a, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Everyone <paramref name="viewer"/> shouldn't see (blocked by them, or who blocked them).</summary>
    public HashSet<string> HiddenFrom(string viewer)
    {
        lock (_lock)
            return _blocks.Where(b => b.User.Equals(viewer, StringComparison.OrdinalIgnoreCase)).Select(b => b.Blocked)
                .Concat(_blocks.Where(b => b.Blocked.Equals(viewer, StringComparison.OrdinalIgnoreCase)).Select(b => b.User))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public void Block(string user, string other)
    {
        var o = Canonical(other);
        if (o.Equals(user, StringComparison.OrdinalIgnoreCase)) throw new StoreException("You can't block yourself");
        lock (_lock)
        {
            if (!_users.ContainsKey(o)) throw new StoreException($"No user called \"{o}\"", 404);
            if (!_blocks.Contains((user, o))) _blocks.Add((user, o));
            _friends.RemoveAll(f => (f.User == user && f.Friend == o) || (f.User == o && f.Friend == user));
            SaveBlocks(); SaveFriends();
        }
        Notify();
    }

    public void Unblock(string user, string other)
    {
        var o = Canonical(other);
        lock (_lock) { if (_blocks.Remove((user, o))) SaveBlocks(); }
        Notify();
    }

    // ---- reporting ---------------------------------------------------------------------------

    /// <summary><paramref name="reporter"/> reports <paramref name="author"/>'s review of a drink.</summary>
    public void ReportReview(string reporter, string author, string drinkId, string reason)
    {
        var a = Canonical(author);
        if (a.Equals(reporter, StringComparison.OrdinalIgnoreCase)) throw new StoreException("You can't report your own review");
        var why = ReportReasons.FirstOrDefault(r => r.Equals((reason ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) ?? "Other";
        lock (_lock)
        {
            var review = _ratings.FirstOrDefault(r => r.Username == a && r.DrinkId == drinkId)
                ?? throw new StoreException("That review doesn't exist any more", 404);
            // One open report per person per review is enough.
            if (_reports.Any(r => r.Reporter == reporter && r.Author == a && r.DrinkId == drinkId)) return;
            _reports.Add(new Report(PasswordHasher.NewToken()[..16], reporter, a, drinkId, why, review.Comment, review.Score,
                DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
            SaveReports();
        }
        Notify();
    }

    /// <summary>Open reports, newest first.</summary>
    public List<Report> Reports() { lock (_lock) return _reports.OrderByDescending(r => r.CreatedAt).ToList(); }

    /// <summary>Open reports grouped by review, most recently reported first.</summary>
    public List<ReportGroup> ReportGroups()
    {
        lock (_lock)
            return _reports.GroupBy(r => (r.Author, r.DrinkId)).Select(g =>
            {
                var now = _ratings.FirstOrDefault(r => r.Username == g.Key.Author && r.DrinkId == g.Key.DrinkId);
                var latest = g.MaxBy(r => r.CreatedAt)!;
                return new ReportGroup(g.Key.Author, g.Key.DrinkId,
                    _drinks.FirstOrDefault(d => d.Id == g.Key.DrinkId)?.Name ?? g.Key.DrinkId,
                    now?.Comment ?? latest.Comment, now?.Score ?? latest.Score, now != null,
                    g.Select(r => r.Reason).Distinct().ToList(), g.Select(r => r.Reporter).Distinct().ToList(), latest.CreatedAt);
            }).OrderByDescending(g => g.LastAt).ToList();
    }

    /// <summary>The owner leaves the review as it is; every report about it is closed.</summary>
    public void DismissReports(string author, string drinkId)
    {
        lock (_lock) { if (_reports.RemoveAll(r => r.Author == author && r.DrinkId == drinkId) > 0) SaveReports(); }
        Notify();
    }

    /// <summary>The owner keeps the score but deletes the comment; reports about it are closed.</summary>
    public void RemoveReviewComment(string author, string drinkId)
    {
        lock (_lock)
        {
            var i = _ratings.FindIndex(r => r.Username == author && r.DrinkId == drinkId);
            if (i >= 0) { _ratings[i] = _ratings[i] with { Comment = "" }; SaveRatings(); }
            _reports.RemoveAll(r => r.Author == author && r.DrinkId == drinkId);
            SaveReports();
        }
        Notify();
    }

    /// <summary>The owner deletes the whole rating; reports about it are closed.</summary>
    public void RemoveReview(string author, string drinkId)
    {
        lock (_lock)
        {
            if (_ratings.RemoveAll(r => r.Username == author && r.DrinkId == drinkId) > 0) SaveRatings();
            _reports.RemoveAll(r => r.Author == author && r.DrinkId == drinkId);
            SaveReports();
        }
        Notify();
    }
}
