using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace LightWeb.Data;

/// <summary>Un accesso salvato: sito (origine), nome utente e password.</summary>
public sealed class SavedLogin
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    /// <summary>Origine del sito, es. "https://accounts.example.com".</summary>
    public string Origin { get; set; } = "";
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";
    public string Note { get; set; } = "";
    public DateTime Created { get; set; } = DateTime.Now;
    public DateTime Modified { get; set; } = DateTime.Now;
    public DateTime LastUsed { get; set; }

    public string Host => PasswordStore.HostOf(Origin);
    public string Site => AppSettings.SiteKey(Host);
}

/// <summary>
/// Password salvate di LightWeb. Il file (passwords.dat) è cifrato con DPAPI: lo può aprire solo
/// l'utente di Windows che l'ha creato, su questo PC. Le password non vengono mai sincronizzate.
/// </summary>
public sealed class PasswordStore
{
    sealed class FileData
    {
        public List<SavedLogin> Logins { get; set; } = new();
        /// <summary>Siti per cui l'utente ha scelto "Mai": non si propone di salvare.</summary>
        public List<string> Never { get; set; } = new();
        /// <summary>Le password salvate dal motore (WebView2) sono già state portate qui.</summary>
        public bool ImportedEngine { get; set; }
    }

    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("LightWeb.Passwords.v1");
    static string FilePath => Path.Combine(AppSettings.Dir, "passwords.dat");

    FileData _data = new();
    public IReadOnlyList<SavedLogin> Logins => _data.Logins;
    public IReadOnlyList<string> Never => _data.Never;
    /// <summary>Qualcosa è cambiato (per aggiornare le Impostazioni aperte).</summary>
    public event Action? Changed;

    public static PasswordStore Load()
    {
        var s = new PasswordStore();
        try
        {
            if (File.Exists(FilePath))
            {
                var plain = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), Entropy, DataProtectionScope.CurrentUser);
                s._data = JsonSerializer.Deserialize<FileData>(plain) ?? new();
            }
        }
        catch (Exception ex)
        {
            // File illeggibile (altro utente/PC): non lo si sovrascrive, lo si mette da parte
            App.Log(ex);
            try { File.Move(FilePath, FilePath + ".illeggibile-" + DateTime.Now.ToString("yyyyMMddHHmmss")); } catch { }
        }
        return s;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppSettings.Dir);
            var plain = JsonSerializer.SerializeToUtf8Bytes(_data);
            var enc = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
            CryptographicOperations.ZeroMemory(plain);
            var tmp = FilePath + ".tmp";
            File.WriteAllBytes(tmp, enc);
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex) { App.Log(ex); }
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ Siti

    public static string OriginOf(string url)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u) || (u.Scheme != "https" && u.Scheme != "http")) return "";
        return u.IsDefaultPort ? $"{u.Scheme}://{u.Host.ToLowerInvariant()}" : $"{u.Scheme}://{u.Host.ToLowerInvariant()}:{u.Port}";
    }

    public static string HostOf(string origin) => Uri.TryCreate(origin, UriKind.Absolute, out var u) ? u.Host : origin;

    /// <summary>Dominio principale (accounts.google.com → google.com, www.bbc.co.uk → bbc.co.uk).</summary>
    public static string BaseDomain(string host)
    {
        var p = host.ToLowerInvariant().Split('.');
        if (p.Length <= 2 || System.Net.IPAddress.TryParse(host, out _)) return host.ToLowerInvariant();
        int take = p[^2].Length <= 3 && p[^1].Length <= 2 && p.Length >= 3 ? 3 : 2; // co.uk, com.au…
        return string.Join('.', p[^take..]);
    }

    /// <summary>Accessi per una pagina: prima quelli del sito esatto, poi quelli dello stesso dominio (related).</summary>
    public List<(SavedLogin Login, bool Related)> For(string origin)
    {
        if (origin.Length == 0) return new();
        var host = HostOf(origin);
        var bd = BaseDomain(host);
        bool secure = origin.StartsWith("https://");
        return _data.Logins
            .Where(l => l.Origin == origin || (BaseDomain(l.Host) == bd && (secure || !l.Origin.StartsWith("https://"))))
            .Select(l => (l, l.Origin != origin))
            .OrderBy(x => x.Item2).ThenByDescending(x => x.l.LastUsed).ThenBy(x => x.l.Username)
            .ToList();
    }

    public SavedLogin? Get(string id) => _data.Logins.FirstOrDefault(l => l.Id == id);

    public SavedLogin? Find(string origin, string username) =>
        _data.Logins.FirstOrDefault(l => l.Origin == origin && string.Equals(l.Username, username, StringComparison.Ordinal));

    public bool IsNever(string origin) => _data.Never.Contains(origin);

    public void SetNever(string origin, bool never)
    {
        _data.Never.Remove(origin);
        if (never) _data.Never.Add(origin);
        Save();
    }

    public SavedLogin Add(string origin, string username, string password, string note = "")
    {
        var l = new SavedLogin { Origin = origin, Username = username, Password = password, Note = note };
        _data.Logins.Add(l);
        Save();
        return l;
    }

    public void Update(SavedLogin l, string origin, string username, string password, string note)
    {
        if (l.Password != password || l.Username != username || l.Origin != origin || l.Note != note) l.Modified = DateTime.Now;
        l.Origin = origin; l.Username = username; l.Password = password; l.Note = note;
        Save();
    }

    public void MarkUsed(SavedLogin l)
    {
        l.LastUsed = DateTime.Now;
        Save();
    }

    public void Remove(SavedLogin l)
    {
        _data.Logins.Remove(l);
        Save();
    }

    /// <summary>Aggiunge un accesso; se lo stesso sito e utente c'è già, aggiorna la password. Restituisce true se è nuovo o cambiato.</summary>
    bool Merge(string origin, string username, string password, string note, bool save)
    {
        if (origin.Length == 0 || password.Length == 0) return false;
        var old = Find(origin, username);
        if (old != null)
        {
            if (old.Password == password) return false;
            old.Password = password;
            old.Modified = DateTime.Now;
        }
        else _data.Logins.Add(new SavedLogin { Origin = origin, Username = username, Password = password, Note = note });
        if (save) Save();
        return true;
    }

    // ------------------------------------------------------------------ File CSV (formato di Chrome, Brave, Edge, Firefox, Bitwarden)

    public int ImportCsv(string path)
    {
        var rows = ParseCsv(File.ReadAllText(path));
        if (rows.Count < 2) return 0;
        var head = rows[0].Select(h => h.Trim().ToLowerInvariant()).ToList();
        int Col(params string[] names) => head.FindIndex(h => names.Contains(h));
        int cUrl = Col("url", "login_uri", "website", "web site", "origin"), cUser = Col("username", "login_username", "user", "login"),
            cPw = Col("password", "login_password"), cNote = Col("note", "notes"), cName = Col("name", "title");
        if (cUrl < 0 || cPw < 0) throw new InvalidDataException("Il file non ha le colonne \"url\" e \"password\".");
        int n = 0;
        foreach (var r in rows.Skip(1))
        {
            string F(int i) => i >= 0 && i < r.Count ? r[i] : "";
            var url = F(cUrl);
            if (!url.Contains("://")) url = "https://" + url;
            if (Merge(OriginOf(url), F(cUser), F(cPw), F(cNote), save: false)) n++;
        }
        Save();
        return n;
    }

    public void ExportCsv(string path)
    {
        var sb = new StringBuilder("name,url,username,password,note\r\n");
        static string Q(string s) => "\"" + s.Replace("\"", "\"\"") + "\"";
        foreach (var l in _data.Logins.OrderBy(l => l.Site))
            sb.Append(string.Join(',', Q(l.Site), Q(l.Origin + "/"), Q(l.Username), Q(l.Password), Q(l.Note))).Append("\r\n");
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }

    static List<List<string>> ParseCsv(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var f = new StringBuilder();
        bool q = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (q)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { f.Append('"'); i++; }
                else if (c == '"') q = false;
                else f.Append(c);
            }
            else if (c == '"') q = true;
            else if (c == ',') { row.Add(f.ToString()); f.Clear(); }
            else if (c == '\n' || c == '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(f.ToString()); f.Clear();
                if (row.Count > 1 || row[0].Length > 0) rows.Add(row);
                row = new();
            }
            else if (c != '﻿') f.Append(c);
        }
        row.Add(f.ToString());
        if (row.Count > 1 || row[0].Length > 0) rows.Add(row);
        return rows;
    }

    // ------------------------------------------------------------------ Password salvate dal motore (WebView2)

    /// <summary>
    /// Porta qui le password che il motore aveva salvato da solo (prima che LightWeb avesse il suo gestore).
    /// Sono cifrate con la chiave del profilo ("Local State"), a sua volta protetta da DPAPI. Si fa una volta sola.
    /// </summary>
    public int ImportFromEngine(string userDataFolder)
    {
        if (_data.ImportedEngine) return 0;
        int n = 0;
        try
        {
            var loginData = Path.Combine(userDataFolder, "EBWebView", "Default", "Login Data");
            var localState = Path.Combine(userDataFolder, "EBWebView", "Local State");
            if (File.Exists(loginData) && File.Exists(localState)) n = ImportChromiumLogins(loginData, localState);
        }
        catch (Exception ex) { App.Log(ex); }
        _data.ImportedEngine = true;
        Save();
        return n;
    }

    int ImportChromiumLogins(string loginData, string localState)
    {
        using var doc = JsonDocument.Parse(ReadShared(localState));
        var encKey = Convert.FromBase64String(doc.RootElement.GetProperty("os_crypt").GetProperty("encrypted_key").GetString()!);
        if (Encoding.ASCII.GetString(encKey, 0, 5) != "DPAPI") return 0;
        var key = ProtectedData.Unprotect(encKey[5..], null, DataProtectionScope.CurrentUser);

        var tmp = Path.Combine(Path.GetTempPath(), $"lightweb-logins-{Guid.NewGuid():N}.db");
        int n = 0;
        try
        {
            using (var input = new FileStream(loginData, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var output = File.Create(tmp)) input.CopyTo(output);
            using var c = new SqliteConnection($"Data Source={tmp};Mode=ReadOnly;Pooling=False");
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT origin_url, username_value, password_value FROM logins WHERE blacklisted_by_user = 0";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var blob = (byte[])r[2];
                var pw = DecryptChromium(blob, key);
                if (pw != null && Merge(OriginOf(r.GetString(0)), r.IsDBNull(1) ? "" : r.GetString(1), pw, "", save: false)) n++;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            SqliteConnection.ClearAllPools();
            try { File.Delete(tmp); } catch { }
        }
        return n;
    }

    static string? DecryptChromium(byte[] blob, byte[] key)
    {
        try
        {
            if (blob.Length > 3 + 12 + 16 && blob[0] == 'v' && blob[1] == '1' && blob[2] == '0')
            {
                var nonce = blob.AsSpan(3, 12);
                var tag = blob.AsSpan(blob.Length - 16);
                var cipher = blob.AsSpan(15, blob.Length - 15 - 16);
                var plain = new byte[cipher.Length];
                using var aes = new AesGcm(key, 16);
                aes.Decrypt(nonce, cipher, tag, plain);
                return Encoding.UTF8.GetString(plain);
            }
            // Formato vecchio: DPAPI diretto
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(blob, null, DataProtectionScope.CurrentUser));
        }
        catch { return null; }
    }

    static string ReadShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs);
        return sr.ReadToEnd();
    }

    // ------------------------------------------------------------------ Generatore e controllo

    public static string Generate(int length = 16)
    {
        const string lower = "abcdefghijkmnpqrstuvwxyz", upper = "ABCDEFGHJKLMNPQRSTUVWXYZ", digits = "23456789", sym = "-_!@#$%*?";
        const string all = lower + upper + digits + sym;
        while (true)
        {
            var pw = new string(Enumerable.Range(0, length).Select(_ => all[RandomNumberGenerator.GetInt32(all.Length)]).ToArray());
            if (new[] { lower, upper, digits, sym }.All(g => pw.Any(g.Contains))) return pw;
        }
    }

    static readonly HashSet<string> Common = new(StringComparer.OrdinalIgnoreCase)
    {
        "password", "123456", "12345678", "123456789", "qwerty", "abc123", "111111", "password1", "iloveyou", "admin",
        "welcome", "letmein", "monkey", "dragon", "football", "juventus", "napoli", "milan", "inter", "ciao", "ciao123",
        "amore", "qwertyuiop", "asdfghjkl", "000000", "1234567890", "passw0rd", "superman", "sole", "francesco", "andrea",
    };

    /// <summary>Password debole: corta, di un solo tipo di caratteri o tra le più usate.</summary>
    public static bool IsWeak(string pw)
    {
        if (pw.Length < 8 || Common.Contains(pw)) return true;
        int kinds = (pw.Any(char.IsLower) ? 1 : 0) + (pw.Any(char.IsUpper) ? 1 : 0) + (pw.Any(char.IsDigit) ? 1 : 0) + (pw.Any(c => !char.IsLetterOrDigit(c)) ? 1 : 0);
        return pw.Length < 12 ? kinds < 3 : kinds < 2;
    }

    /// <summary>
    /// Quante volte la password compare nelle violazioni note (Have I Been Pwned). Si inviano solo i primi
    /// 5 caratteri dell'impronta SHA-1: né la password né l'impronta completa escono dal PC.
    /// </summary>
    public static async Task<int> PwnedCount(HttpClient http, string pw)
    {
        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(pw)));
        var body = await http.GetStringAsync("https://api.pwnedpasswords.com/range/" + hash[..5]);
        foreach (var line in body.Split('\n'))
        {
            var parts = line.Trim().Split(':');
            if (parts.Length == 2 && parts[0].Equals(hash[5..], StringComparison.OrdinalIgnoreCase)) return int.TryParse(parts[1], out var n) ? n : 1;
        }
        return 0;
    }
}
