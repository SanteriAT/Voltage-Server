using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace VoltageServer.Data;

public sealed class Drink
{
    public required string Id { get; init; }
    public string Name { get; set; } = "";
    public string Brand { get; set; } = "";
    public string Flavor { get; set; } = "";
    public int CaffeineMg { get; set; }
    public int VolumeMl { get; set; }
    public bool SugarFree { get; set; }
    public bool CaffeineFree { get; set; }
    /// <summary>"#RRGGBB" accent colour.</summary>
    public string Color { get; set; } = "#888888";
    /// <summary>Relative path, e.g. "drink_images/&lt;id&gt;.jpg", or null.</summary>
    public string? Image { get; set; }

    public Drink Copy() => (Drink)MemberwiseClone();
}

public sealed record Rating(string Username, string DrinkId, double Score, string Comment, long UpdatedAt);

public sealed record UserInfo(string Username, long CreatedAt, int RatingCount, int FriendCount, bool HasSecurityQuestions, bool MustChangePassword);

/// <summary>What the app must do right after signing in.</summary>
public sealed record AccountStatus(bool SetupRequired, bool MustChangePassword);

internal sealed class UserRec
{
    public required string Salt { get; set; }
    public required string Hash { get; set; }
    public long CreatedAt { get; init; }
    /// <summary>The password is temporary (seed account or set by the admin); choose a new one at sign-in.</summary>
    public bool MustChangePassword { get; set; }
}

internal sealed record SecurityAnswer(string Question, string Salt, string Hash);

public sealed class StoreException(string message, int status = 400) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>
/// All server data, kept in memory and written back to CSV files in <see cref="DataDir"/> on
/// every change. The files use the same columns as the Android app's seed data.
/// </summary>
public sealed partial class Store
{
    private readonly Lock _lock = new();
    private readonly List<Drink> _drinks = [];
    private readonly List<Rating> _ratings = [];
    private readonly Dictionary<string, UserRec> _users = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string User, string Friend)> _friends = [];
    private readonly Dictionary<string, string> _sessions = []; // token -> username
    private readonly Dictionary<string, List<SecurityAnswer>> _security = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (int Fails, DateTime LockedUntil)> _recoveryFails = new(StringComparer.OrdinalIgnoreCase);

    public const int SecurityQuestionCount = 4;
    public const int MinPasswordLength = 6;
    private const int MaxRecoveryFails = 5;
    private static readonly TimeSpan RecoveryLockout = TimeSpan.FromMinutes(15);

    public string DataDir { get; }
    public string ImageDir => Path.Combine(DataDir, "drink_images");

    /// <summary>Raised after any change (from any thread).</summary>
    public event Action? Changed;

    // Usernames keep the capitals people choose ("Alex"), but are unique and matched
    // ignoring case: "alex" signs in to the same account, and can't be registered again.
    [GeneratedRegex("^[A-Za-z0-9_]{3,20}$")]
    private static partial Regex UsernameRegex();

    /// <summary>The stored spelling of <paramref name="name"/> (any case), or the trimmed input if no such user.</summary>
    public string Canonical(string name)
    {
        var n = (name ?? "").Trim();
        lock (_lock) return _users.Keys.FirstOrDefault(k => k.Equals(n, StringComparison.OrdinalIgnoreCase)) ?? n;
    }

    private static readonly string[] DrinkCols = ["id", "name", "brand", "flavor", "caffeine_mg", "volume_ml", "sugar_free", "caffeine_free", "color", "image"];

    private readonly SecureData _secure;

    /// <summary>Tables that contain people (stored encrypted, see <see cref="SecureData"/>).</summary>
    private static readonly string[] PeopleTables = ["users", "ratings", "friends", "security", "sessions", "blocks", "reports"];

    public Store(string dataDir, string seedDir, SecureData secure)
    {
        DataDir = dataDir;
        _secure = secure;
        Directory.CreateDirectory(ImageDir);
        var fresh = !File.Exists(P("drinks.csv"));
        if (fresh) ImportSeed(seedDir);
        var legacy = PeopleTables.Where(_secure.HasLegacy).ToList();
        Load();
        // Released servers ship the drink list without photos: drinks start with no photo until one is added.
        if (fresh)
        {
            var noFile = _drinks.Where(d => d.Image != null && !File.Exists(Path.Combine(DataDir, d.Image.Replace('/', Path.DirectorySeparatorChar)))).ToList();
            foreach (var d in noFile) d.Image = null;
            if (noFile.Count > 0) lock (_lock) SaveDrinks();
        }
        // Files from versions before 1.8.0 were plain text: save them encrypted (which deletes the old ones).
        if (legacy.Count > 0) lock (_lock) { SaveUsers(); SaveRatings(); SaveFriends(); SaveSecurity(); SaveSessions(); }
    }

    private string P(string file) => Path.Combine(DataDir, file);

    // ---- persistence -------------------------------------------------------------------------

    private void ImportSeed(string seedDir)
    {
        foreach (var f in new[] { "drinks.csv", "ratings.csv", "friends.csv" })
        {
            var src = Path.Combine(seedDir, f);
            if (File.Exists(src)) File.Copy(src, P(f), overwrite: true);
        }
        // A seed users.csv (developer builds only) holds plain-text test passwords; store only hashes.
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var users = Csv.ReadFile(Path.Combine(seedDir, "users.csv")).Select(u =>
        {
            var salt = PasswordHasher.NewSalt();
            // Test passwords are temporary: each person picks their own at first sign-in.
            return (IReadOnlyList<string>)[u["username"].Trim(), salt, PasswordHasher.Hash(u["password"], salt), now.ToString(), "true"];
        }).ToList();
        if (users.Count > 0) _secure.Write("users", UserCols, users);
        var seedImages = Path.Combine(seedDir, "drink_images");
        if (Directory.Exists(seedImages))
            foreach (var img in Directory.GetFiles(seedImages, "*.jpg"))
                File.Copy(img, Path.Combine(ImageDir, Path.GetFileName(img)), overwrite: true);
    }

    private void Load()
    {
        foreach (var d in Csv.ReadFile(P("drinks.csv")))
        {
            _drinks.Add(new Drink
            {
                Id = d["id"],
                Name = d.GetValueOrDefault("name", ""),
                Brand = d.GetValueOrDefault("brand", ""),
                Flavor = d.GetValueOrDefault("flavor", ""),
                CaffeineMg = int.TryParse(d.GetValueOrDefault("caffeine_mg"), out var c) ? c : 0,
                VolumeMl = int.TryParse(d.GetValueOrDefault("volume_ml"), out var v) ? v : 0,
                SugarFree = d.GetValueOrDefault("sugar_free", "").Equals("true", StringComparison.OrdinalIgnoreCase),
                CaffeineFree = d.GetValueOrDefault("caffeine_free", "").Equals("true", StringComparison.OrdinalIgnoreCase),
                Color = NormalizeColor(d.GetValueOrDefault("color")),
                Image = string.IsNullOrWhiteSpace(d.GetValueOrDefault("image")) ? null : d["image"],
            });
        }
        foreach (var r in _secure.Read("ratings"))
        {
            if (!double.TryParse(r.GetValueOrDefault("score", "").Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var s)) continue;
            if (s is < 0 or > 5) continue;
            _ratings.Add(new Rating(r["username"], r["drink_id"], Normalize(s), r.GetValueOrDefault("comment", ""),
                long.TryParse(r.GetValueOrDefault("updated_at"), out var t) ? t : 0));
        }
        foreach (var u in _secure.Read("users"))
            _users[u["username"]] = new UserRec
            {
                Salt = u["salt"],
                Hash = u["password_hash"],
                CreatedAt = long.TryParse(u.GetValueOrDefault("created_at"), out var t) ? t : 0,
                // Files from before this column existed hold only the seed's temporary test passwords.
                MustChangePassword = !u.TryGetValue("must_change_password", out var m) || m.Equals("true", StringComparison.OrdinalIgnoreCase),
            };
        foreach (var s in _secure.Read("security"))
        {
            if (!_users.ContainsKey(s["username"])) continue;
            if (!_security.TryGetValue(s["username"], out var list)) _security[s["username"]] = list = [];
            list.Add(new SecurityAnswer(s["question"], s["salt"], s["answer_hash"]));
        }
        foreach (var f in _secure.Read("friends"))
            if (!_friends.Contains((f["username"], f["friend"]))) _friends.Add((f["username"], f["friend"]));
        foreach (var s in _secure.Read("sessions"))
            if (_users.ContainsKey(s["username"])) _sessions[s["token"]] = s["username"];
        LoadModeration();
    }

    private void SaveDrinks() => Csv.WriteFile(P("drinks.csv"), DrinkCols, _drinks.Select(d => (IReadOnlyList<string>)[
        d.Id, d.Name, d.Brand, d.Flavor, d.CaffeineMg.ToString(), d.VolumeMl.ToString(),
        d.SugarFree ? "true" : "false", d.CaffeineFree ? "true" : "false", d.Color, d.Image ?? ""]));

    private void SaveRatings() => _secure.Write("ratings", ["username", "drink_id", "score", "comment", "updated_at"],
        _ratings.Select(r => (IReadOnlyList<string>)[r.Username, r.DrinkId, r.Score.ToString("0.0", CultureInfo.InvariantCulture), r.Comment, r.UpdatedAt.ToString()]));

    private static readonly string[] UserCols = ["username", "salt", "password_hash", "created_at", "must_change_password"];

    private void SaveUsers() => _secure.Write("users", UserCols,
        _users.Select(u => (IReadOnlyList<string>)[u.Key, u.Value.Salt, u.Value.Hash, u.Value.CreatedAt.ToString(), u.Value.MustChangePassword ? "true" : "false"]));

    /// <summary>Answers are stored only as salted hashes, like passwords.</summary>
    private void SaveSecurity() => _secure.Write("security", ["username", "question", "salt", "answer_hash"],
        _security.SelectMany(kv => kv.Value.Select(a => (IReadOnlyList<string>)[kv.Key, a.Question, a.Salt, a.Hash])));

    private void SaveFriends() => _secure.Write("friends", ["username", "friend"],
        _friends.Select(f => (IReadOnlyList<string>)[f.User, f.Friend]));

    private void SaveSessions() => _secure.Write("sessions", ["token", "username"],
        _sessions.Select(s => (IReadOnlyList<string>)[s.Key, s.Value]));

    private void Notify() => Changed?.Invoke();

    public static double Normalize(double score) => Math.Round(Math.Clamp(score, 0, 5) * 10, MidpointRounding.AwayFromZero) / 10.0;

    public static string NormalizeColor(string? c)
    {
        var hex = (c ?? "").Trim().TrimStart('#');
        return hex.Length == 6 && int.TryParse(hex, NumberStyles.HexNumber, null, out _) ? "#" + hex.ToUpperInvariant() : "#888888";
    }

    // ---- drinks ------------------------------------------------------------------------------

    public List<Drink> Drinks() { lock (_lock) return _drinks.Select(d => d.Copy()).ToList(); }

    public Drink? GetDrink(string id) { lock (_lock) return _drinks.FirstOrDefault(d => d.Id == id)?.Copy(); }

    public List<string> Brands() { lock (_lock) return _drinks.Select(d => d.Brand).Where(b => b.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Order().ToList(); }

    /// <summary>Makes a unique id from a drink name, e.g. "Red Bull Peach &amp; Co" -> "red-bull-peach-and-co".</summary>
    public string NewDrinkId(string name)
    {
        var s = name.ToLowerInvariant().Replace("&", " and ").Replace("+", " plus ");
        s = new string(s.Normalize(NormalizationForm.FormD).Where(ch => CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark).ToArray());
        s = Regex.Replace(s, "[^a-z0-9]+", "-").Trim('-');
        if (s.Length == 0) s = "drink";
        lock (_lock)
        {
            var id = s;
            for (var n = 2; _drinks.Any(d => d.Id == id); n++) id = $"{s}-{n}";
            return id;
        }
    }

    public void SaveDrink(Drink drink, byte[]? jpeg)
    {
        if (string.IsNullOrWhiteSpace(drink.Name)) throw new StoreException("Give the drink a name");
        lock (_lock)
        {
            if (jpeg != null)
            {
                var file = $"{drink.Id}.jpg";
                File.WriteAllBytes(Path.Combine(ImageDir, file), jpeg);
                drink.Image = $"drink_images/{file}";
            }
            var i = _drinks.FindIndex(d => d.Id == drink.Id);
            if (i >= 0) _drinks[i] = drink.Copy(); else _drinks.Add(drink.Copy());
            SaveDrinks();
        }
        Notify();
    }

    /// <summary>Deletes the drink, its ratings and its photo.</summary>
    public void DeleteDrink(string id)
    {
        lock (_lock)
        {
            var d = _drinks.FirstOrDefault(x => x.Id == id);
            if (d == null) return;
            _drinks.Remove(d);
            _ratings.RemoveAll(r => r.DrinkId == id);
            if (d.Image != null)
            {
                var path = Path.Combine(DataDir, d.Image.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(path)) File.Delete(path);
            }
            SaveDrinks(); SaveRatings();
        }
        Notify();
    }

    /// <summary>The image path the app should request; the version query makes phones refetch replaced photos.</summary>
    public string? ImageUrlPath(Drink d)
    {
        if (d.Image == null) return null;
        var full = Path.Combine(DataDir, d.Image.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(full)) return null;
        return $"{d.Image}?v={File.GetLastWriteTimeUtc(full).Ticks / TimeSpan.TicksPerSecond}";
    }

    // ---- ratings -----------------------------------------------------------------------------

    public List<Rating> Ratings() { lock (_lock) return [.. _ratings]; }

    public List<Rating> RatingsFor(string user)
    {
        var u = Canonical(user);
        lock (_lock) return _ratings.Where(r => r.Username == u).ToList();
    }

    public Rating SubmitRating(string user, string drinkId, double score, string comment)
    {
        if (score is < 0 or > 5 || double.IsNaN(score)) throw new StoreException("Score must be between 0 and 5");
        if (comment.Length > 280) comment = comment[..280];
        Rating r;
        lock (_lock)
        {
            if (_drinks.All(d => d.Id != drinkId)) throw new StoreException("No such drink", 404);
            _ratings.RemoveAll(x => x.Username == user && x.DrinkId == drinkId);
            r = new Rating(user, drinkId, Normalize(score), comment.Trim(), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            _ratings.Add(r);
            SaveRatings();
        }
        Notify();
        return r;
    }

    public void DeleteRating(string user, string drinkId)
    {
        lock (_lock)
        {
            if (_ratings.RemoveAll(x => x.Username == user && x.DrinkId == drinkId) > 0) SaveRatings();
        }
        Notify();
    }

    // ---- users & sessions --------------------------------------------------------------------

    private static void CheckNewPassword(string password)
    {
        if (password.Length < MinPasswordLength) throw new StoreException($"Password must be at least {MinPasswordLength} characters");
    }

    public string Register(string username, string password)
    {
        var name = username.Trim();
        if (!UsernameRegex().IsMatch(name)) throw new StoreException("Username must be 3–20 letters, numbers or _");
        CheckNewPassword(password);
        string token;
        lock (_lock)
        {
            if (_users.ContainsKey(name)) throw new StoreException("That username is taken", 409);
            var salt = PasswordHasher.NewSalt();
            _users[name] = new UserRec { Salt = salt, Hash = PasswordHasher.Hash(password, salt), CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
            token = PasswordHasher.NewToken();
            _sessions[token] = name;
            SaveUsers(); SaveSessions();
        }
        Notify();
        return token;
    }

    // Wrong-password limits: per account (stops guessing one person's password) and per phone
    // (stops one phone trying many accounts). Kept in memory; a restart clears them.
    private readonly Dictionary<string, (int Fails, DateTime WindowStart, DateTime LockedUntil)> _loginFails = new(StringComparer.OrdinalIgnoreCase);
    private const int MaxAccountFails = 5, MaxDeviceFails = 20;
    private static readonly TimeSpan LoginWindow = TimeSpan.FromMinutes(15);

    private void CheckLoginLock(string key)
    {
        if (_loginFails.TryGetValue(key, out var f) && f.LockedUntil > DateTime.UtcNow)
            throw new StoreException($"Too many wrong passwords. Try again in {Math.Ceiling((f.LockedUntil - DateTime.UtcNow).TotalMinutes)} minutes, or use Forgot password.", 429);
    }

    private void CountLoginFail(string key, int max)
    {
        var now = DateTime.UtcNow;
        var f = _loginFails.GetValueOrDefault(key);
        if (now - f.WindowStart > LoginWindow) f = (0, now, DateTime.MinValue);
        f.Fails++;
        if (f.Fails >= max) f = (0, now, now + LoginWindow);
        _loginFails[key] = f;
    }

    /// <summary>
    /// Admin: creates an account with a temporary password (at least 4 characters). The person
    /// chooses their own password and four security questions at their first sign-in.
    /// </summary>
    public string AddUser(string username, string temporaryPassword)
    {
        var name = username.Trim();
        if (!UsernameRegex().IsMatch(name)) throw new StoreException("Username must be 3–20 letters, numbers or _");
        if (temporaryPassword.Length < 4) throw new StoreException("A temporary password needs at least 4 characters");
        lock (_lock)
        {
            if (_users.ContainsKey(name)) throw new StoreException($"The username “{Canonical(name)}” is already taken", 409);
            var salt = PasswordHasher.NewSalt();
            _users[name] = new UserRec
            {
                Salt = salt,
                Hash = PasswordHasher.Hash(temporaryPassword, salt),
                CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                MustChangePassword = true,
            };
            SaveUsers();
        }
        Notify();
        return name;
    }

    public (string Username, string Token) Login(string username, string password, string deviceKey = "")
    {
        var name = Canonical(username);
        UserRec? u;
        lock (_lock)
        {
            CheckLoginLock("user:" + name);
            CheckLoginLock("device:" + deviceKey);
            _users.TryGetValue(name, out u);
        }
        if (u == null || !PasswordHasher.Verify(password, u.Salt, u.Hash))
        {
            lock (_lock)
            {
                if (u != null) CountLoginFail("user:" + name, MaxAccountFails);
                CountLoginFail("device:" + deviceKey, MaxDeviceFails);
            }
            throw new StoreException("Wrong username or password", 401);
        }
        var token = PasswordHasher.NewToken();
        lock (_lock) { _loginFails.Remove("user:" + name); _sessions[token] = name; SaveSessions(); }
        return (name, token);
    }

    /// <summary>Setup is required until the user has security questions and a password of their own.</summary>
    public AccountStatus Status(string username)
    {
        lock (_lock)
        {
            var u = _users.GetValueOrDefault(username) ?? throw new StoreException("No such user", 404);
            var hasQuestions = _security.TryGetValue(username, out var q) && q.Count == SecurityQuestionCount;
            return new AccountStatus(!hasQuestions || u.MustChangePassword, u.MustChangePassword);
        }
    }

    private static string NormalizeAnswer(string a) => Regex.Replace(a.Trim().ToLowerInvariant(), @"\s+", " ");

    /// <summary>First sign-in: saves four security questions and, for temporary passwords, the new password.</summary>
    public void CompleteSetup(string username, string? newPassword, IReadOnlyList<(string Question, string Answer)> questions)
    {
        if (questions.Count != SecurityQuestionCount) throw new StoreException($"Choose {SecurityQuestionCount} security questions");
        if (questions.Any(q => string.IsNullOrWhiteSpace(q.Question) || q.Question.Length > 200))
            throw new StoreException("Choose a question for each answer");
        if (questions.Select(q => q.Question.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != SecurityQuestionCount)
            throw new StoreException("Pick four different questions");
        if (questions.Any(q => NormalizeAnswer(q.Answer).Length < 2)) throw new StoreException("Answer every question (at least 2 characters)");

        UserRec u;
        lock (_lock) u = _users.GetValueOrDefault(username) ?? throw new StoreException("No such user", 404);
        string? salt = null, hash = null;
        if (u.MustChangePassword)
        {
            if (string.IsNullOrEmpty(newPassword)) throw new StoreException("Choose a new password");
            CheckNewPassword(newPassword);
            if (PasswordHasher.Verify(newPassword, u.Salt, u.Hash)) throw new StoreException("Choose a new password, not the temporary one");
            salt = PasswordHasher.NewSalt();
            hash = PasswordHasher.Hash(newPassword, salt);
        }
        var answers = questions.Select(q =>
        {
            var s = PasswordHasher.NewSalt();
            return new SecurityAnswer(q.Question.Trim(), s, PasswordHasher.Hash(NormalizeAnswer(q.Answer), s));
        }).ToList();
        lock (_lock)
        {
            if (hash != null) { u.Salt = salt!; u.Hash = hash; u.MustChangePassword = false; SaveUsers(); }
            _security[username] = answers;
            SaveSecurity();
        }
        Notify();
    }

    /// <summary>The questions to show on the "Forgot password" screen.</summary>
    public List<string> RecoveryQuestions(string username)
    {
        var name = Canonical(username);
        lock (_lock)
        {
            if (!_users.ContainsKey(name)) throw new StoreException("No account with that username", 404);
            if (!_security.TryGetValue(name, out var q) || q.Count != SecurityQuestionCount)
                throw new StoreException("This account has no security questions yet. Ask the server admin to set a temporary password.", 409);
            return q.Select(a => a.Question).ToList();
        }
    }

    /// <summary>Checks all four answers; on success sets the new password, signs out other devices and returns a token.</summary>
    public (string Username, string Token) Recover(string username, IReadOnlyList<string> answers, string newPassword)
    {
        var name = Canonical(username);
        List<SecurityAnswer> stored;
        lock (_lock)
        {
            if (_recoveryFails.TryGetValue(name, out var f) && f.LockedUntil > DateTime.UtcNow)
                throw new StoreException($"Too many wrong answers. Try again in {Math.Ceiling((f.LockedUntil - DateTime.UtcNow).TotalMinutes)} minutes.", 429);
            if (!_users.ContainsKey(name) || !_security.TryGetValue(name, out stored!) || stored.Count != SecurityQuestionCount)
                throw new StoreException("Password recovery isn't set up for this account", 409);
        }
        CheckNewPassword(newPassword);
        var ok = answers.Count == SecurityQuestionCount &&
                 stored.Zip(answers).All(p => PasswordHasher.Verify(NormalizeAnswer(p.Second ?? ""), p.First.Salt, p.First.Hash));
        lock (_lock)
        {
            if (!ok)
            {
                var f = _recoveryFails.GetValueOrDefault(name);
                var fails = f.Fails + 1;
                _recoveryFails[name] = fails >= MaxRecoveryFails ? (0, DateTime.UtcNow + RecoveryLockout) : (fails, DateTime.MinValue);
                var left = MaxRecoveryFails - fails;
                throw new StoreException(fails >= MaxRecoveryFails
                    ? "Too many wrong answers. Password recovery is locked for 15 minutes."
                    : $"Those answers don't match. {left} {(left == 1 ? "try" : "tries")} left.", 401);
            }
            _recoveryFails.Remove(name);
            var u = _users[name];
            u.Salt = PasswordHasher.NewSalt();
            u.Hash = PasswordHasher.Hash(newPassword, u.Salt);
            u.MustChangePassword = false;
            foreach (var t in _sessions.Where(s => s.Value == name).Select(s => s.Key).ToList()) _sessions.Remove(t);
            var token = PasswordHasher.NewToken();
            _sessions[token] = name;
            SaveUsers(); SaveSessions();
            return (name, token);
        }
    }

    /// <summary>
    /// Renames an account everywhere: ratings, friendships (both directions), security questions
    /// and sessions. Phones stay signed in; the app picks up the new name on its next refresh.
    /// </summary>
    public string RenameUser(string oldName, string newName)
    {
        var name = newName.Trim();
        if (!UsernameRegex().IsMatch(name)) throw new StoreException("Username must be 3–20 letters, numbers or _");
        oldName = Canonical(oldName);
        lock (_lock)
        {
            if (!_users.TryGetValue(oldName, out var u)) throw new StoreException("No such user", 404);
            if (name == oldName) return name;
            // Changing only the capitals ("alex" → "Alex") is allowed; another account's name isn't.
            if (_users.ContainsKey(name) && !name.Equals(oldName, StringComparison.OrdinalIgnoreCase))
                throw new StoreException($"The username “{name}” is already taken", 409);

            _users.Remove(oldName);
            _users[name] = u;
            for (var i = 0; i < _ratings.Count; i++)
                if (_ratings[i].Username == oldName) _ratings[i] = _ratings[i] with { Username = name };
            for (var i = 0; i < _friends.Count; i++)
            {
                var (a, b) = _friends[i];
                _friends[i] = (a == oldName ? name : a, b == oldName ? name : b);
            }
            if (_security.Remove(oldName, out var q)) _security[name] = q;
            foreach (var t in _sessions.Where(s => s.Value == oldName).Select(s => s.Key).ToList()) _sessions[t] = name;
            if (_recoveryFails.Remove(oldName, out var rf)) _recoveryFails[name] = rf;
            if (_loginFails.Remove("user:" + oldName, out var lf)) _loginFails["user:" + name] = lf;
            for (var i = 0; i < _blocks.Count; i++)
            {
                var (a, b) = _blocks[i];
                _blocks[i] = (a == oldName ? name : a, b == oldName ? name : b);
            }
            for (var i = 0; i < _reports.Count; i++)
            {
                var r = _reports[i];
                _reports[i] = r with { Reporter = r.Reporter == oldName ? name : r.Reporter, Author = r.Author == oldName ? name : r.Author };
            }

            SaveUsers(); SaveRatings(); SaveFriends(); SaveSecurity(); SaveSessions(); SaveBlocks(); SaveReports();
        }
        Notify();
        return name;
    }

    public void ClearSecurityQuestions(string username)
    {
        lock (_lock) { if (_security.Remove(username)) SaveSecurity(); }
        Notify();
    }

    public void Logout(string token) { lock (_lock) { if (_sessions.Remove(token)) SaveSessions(); } }

    public string? UserForToken(string? token)
    {
        if (string.IsNullOrEmpty(token)) return null;
        lock (_lock) return _sessions.GetValueOrDefault(token);
    }

    /// <summary>
    /// Admin reset: sets a temporary password (at least 4 characters) that the user must replace
    /// at their next sign-in, and signs them out everywhere.
    /// </summary>
    public void SetTemporaryPassword(string username, string password)
    {
        if (password.Length < 4) throw new StoreException("A temporary password needs at least 4 characters");
        lock (_lock)
        {
            if (!_users.TryGetValue(username, out var u)) throw new StoreException("No such user", 404);
            u.Salt = PasswordHasher.NewSalt();
            u.Hash = PasswordHasher.Hash(password, u.Salt);
            u.MustChangePassword = true;
            _recoveryFails.Remove(username);
            _loginFails.Remove("user:" + username);
            foreach (var t in _sessions.Where(s => s.Value == username).Select(s => s.Key).ToList()) _sessions.Remove(t);
            SaveUsers(); SaveSessions();
        }
        Notify();
    }

    public List<UserInfo> Users()
    {
        lock (_lock)
            return _users.Select(u => new UserInfo(u.Key, u.Value.CreatedAt,
                    _ratings.Count(r => r.Username == u.Key), _friends.Count(f => f.User == u.Key),
                    _security.TryGetValue(u.Key, out var q) && q.Count == SecurityQuestionCount, u.Value.MustChangePassword))
                .OrderBy(u => u.Username).ToList();
    }

    public List<string> SearchUsers(string query, string excluding)
    {
        var q = query.Trim();
        lock (_lock) return _users.Keys
            .Where(u => !u.Equals(excluding, StringComparison.OrdinalIgnoreCase) && (q.Length == 0 || u.Contains(q, StringComparison.OrdinalIgnoreCase)))
            .Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ---- friends -----------------------------------------------------------------------------

    public List<string> Friends(string user)
    {
        var u = Canonical(user);
        lock (_lock) return _friends.Where(f => f.User == u).Select(f => f.Friend).Distinct().Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public void AddFriend(string user, string friend)
    {
        var f = Canonical(friend);
        if (f.Equals(user, StringComparison.OrdinalIgnoreCase)) throw new StoreException("You can't add yourself");
        lock (_lock)
        {
            if (!_users.ContainsKey(f) || BlockedEitherWay(user, f)) throw new StoreException($"No user called \"{f}\"", 404);
            if (!_friends.Contains((user, f))) { _friends.Add((user, f)); SaveFriends(); }
        }
        Notify();
    }

    public void RemoveFriend(string user, string friend)
    {
        var f = Canonical(friend);
        lock (_lock) { if (_friends.Remove((user, f))) SaveFriends(); }
        Notify();
    }
}
