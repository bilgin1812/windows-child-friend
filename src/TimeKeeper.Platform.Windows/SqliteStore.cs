using Microsoft.Data.Sqlite;
using TimeKeeper.Core;

namespace TimeKeeper.Platform.Windows;

// F1/F2/F3/F4 + AD-6 (single-writer) + AD-18 (schema ownership).
// Un seul writer : le Service. Fichier à %ProgramData%\windows-child-friend\state.db.
public sealed class SqliteStore : IDisposable
{
    public const string DefaultSubfolder = "windows-child-friend";
    public const string DbFileName = "state.db";

    private readonly string _connectionString;

    public string DbPath { get; }

    public SqliteStore(string? programDataFolder = null)
    {
        programDataFolder ??= Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var folder = Path.Combine(programDataFolder, DefaultSubfolder);
        Directory.CreateDirectory(folder);
        DbPath = Path.Combine(folder, DbFileName);
        _connectionString = $"Data Source={DbPath};Foreign Keys=True";
    }

    public SqliteConnection Open()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using (var pragma = conn.CreateCommand())
        {
            pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;";
            pragma.ExecuteNonQuery();
        }
        return conn;
    }

    // --- Schema management (AD-18) ---

    public int CurrentSchemaVersion()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"CREATE TABLE IF NOT EXISTS schema_version (
                            version INTEGER PRIMARY KEY, applied_at_utc TEXT NOT NULL);";
        cmd.ExecuteNonQuery();

        cmd.CommandText = "SELECT COALESCE(MAX(version), 0) FROM schema_version";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    public void EnsureSchemaUpToDate()
    {
        var current = CurrentSchemaVersion();
        if (current < 1)
        {
            BackupBeforeMigration(1);
            ApplyV1();
            StampVersion(1);
        }
    }

    private void BackupBeforeMigration(int targetVersion)
    {
        if (!File.Exists(DbPath)) return;
        var backup = DbPath + $".bak.v{targetVersion}";
        if (!File.Exists(backup))
        {
            File.Copy(DbPath, backup, overwrite: false);
        }
    }

    private void StampVersion(int version)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "INSERT INTO schema_version (version, applied_at_utc) VALUES ($v, $t)";
        cmd.Parameters.AddWithValue("$v", version);
        cmd.Parameters.AddWithValue("$t", DateTime.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    private void ApplyV1()
    {
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS parent_config (
                id INTEGER PRIMARY KEY CHECK (id = 1),
                pin_hash TEXT,
                created_at_utc TEXT NOT NULL,
                end_action_default TEXT NOT NULL DEFAULT 'CloseApps'
            );
            INSERT OR IGNORE INTO parent_config (id, pin_hash, created_at_utc, end_action_default)
                VALUES (1, NULL, '2026-01-01T00:00:00Z', 'CloseApps');

            CREATE TABLE IF NOT EXISTS child (
                user_sid TEXT PRIMARY KEY,
                display_name TEXT NOT NULL,
                created_at_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS rule (
                rule_id TEXT PRIMARY KEY,
                user_sid TEXT NOT NULL REFERENCES child(user_sid) ON DELETE CASCADE,
                name TEXT NOT NULL,
                daily_limit_minutes INTEGER NOT NULL,
                session_limit_minutes INTEGER NOT NULL,
                warning_threshold_seconds INTEGER NOT NULL DEFAULT 300,
                days_mask TEXT NOT NULL DEFAULT '1111111',
                end_action TEXT NOT NULL DEFAULT 'CloseApps'
            );

            CREATE TABLE IF NOT EXISTS app_category (
                user_sid TEXT NOT NULL,
                executable_name TEXT NOT NULL,
                counted INTEGER NOT NULL,
                PRIMARY KEY (user_sid, executable_name)
            );

            CREATE TABLE IF NOT EXISTS daily_budget (
                user_sid TEXT NOT NULL,
                date_utc TEXT NOT NULL,
                consumed_seconds INTEGER NOT NULL DEFAULT 0,
                limit_minutes INTEGER NOT NULL,
                rule_id TEXT,
                PRIMARY KEY (user_sid, date_utc)
            );

            CREATE TABLE IF NOT EXISTS foreground_event (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                user_sid TEXT NOT NULL,
                executable_name TEXT NOT NULL,
                started_at_utc TEXT NOT NULL,
                duration_seconds INTEGER NOT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_fg_user_date ON foreground_event (user_sid, started_at_utc);
        ";
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    // --- PIN ---

    public string? GetPinHash()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT pin_hash FROM parent_config WHERE id = 1";
        var result = cmd.ExecuteScalar();
        return result == DBNull.Value ? null : (string?)result;
    }

    public void SetPinHash(string hash)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE parent_config SET pin_hash = $h WHERE id = 1";
        cmd.Parameters.AddWithValue("$h", hash);
        cmd.ExecuteNonQuery();
    }

    public string GetEndActionDefault()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT end_action_default FROM parent_config WHERE id = 1";
        return (string)(cmd.ExecuteScalar() ?? "CloseApps");
    }

    // --- Children ---

    public void EnsureChild(string userSid, string displayName)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"INSERT OR IGNORE INTO child (user_sid, display_name, created_at_utc)
                            VALUES ($sid, $name, $now)";
        cmd.Parameters.AddWithValue("$sid", userSid);
        cmd.Parameters.AddWithValue("$name", displayName);
        cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<(string Sid, string Name)> ListChildren()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT user_sid, display_name FROM child ORDER BY display_name";
        using var r = cmd.ExecuteReader();
        var list = new List<(string, string)>();
        while (r.Read()) list.Add((r.GetString(0), r.GetString(1)));
        return list;
    }

    // --- Rules ---

    public string UpsertRule(Rule rule)
    {
        var id = string.IsNullOrEmpty(rule.RuleId) ? Guid.NewGuid().ToString("N") : rule.RuleId;
        EnsureChild(rule.UserSid, rule.UserSid);

        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO rule (rule_id, user_sid, name, daily_limit_minutes, session_limit_minutes,
                              warning_threshold_seconds, days_mask, end_action)
            VALUES ($id, $sid, $name, $dly, $ses, $warn, $mask, $act)
            ON CONFLICT(rule_id) DO UPDATE SET
                user_sid = excluded.user_sid,
                name = excluded.name,
                daily_limit_minutes = excluded.daily_limit_minutes,
                session_limit_minutes = excluded.session_limit_minutes,
                warning_threshold_seconds = excluded.warning_threshold_seconds,
                days_mask = excluded.days_mask,
                end_action = excluded.end_action;";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$sid", rule.UserSid);
        cmd.Parameters.AddWithValue("$name", rule.Name);
        cmd.Parameters.AddWithValue("$dly", rule.DailyLimitMinutes);
        cmd.Parameters.AddWithValue("$ses", rule.SessionLimitMinutes);
        cmd.Parameters.AddWithValue("$warn", rule.WarningThresholdSeconds);
        cmd.Parameters.AddWithValue("$mask", rule.DaysMask);
        cmd.Parameters.AddWithValue("$act", rule.EndAction.ToString());
        cmd.ExecuteNonQuery();
        return id;
    }

    public void DeleteRule(string ruleId)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM rule WHERE rule_id = $id";
        cmd.Parameters.AddWithValue("$id", ruleId);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<Rule> ListRules()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"SELECT rule_id, user_sid, name, daily_limit_minutes,
                            session_limit_minutes, warning_threshold_seconds, days_mask, end_action FROM rule";
        using var r = cmd.ExecuteReader();
        var list = new List<Rule>();
        while (r.Read())
        {
            list.Add(new Rule(
                r.GetString(0), r.GetString(1), r.GetString(2),
                r.GetInt32(3), r.GetInt32(4), r.GetInt32(5),
                r.GetString(6),
                Enum.TryParse<EndAction>(r.GetString(7), out var act) ? act : EndAction.CloseApps));
        }
        return list;
    }

    public Rule? FindActiveRuleFor(string userSid) => ListRules().FirstOrDefault(r => r.UserSid == userSid);

    // --- App categories ---

    public void UpsertAppCategory(AppCategory cat)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"INSERT INTO app_category (user_sid, executable_name, counted)
                            VALUES ($sid, $exe, $c)
                            ON CONFLICT(user_sid, executable_name) DO UPDATE SET counted = excluded.counted";
        cmd.Parameters.AddWithValue("$sid", cat.UserSid);
        cmd.Parameters.AddWithValue("$exe", cat.ExecutableName);
        cmd.Parameters.AddWithValue("$c", cat.Counted ? 1 : 0);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<AppCategory> ListAppCategories()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT user_sid, executable_name, counted FROM app_category";
        using var r = cmd.ExecuteReader();
        var list = new List<AppCategory>();
        while (r.Read())
        {
            list.Add(new AppCategory(r.GetString(0), r.GetString(1), r.GetInt32(2) != 0));
        }
        return list;
    }

    // --- Foreground events ---

    public void InsertForegroundEvent(string userSid, string exe, DateTime startedAtUtc, int durationSeconds)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"INSERT INTO foreground_event (user_sid, executable_name, started_at_utc, duration_seconds)
                            VALUES ($sid, $exe, $t, $d)";
        cmd.Parameters.AddWithValue("$sid", userSid);
        cmd.Parameters.AddWithValue("$exe", exe);
        cmd.Parameters.AddWithValue("$t", startedAtUtc.ToString("O"));
        cmd.Parameters.AddWithValue("$d", durationSeconds);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<ForegroundSample> GetForegroundEventsForDay(string userSid, DateOnly dateUtc)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"SELECT executable_name, started_at_utc, duration_seconds
                            FROM foreground_event
                            WHERE user_sid = $sid
                              AND substr(started_at_utc, 1, 10) = $d
                            ORDER BY started_at_utc";
        cmd.Parameters.AddWithValue("$sid", userSid);
        cmd.Parameters.AddWithValue("$d", dateUtc.ToString("yyyy-MM-dd"));
        using var r = cmd.ExecuteReader();
        var list = new List<ForegroundSample>();
        while (r.Read())
        {
            list.Add(new ForegroundSample(
                userSid, r.GetString(0),
                DateTimeOffset.Parse(r.GetString(1)),
                r.GetInt32(2)));
        }
        return list;
    }

    // --- Daily budget ---

    public void UpsertDailyBudgetConsumed(string userSid, DateOnly dateUtc, int consumedSeconds, int limitMinutes, string? ruleId)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO daily_budget (user_sid, date_utc, consumed_seconds, limit_minutes, rule_id)
            VALUES ($sid, $d, $c, $l, $r)
            ON CONFLICT(user_sid, date_utc) DO UPDATE SET
                consumed_seconds = excluded.consumed_seconds,
                limit_minutes = excluded.limit_minutes,
                rule_id = excluded.rule_id;";
        cmd.Parameters.AddWithValue("$sid", userSid);
        cmd.Parameters.AddWithValue("$d", dateUtc.ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("$c", consumedSeconds);
        cmd.Parameters.AddWithValue("$l", limitMinutes);
        cmd.Parameters.AddWithValue("$r", (object?)ruleId ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    public DailyBudget? GetDailyBudget(string userSid, DateOnly dateUtc)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"SELECT consumed_seconds, limit_minutes, rule_id FROM daily_budget
                            WHERE user_sid = $sid AND date_utc = $d";
        cmd.Parameters.AddWithValue("$sid", userSid);
        cmd.Parameters.AddWithValue("$d", dateUtc.ToString("yyyy-MM-dd"));
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return new DailyBudget(userSid, dateUtc, r.GetInt32(0) / 60, r.GetInt32(1), r.IsDBNull(2) ? null : r.GetString(2));
    }

    public void Dispose() => SqliteConnection.ClearAllPools();
}
