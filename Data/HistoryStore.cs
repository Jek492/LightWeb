using Microsoft.Data.Sqlite;

namespace LightWeb.Data;

public sealed record HistoryEntry(string Url, string Title, long Visits, DateTime LastVisit)
{
    public string When => LastVisit.Date == DateTime.Today ? LastVisit.ToString("HH:mm") : LastVisit.ToString("dd/MM/yyyy  HH:mm");
    public string Host => Uri.TryCreate(Url, UriKind.Absolute, out var u) ? AppSettings.SiteKey(u.Host) : Url;
    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? Url : Title;
}

/// <summary>Cronologia di navigazione su SQLite. Ogni metodo è protetto: un errore del database non blocca mai il browser.</summary>
public sealed class HistoryStore
{
    readonly string _cs;
    readonly object _lock = new();
    readonly bool _ok;

    public HistoryStore(string path)
    {
        _cs = new SqliteConnectionStringBuilder { DataSource = path }.ToString();
        try
        {
            Exec("""
                PRAGMA journal_mode=WAL;
                CREATE TABLE IF NOT EXISTS history(
                    url TEXT PRIMARY KEY,
                    title TEXT NOT NULL DEFAULT '',
                    visits INTEGER NOT NULL DEFAULT 1,
                    last_visit INTEGER NOT NULL);
                CREATE INDEX IF NOT EXISTS ix_history_last ON history(last_visit DESC);
                """);
            _ok = true;
        }
        catch (Exception ex) { App.Log(ex); }
    }

    SqliteConnection Open()
    {
        var c = new SqliteConnection(_cs);
        c.Open();
        return c;
    }

    void Exec(string sql)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    static long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public void AddVisit(string url, string title)
    {
        if (!_ok) return;
        try
        {
            lock (_lock)
            {
                using var c = Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = """
                    INSERT INTO history(url, title, visits, last_visit) VALUES($u, $t, 1, $n)
                    ON CONFLICT(url) DO UPDATE SET visits = visits + 1, last_visit = $n,
                        title = CASE WHEN $t <> '' THEN $t ELSE title END;
                    """;
                cmd.Parameters.AddWithValue("$u", url);
                cmd.Parameters.AddWithValue("$t", title ?? "");
                cmd.Parameters.AddWithValue("$n", Now);
                cmd.ExecuteNonQuery();
            }
        }
        catch (Exception ex) { App.Log(ex); }
    }

    public void UpdateTitle(string url, string title)
    {
        if (!_ok || string.IsNullOrWhiteSpace(title)) return;
        try
        {
            lock (_lock)
            {
                using var c = Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "UPDATE history SET title = $t WHERE url = $u";
                cmd.Parameters.AddWithValue("$u", url);
                cmd.Parameters.AddWithValue("$t", title);
                cmd.ExecuteNonQuery();
            }
        }
        catch { }
    }

    /// <summary>Per i suggerimenti della barra indirizzi: le pagine più visitate che contengono il testo.</summary>
    public List<HistoryEntry> Search(string text, int limit) =>
        Query("WHERE url LIKE $q ESCAPE '\\' OR title LIKE $q ESCAPE '\\' ORDER BY visits DESC, last_visit DESC LIMIT $l", text, limit);

    /// <summary>Per la pagina Cronologia: le più recenti, con filtro opzionale.</summary>
    public List<HistoryEntry> Recent(string? filter, int limit) =>
        string.IsNullOrWhiteSpace(filter)
            ? Query("ORDER BY last_visit DESC LIMIT $l", null, limit)
            : Query("WHERE url LIKE $q ESCAPE '\\' OR title LIKE $q ESCAPE '\\' ORDER BY last_visit DESC LIMIT $l", filter, limit);

    List<HistoryEntry> Query(string where, string? text, int limit)
    {
        var list = new List<HistoryEntry>();
        if (!_ok) return list;
        try
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT url, title, visits, last_visit FROM history " + where;
            if (text != null)
                cmd.Parameters.AddWithValue("$q", "%" + text.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%");
            cmd.Parameters.AddWithValue("$l", limit);
            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add(new HistoryEntry(r.GetString(0), r.GetString(1), r.GetInt64(2),
                    DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(3)).LocalDateTime));
        }
        catch (Exception ex) { App.Log(ex); }
        return list;
    }

    // ================================================================== Sincronizzazione

    /// <summary>Riga grezza per la sincronizzazione: ora dell'ultima visita in millisecondi UTC.</summary>
    public sealed record SyncRow(string Url, string Title, long Visits, long LastMs);

    /// <summary>Le pagine visitate più di recente (per il file di sincronizzazione di questo PC).</summary>
    public List<SyncRow> ExportRecent(int limit)
    {
        var list = new List<SyncRow>();
        if (!_ok) return list;
        try
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT url, title, visits, last_visit FROM history ORDER BY last_visit DESC LIMIT $l";
            cmd.Parameters.AddWithValue("$l", limit);
            using var r = cmd.ExecuteReader();
            while (r.Read()) list.Add(new SyncRow(r.GetString(0), r.GetString(1), r.GetInt64(2), r.GetInt64(3)));
        }
        catch (Exception ex) { App.Log(ex); }
        return list;
    }

    /// <summary>Unisce la cronologia di un altro PC: per ogni pagina vince la visita più recente.</summary>
    public void MergeRemote(IEnumerable<SyncRow> rows)
    {
        if (!_ok) return;
        try
        {
            lock (_lock)
            {
                using var c = Open();
                using var tx = c.BeginTransaction();
                using var cmd = c.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO history(url, title, visits, last_visit) VALUES($u, $t, $v, $n)
                    ON CONFLICT(url) DO UPDATE SET visits = MAX(visits, $v),
                        title = CASE WHEN $n > last_visit AND $t <> '' THEN $t ELSE title END,
                        last_visit = MAX(last_visit, $n);
                    """;
                var pu = cmd.Parameters.Add("$u", SqliteType.Text);
                var pt = cmd.Parameters.Add("$t", SqliteType.Text);
                var pv = cmd.Parameters.Add("$v", SqliteType.Integer);
                var pn = cmd.Parameters.Add("$n", SqliteType.Integer);
                foreach (var e in rows)
                {
                    pu.Value = e.Url; pt.Value = e.Title ?? ""; pv.Value = Math.Max(1, e.Visits); pn.Value = e.LastMs;
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
        }
        catch (Exception ex) { App.Log(ex); }
    }

    /// <summary>Cancellazione fatta su un altro PC: si toglie la pagina se non è stata rivisitata dopo.</summary>
    public void DeleteIfOlder(string url, long ms)
    {
        if (!_ok) return;
        try
        {
            lock (_lock)
            {
                using var c = Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "DELETE FROM history WHERE url = $u AND last_visit <= $n";
                cmd.Parameters.AddWithValue("$u", url);
                cmd.Parameters.AddWithValue("$n", ms);
                cmd.ExecuteNonQuery();
            }
        }
        catch { }
    }

    /// <summary>"Cancella cronologia" fatto su un altro PC: via tutto ciò che è più vecchio di quel momento.</summary>
    public void ClearOlder(long ms)
    {
        if (!_ok) return;
        try
        {
            lock (_lock)
            {
                using var c = Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "DELETE FROM history WHERE last_visit <= $n";
                cmd.Parameters.AddWithValue("$n", ms);
                cmd.ExecuteNonQuery();
            }
        }
        catch { }
    }

    /// <summary>Chiamato a ogni cancellazione fatta qui, perché venga ripetuta sugli altri PC.</summary>
    public event Action<string?>? Deleted;

    public void Delete(string url)
    {
        Deleted?.Invoke(url);
        if (!_ok) return;
        try
        {
            lock (_lock)
            {
                using var c = Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "DELETE FROM history WHERE url = $u";
                cmd.Parameters.AddWithValue("$u", url);
                cmd.ExecuteNonQuery();
            }
        }
        catch { }
    }

    public void Clear()
    {
        Deleted?.Invoke(null);
        if (!_ok) return;
        try { lock (_lock) Exec("DELETE FROM history; VACUUM;"); } catch { }
    }

    /// <summary>Importazione in blocco (da Brave): unisce le visite senza duplicare le pagine.</summary>
    public int Import(IEnumerable<HistoryEntry> items)
    {
        if (!_ok) return 0;
        int n = 0;
        lock (_lock)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO history(url, title, visits, last_visit) VALUES($u, $t, $v, $n)
                ON CONFLICT(url) DO UPDATE SET visits = MAX(visits, $v), last_visit = MAX(last_visit, $n),
                    title = CASE WHEN title = '' THEN $t ELSE title END;
                """;
            var pu = cmd.Parameters.Add("$u", SqliteType.Text);
            var pt = cmd.Parameters.Add("$t", SqliteType.Text);
            var pv = cmd.Parameters.Add("$v", SqliteType.Integer);
            var pn = cmd.Parameters.Add("$n", SqliteType.Integer);
            foreach (var e in items)
            {
                pu.Value = e.Url;
                pt.Value = e.Title ?? "";
                pv.Value = Math.Max(1, e.Visits);
                pn.Value = new DateTimeOffset(e.LastVisit.ToUniversalTime()).ToUnixTimeMilliseconds();
                cmd.ExecuteNonQuery();
                n++;
            }
            tx.Commit();
        }
        return n;
    }
}
