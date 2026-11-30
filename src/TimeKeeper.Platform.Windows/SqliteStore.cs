using Microsoft.Data.Sqlite;
using TimeKeeper.Core;

namespace TimeKeeper.Platform.Windows;

// F1/F2/F3/F4 + AD-6 (single-writer) + AD-18 (schema ownership).
// Un seul writer : le Service. Fichier a %ProgramData%\windows-child-friend\state.db.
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
            pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA foreign_keys=ON;";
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
            current = 1;
        }
        if (current < 2)
        {
            BackupBeforeMigration(2);
            ApplyV2();
            StampVersion(2);
            current = 2;
        }
        if (current < 3)
        {
            BackupBeforeMigration(3);
            ApplyV3();
            StampVersion(3);
            current = 3;
        }
        if (current < 4)
        {
            BackupBeforeMigration(4);
            ApplyV4();
            StampVersion(4);
            current = 4;
        }
        if (current < 5)
        {
            BackupBeforeMigration(5);
            ApplyV5();
            StampVersion(5);
            current = 5;
        }
        if (current < 6)
        {
            BackupBeforeMigration(6);
            ApplyV6();
            StampVersion(6);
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
                VALUES (1, NULL, $now, 'CloseApps');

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
        cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O"));
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    private void ApplyV2()
    {
        // Ajoute : limites par jour de la semaine + tranches horaires avec quota propre.
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS rule_daily_limit (
                rule_id TEXT NOT NULL REFERENCES rule(rule_id) ON DELETE CASCADE,
                day_of_week INTEGER NOT NULL CHECK (day_of_week BETWEEN 0 AND 6),
                daily_limit_minutes INTEGER NOT NULL,
                PRIMARY KEY (rule_id, day_of_week)
            );
            CREATE TABLE IF NOT EXISTS rule_time_slot (
                rule_id TEXT NOT NULL REFERENCES rule(rule_id) ON DELETE CASCADE,
                slot_index INTEGER NOT NULL,
                start_hour INTEGER NOT NULL CHECK (start_hour BETWEEN 0 AND 24),
                end_hour INTEGER NOT NULL CHECK (end_hour BETWEEN 0 AND 24),
                max_minutes INTEGER NOT NULL,
                PRIMARY KEY (rule_id, slot_index)
            );
        ";
        cmd.ExecuteNonQuery();

        // Migration des rules V1 : si l ancienne rule avait days_mask + daily_limit_minutes,
        // on populate rule_daily_limit avec la meme limite pour les jours actifs.
        cmd.CommandText = "SELECT rule_id, daily_limit_minutes, days_mask FROM rule";
        var migrations = new List<(string rid, int limit, string mask)>();
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                migrations.Add((r.GetString(0), r.GetInt32(1), r.GetString(2)));
            }
        }
        foreach (var (rid, limit, mask) in migrations)
        {
            for (var d = 0; d < 7; d++)
            {
                var active = d < mask.Length && mask[d] == '1';
                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = @"INSERT OR REPLACE INTO rule_daily_limit (rule_id, day_of_week, daily_limit_minutes)
                                    VALUES ($r, $d, $l)";
                ins.Parameters.AddWithValue("$r", rid);
                ins.Parameters.AddWithValue("$d", d);
                ins.Parameters.AddWithValue("$l", active ? limit : 0);
                ins.ExecuteNonQuery();
            }
        }
        tx.Commit();
    }

    private void ApplyV3()
    {
        // Ajoute la table daily_bonus : minutes supplémentaires accordées à un enfant
        // pour un jour donné (feature "bonus temps"). Clé composite (user_sid, date_utc).
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
            CREATE TABLE IF NOT EXISTS daily_bonus (
                user_sid TEXT NOT NULL,
                date_utc TEXT NOT NULL,
                bonus_minutes INTEGER NOT NULL DEFAULT 0,
                updated_at_utc TEXT NOT NULL,
                PRIMARY KEY (user_sid, date_utc)
            );";
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    private void ApplyV4()
    {
        // Issue #4: état du PIN rate-limiter persisté sur parent_config pour
        // survivre à un redémarrage du service.
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
            ALTER TABLE parent_config ADD COLUMN failed_attempts INTEGER NOT NULL DEFAULT 0;
            ALTER TABLE parent_config ADD COLUMN lockout_until_utc TEXT NULL;";
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    private void ApplyV5()
    {
        // Plan Partie B: nombre d'affichages pour l'action FunMessage, par règle.
        // Défaut 1 = comportement one-shot historique.
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "ALTER TABLE rule ADD COLUMN fun_message_repeats INTEGER NOT NULL DEFAULT 1;";
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    private void ApplyV6()
    {
        // Plan Partie C: typage d'app (Game/Browser/Other/NotCounted). La colonne
        // legacy counted reste en place pour compat lecture, mais le type est la
        // source de vérité désormais. Les exclusions existantes (counted=0) sont
        // migrées en NotCounted; tout le reste tombe en Other (visible, hors budget).
        // Le parent devra ensuite marquer explicitement Game/Browser pour recommencer
        // à compter — c'est volontaire (Partie C change le défaut de "compté" à "non compté").
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"
            ALTER TABLE app_category ADD COLUMN app_type INTEGER NOT NULL DEFAULT 3;
            UPDATE app_category SET app_type = 0 WHERE counted = 0;";
        cmd.ExecuteNonQuery();
        tx.Commit();
    }

    // --- PIN rate limiter state (persist, issue #4) ---

    public (int FailedAttempts, DateTimeOffset? LockoutUntilUtc) GetPinLimiterState()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT failed_attempts, lockout_until_utc FROM parent_config WHERE id = 1";
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return (0, null);
        var fa = r.IsDBNull(0) ? 0 : r.GetInt32(0);
        DateTimeOffset? until = r.IsDBNull(1) ? null : DateTimeOffset.Parse(r.GetString(1));
        return (fa, until);
    }

    public void SetPinLimiterState(int failedAttempts, DateTimeOffset? lockoutUntilUtc)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"UPDATE parent_config
                            SET failed_attempts = $f, lockout_until_utc = $u
                            WHERE id = 1";
        cmd.Parameters.AddWithValue("$f", failedAttempts);
        cmd.Parameters.AddWithValue("$u", lockoutUntilUtc.HasValue ? lockoutUntilUtc.Value.UtcDateTime.ToString("O") : (object)DBNull.Value);
        cmd.ExecuteNonQuery();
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

    // Issue #5: ne pas écraser le display_name par le SID. Les chemins agent
    // (HandleForegroundEvent, HandleSessionStarted) appellent EnsureChild avec
    // le SID comme nom faute de mieux; si une entrée existe avec un vrai nom,
    // on le conserve.
    public void EnsureChild(string userSid, string displayName)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"INSERT INTO child (user_sid, display_name, created_at_utc)
                            VALUES ($sid, $name, $now)
                            ON CONFLICT(user_sid) DO UPDATE SET
                                display_name = CASE
                                    WHEN excluded.display_name = excluded.user_sid THEN child.display_name
                                    ELSE excluded.display_name
                                END";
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

    // Plan Partie A: supprime l'enfant du suivi — child + cascade sur rule/
    // rule_daily_limit/rule_time_slot — et nettoie les tables sans FK
    // (foreground_event, app_category, daily_bonus, daily_budget). Le compte
    // Windows local n'est PAS touché.
    public void DeleteChild(string userSid)
    {
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        foreach (var sql in new[]
                 {
                     "DELETE FROM foreground_event WHERE user_sid = $sid",
                     "DELETE FROM app_category WHERE user_sid = $sid",
                     "DELETE FROM daily_bonus WHERE user_sid = $sid",
                     "DELETE FROM daily_budget WHERE user_sid = $sid",
                     "DELETE FROM child WHERE user_sid = $sid",
                 })
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("$sid", userSid);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    // --- Rules (V2 model) ---

    public string UpsertRule(Rule rule)
    {
        var id = string.IsNullOrEmpty(rule.RuleId) ? Guid.NewGuid().ToString("N") : rule.RuleId;
        EnsureChild(rule.UserSid, rule.UserSid);

        using var conn = Open();
        using var tx = conn.BeginTransaction();

        // Upsert rule principal. days_mask/daily_limit_minutes/session_limit_minutes sont des champs
        // legacy V1 : on les garde non null avec des valeurs neutres pour compat lecture ancienne.
        using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT INTO rule (rule_id, user_sid, name, daily_limit_minutes, session_limit_minutes,
                                  warning_threshold_seconds, days_mask, end_action, fun_message_repeats)
                VALUES ($id, $sid, $name, 0, 0, $warn, '0000000', $act, $reps)
                ON CONFLICT(rule_id) DO UPDATE SET
                    user_sid = excluded.user_sid,
                    name = excluded.name,
                    warning_threshold_seconds = excluded.warning_threshold_seconds,
                    end_action = excluded.end_action,
                    fun_message_repeats = excluded.fun_message_repeats;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$sid", rule.UserSid);
            cmd.Parameters.AddWithValue("$name", rule.Name);
            cmd.Parameters.AddWithValue("$warn", rule.WarningThresholdSeconds);
            cmd.Parameters.AddWithValue("$act", rule.EndAction.ToString());
            cmd.Parameters.AddWithValue("$reps", Math.Clamp(rule.FunMessageRepeats, 1, 20));
            cmd.ExecuteNonQuery();
        }

        // Replace daily limits
        using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM rule_daily_limit WHERE rule_id = $id";
            del.Parameters.AddWithValue("$id", id);
            del.ExecuteNonQuery();
        }
        for (var d = 0; d < Math.Min(7, rule.DailyLimitsPerDay.Count); d++)
        {
            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = @"INSERT INTO rule_daily_limit (rule_id, day_of_week, daily_limit_minutes)
                                VALUES ($r, $d, $l)";
            ins.Parameters.AddWithValue("$r", id);
            ins.Parameters.AddWithValue("$d", d);
            ins.Parameters.AddWithValue("$l", Math.Max(0, rule.DailyLimitsPerDay[d]));
            ins.ExecuteNonQuery();
        }

        // Replace time slots
        using (var del = conn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM rule_time_slot WHERE rule_id = $id";
            del.Parameters.AddWithValue("$id", id);
            del.ExecuteNonQuery();
        }
        for (var i = 0; i < rule.TimeSlots.Count; i++)
        {
            var s = rule.TimeSlots[i];
            if (!s.IsValid()) continue;
            using var ins = conn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = @"INSERT INTO rule_time_slot (rule_id, slot_index, start_hour, end_hour, max_minutes)
                                VALUES ($r, $i, $sh, $eh, $m)";
            ins.Parameters.AddWithValue("$r", id);
            ins.Parameters.AddWithValue("$i", i);
            ins.Parameters.AddWithValue("$sh", s.StartHour);
            ins.Parameters.AddWithValue("$eh", s.EndHour);
            ins.Parameters.AddWithValue("$m", s.MaxMinutes);
            ins.ExecuteNonQuery();
        }

        tx.Commit();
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
        var rules = new List<(string Id, string UserSid, string Name, int WarnSec, EndAction Act, int Reps)>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = @"SELECT rule_id, user_sid, name, warning_threshold_seconds, end_action, fun_message_repeats FROM rule";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                rules.Add((r.GetString(0), r.GetString(1), r.GetString(2), r.GetInt32(3),
                    Enum.TryParse<EndAction>(r.GetString(4), out var act) ? act : EndAction.CloseApps,
                    r.GetInt32(5)));
            }
        }

        var limitsByRule = new Dictionary<string, int[]>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT rule_id, day_of_week, daily_limit_minutes FROM rule_daily_limit";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var rid = r.GetString(0);
                if (!limitsByRule.TryGetValue(rid, out var arr)) { arr = new int[7]; limitsByRule[rid] = arr; }
                var d = r.GetInt32(1);
                if (d is >= 0 and < 7) arr[d] = r.GetInt32(2);
            }
        }

        var slotsByRule = new Dictionary<string, List<TimeSlot>>();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = @"SELECT rule_id, start_hour, end_hour, max_minutes FROM rule_time_slot ORDER BY rule_id, slot_index";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var rid = r.GetString(0);
                if (!slotsByRule.TryGetValue(rid, out var list)) { list = new List<TimeSlot>(); slotsByRule[rid] = list; }
                list.Add(new TimeSlot(r.GetInt32(1), r.GetInt32(2), r.GetInt32(3)));
            }
        }

        var result = new List<Rule>();
        foreach (var (id, userSid, name, warnSec, act, reps) in rules)
        {
            var limits = limitsByRule.TryGetValue(id, out var la) ? la : new int[7];
            var slots = slotsByRule.TryGetValue(id, out var ls) ? ls : new List<TimeSlot>();
            result.Add(new Rule(id, userSid, name, warnSec, limits, slots, act, Math.Max(1, reps)));
        }
        return result;
    }

    public Rule? FindActiveRuleFor(string userSid) => ListRules().FirstOrDefault(r => r.UserSid == userSid);

    // --- App categories ---

    public void UpsertAppCategory(AppCategory cat)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        // app_type est la source de vérité; counted legacy est dérivé pour compat
        // lecture ancienne (counted != 0 ssi type dans {Game, Browser, Other}).
        var legacyCounted = cat.Type != AppTypeKind.NotCounted ? 1 : 0;
        cmd.CommandText = @"INSERT INTO app_category (user_sid, executable_name, counted, app_type)
                            VALUES ($sid, $exe, $c, $t)
                            ON CONFLICT(user_sid, executable_name) DO UPDATE SET
                                counted = excluded.counted,
                                app_type = excluded.app_type";
        cmd.Parameters.AddWithValue("$sid", cat.UserSid);
        cmd.Parameters.AddWithValue("$exe", cat.ExecutableName);
        cmd.Parameters.AddWithValue("$c", legacyCounted);
        cmd.Parameters.AddWithValue("$t", (int)cat.Type);
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<AppCategory> ListAppCategories()
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT user_sid, executable_name, app_type FROM app_category";
        using var r = cmd.ExecuteReader();
        var list = new List<AppCategory>();
        while (r.Read())
        {
            var typeInt = r.GetInt32(2);
            var type = Enum.IsDefined(typeof(AppTypeKind), typeInt)
                ? (AppTypeKind)typeInt
                : AppTypeKind.Other;
            list.Add(new AppCategory(r.GetString(0), r.GetString(1), type));
        }
        return list;
    }

    // Plan Partie C: toutes les apps vues dans foreground_event sur les N derniers
    // jours. Permet à l'onglet Applications d'afficher les exes non encore
    // catégorisés pour que le parent les classe.
    public IReadOnlyList<(string UserSid, string ExecutableName)> ListObservedApps(DateTime sinceUtc)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"SELECT DISTINCT user_sid, executable_name FROM foreground_event
                            WHERE started_at_utc >= $since
                            ORDER BY user_sid, executable_name";
        cmd.Parameters.AddWithValue("$since", sinceUtc.ToString("O"));
        using var r = cmd.ExecuteReader();
        var list = new List<(string, string)>();
        while (r.Read()) list.Add((r.GetString(0), r.GetString(1)));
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

    // Issue #6: on sélectionne sur un INTERVALLE UTC [startUtc, endUtc[ qui
    // correspond au jour LOCAL demandé. Évite que le compteur se reset à
    // minuit UTC alors que les limites sont en heure locale.
    public IReadOnlyList<ForegroundSample> GetForegroundEventsForLocalDay(
        string userSid, DateOnly localDay, TimeZoneInfo tz)
    {
        var startLocal = localDay.ToDateTime(TimeOnly.MinValue);
        var endLocal = localDay.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var startUtc = TimeZoneInfo.ConvertTimeToUtc(startLocal, tz);
        var endUtc = TimeZoneInfo.ConvertTimeToUtc(endLocal, tz);
        return GetForegroundEventsInUtcRange(userSid, startUtc, endUtc);
    }

    public IReadOnlyList<ForegroundSample> GetForegroundEventsInUtcRange(
        string userSid, DateTime startUtcInclusive, DateTime endUtcExclusive)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"SELECT executable_name, started_at_utc, duration_seconds
                            FROM foreground_event
                            WHERE user_sid = $sid
                              AND started_at_utc >= $start
                              AND started_at_utc < $end
                            ORDER BY started_at_utc";
        cmd.Parameters.AddWithValue("$sid", userSid);
        cmd.Parameters.AddWithValue("$start", startUtcInclusive.ToString("O"));
        cmd.Parameters.AddWithValue("$end", endUtcExclusive.ToString("O"));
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

    // --- Daily budget (snapshot cache) ---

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

    // --- Historique (agrégé par jour, counted apps seulement) ---

    public IReadOnlyDictionary<DateOnly, int> GetConsumedSecondsByDay(string userSid, DateOnly fromUtc, DateOnly toUtc)
    {
        // Agrège les durées des foreground_events sur une fenêtre de dates.
        // Note : ne filtre PAS par catégorisation ici — le filtrage par app
        // catégorisée se fait côté caller (Dispatcher) pour rester cohérent
        // avec GetSummary (aujourd'hui).
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"SELECT substr(started_at_utc, 1, 10) AS d, SUM(duration_seconds)
                            FROM foreground_event
                            WHERE user_sid = $sid
                              AND substr(started_at_utc, 1, 10) BETWEEN $f AND $t
                            GROUP BY d";
        cmd.Parameters.AddWithValue("$sid", userSid);
        cmd.Parameters.AddWithValue("$f", fromUtc.ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("$t", toUtc.ToString("yyyy-MM-dd"));
        using var r = cmd.ExecuteReader();
        var dict = new Dictionary<DateOnly, int>();
        while (r.Read())
        {
            var day = DateOnly.Parse(r.GetString(0));
            dict[day] = r.GetInt32(1);
        }
        return dict;
    }

    // Issue #6: range de jours locaux [fromLocal, toLocal] inclusif.
    public IReadOnlyList<ForegroundSample> GetForegroundEventsInLocalRange(
        string userSid, DateOnly fromLocal, DateOnly toLocal, TimeZoneInfo tz)
    {
        var startLocal = fromLocal.ToDateTime(TimeOnly.MinValue);
        var endLocal = toLocal.AddDays(1).ToDateTime(TimeOnly.MinValue);
        var startUtc = TimeZoneInfo.ConvertTimeToUtc(startLocal, tz);
        var endUtc = TimeZoneInfo.ConvertTimeToUtc(endLocal, tz);
        return GetForegroundEventsInUtcRange(userSid, startUtc, endUtc);
    }

    // --- Bonus de temps (table daily_bonus, v3) ---

    public int GetBonusMinutes(string userSid, DateOnly dateUtc)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT bonus_minutes FROM daily_bonus WHERE user_sid = $sid AND date_utc = $d";
        cmd.Parameters.AddWithValue("$sid", userSid);
        cmd.Parameters.AddWithValue("$d", dateUtc.ToString("yyyy-MM-dd"));
        var result = cmd.ExecuteScalar();
        return result is null or DBNull ? 0 : Convert.ToInt32(result);
    }

    public int AddBonusMinutes(string userSid, DateOnly dateUtc, int addMinutes)
    {
        using var conn = Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            INSERT INTO daily_bonus (user_sid, date_utc, bonus_minutes, updated_at_utc)
            VALUES ($sid, $d, $m, $t)
            ON CONFLICT(user_sid, date_utc) DO UPDATE SET
                bonus_minutes = bonus_minutes + excluded.bonus_minutes,
                updated_at_utc = excluded.updated_at_utc
            RETURNING bonus_minutes;";
        cmd.Parameters.AddWithValue("$sid", userSid);
        cmd.Parameters.AddWithValue("$d", dateUtc.ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("$m", addMinutes);
        cmd.Parameters.AddWithValue("$t", DateTime.UtcNow.ToString("O"));
        var result = cmd.ExecuteScalar();
        return result is null or DBNull ? addMinutes : Convert.ToInt32(result);
    }

    public void Dispose() => SqliteConnection.ClearAllPools();
}
