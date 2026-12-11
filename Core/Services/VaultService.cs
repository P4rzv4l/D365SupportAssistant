// =============================================================================
//  Core/Services/VaultService.cs
//
//  Cofre de credenciais com criptografia AES-256-GCM.
//
//  Segurança:
//   • Chave derivada via PBKDF2-HMAC-SHA256 (310 000 iterações)
//   • Cada campo sensível criptografado com AES-256-GCM + nonce único
//   • Senha mestre nunca armazenada em texto claro (apenas hash PBKDF2)
//   • Vault bloqueado por padrão; chave zerada ao bloquear
// =============================================================================

using D365Assistant.Core.Models.Vault;
using Microsoft.Data.Sqlite;
using Serilog;
using System.Security.Cryptography;
using System.Text;

namespace D365Assistant.Core.Services;

public class VaultService : IDisposable
{
    // ── Configuração de criptografia ──────────────────────────────────────────
    private const int Pbkdf2Iterations = 310_000;
    private const int SaltLen = 32;
    private const int KeyLen = 32;    // AES-256
    private const int NonceLen = 12;    // AES-GCM nonce
    private const int TagLen = 16;    // AES-GCM tag

    // ── Estado interno ────────────────────────────────────────────────────────
    private readonly string _dbPath;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private byte[]? _key;   // null = bloqueado

    public bool IsUnlocked => _key is not null;
    public bool HasMaster => CheckHasMaster();

    public VaultService(string dbPath)
    {
        _dbPath = dbPath;
        EnsureSchema();
        Log.Information("VaultService inicializado | db={Path}", dbPath);
    }

    // ── Senha mestre ──────────────────────────────────────────────────────────

    public void SetupMaster(string password)
    {
        if (HasMaster)
            throw new InvalidOperationException("Senha mestre já configurada.");
        if (password.Length < 8)
            throw new ArgumentException("Mínimo de 8 caracteres.");

        var pwdSalt = RandomBytes(SaltLen);
        var kdfSalt = RandomBytes(SaltLen);
        var pwdHash = HashPassword(password, pwdSalt);

        using var conn = OpenConn();
        conn.Execute(
            "INSERT INTO vault_master (pwd_hash, pwd_salt, kdf_salt, created_at) VALUES (@h,@ps,@ks,@ca)",
            new { h = pwdHash, ps = HexEncode(pwdSalt), ks = HexEncode(kdfSalt), ca = UtcNow() });

        _key = DeriveKey(password, kdfSalt);
        Log.Information("Vault: senha mestre configurada.");
    }

    public void Unlock(string password)
    {
        using var conn = OpenConn();
        var row = conn.QueryOne(
            "SELECT pwd_hash, pwd_salt, kdf_salt FROM vault_master LIMIT 1");

        if (row is null)
            throw new InvalidOperationException("Vault não configurado.");

        var pwdSalt = HexDecode((string)row["pwd_salt"]);
        var kdfSalt = HexDecode((string)row["kdf_salt"]);
        var expected = HashPassword(password, pwdSalt);

        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(expected),
                Encoding.UTF8.GetBytes((string)row["pwd_hash"])))
            throw new WrongPasswordException();

        _key = DeriveKey(password, kdfSalt);
        Log.Information("Vault desbloqueado.");
    }

    public void Lock()
    {
        if (_key is not null)
        {
            CryptographicOperations.ZeroMemory(_key);
            _key = null;
        }
        Log.Information("Vault bloqueado.");
    }

    // ── Clientes ──────────────────────────────────────────────────────────────

    public int AddClient(string name, string crmUrl = "", string notes = "", string color = "#1A6CF5")
    {
        using var conn = OpenConn();
        return conn.ExecuteScalar<int>(
            "INSERT INTO vault_clients (name,crm_url,notes,color,created_at,updated_at) VALUES (@n,@u,@no,@c,@ca,@ca); SELECT last_insert_rowid();",
            new { n = name, u = crmUrl, no = notes, c = color, ca = UtcNow() });
    }

    public void UpdateClient(int id, string name, string crmUrl = "", string notes = "", string color = "#1A6CF5")
    {
        using var conn = OpenConn();
        conn.Execute(
            "UPDATE vault_clients SET name=@n,crm_url=@u,notes=@no,color=@c,updated_at=@ua WHERE id=@id",
            new { n = name, u = crmUrl, no = notes, c = color, ua = UtcNow(), id });
    }

    public void DeleteClient(int id)
    {
        using var conn = OpenConn();
        conn.Execute("DELETE FROM vault_clients WHERE id=@id", new { id });
    }

    public List<VaultClient> ListClients()
    {
        using var conn = OpenConn();
        return conn.Query(
            "SELECT id,name,crm_url,notes,color,created_at,updated_at FROM vault_clients ORDER BY name COLLATE NOCASE",
            MapClient);
    }

    public VaultClient? GetClient(int id)
    {
        using var conn = OpenConn();
        var row = conn.QueryOne("SELECT id,name,crm_url,notes,color,created_at,updated_at FROM vault_clients WHERE id=@id", new { id });
        return row is null ? null : MapClient(row);
    }

    // ── Credenciais ───────────────────────────────────────────────────────────

    public int AddCredential(int clientId, string label, string username = "",
                             string password = "", string extra = "", string notes = "")
    {
        RequireUnlock();
        using var conn = OpenConn();
        return conn.ExecuteScalar<int>(
            "INSERT INTO vault_credentials (client_id,label,username,password,extra,notes,created_at,updated_at) VALUES (@cid,@l,@u,@p,@e,@n,@ca,@ca); SELECT last_insert_rowid();",
            new { cid = clientId, l = label, u = Enc(username), p = Enc(password), e = Enc(extra), n = notes, ca = UtcNow() });
    }

    public void UpdateCredential(int id, string label, string username = "",
                                 string password = "", string extra = "", string notes = "")
    {
        RequireUnlock();
        using var conn = OpenConn();
        conn.Execute(
            "UPDATE vault_credentials SET label=@l,username=@u,password=@p,extra=@e,notes=@n,updated_at=@ua WHERE id=@id",
            new { l = label, u = Enc(username), p = Enc(password), e = Enc(extra), n = notes, ua = UtcNow(), id });
    }

    public void DeleteCredential(int id)
    {
        using var conn = OpenConn();
        conn.Execute("DELETE FROM vault_credentials WHERE id=@id", new { id });
    }

    public List<VaultCredential> GetCredentials(int clientId)
    {
        RequireUnlock();
        using var conn = OpenConn();
        var rows = conn.Query(
            "SELECT id,client_id,label,username,password,extra,notes,created_at,updated_at FROM vault_credentials WHERE client_id=@cid ORDER BY label",
            r => new VaultCredential
            {
                Id = (int)(long)r["id"],
                ClientId = (int)(long)r["client_id"],
                Label = (string)r["label"],
                Username = Dec((string)r["username"]),
                Password = Dec((string)r["password"]),
                Extra = Dec((string)r["extra"]),
                Notes = (string)r["notes"],
                CreatedAt = (string)r["created_at"],
                UpdatedAt = (string)r["updated_at"],
            },
            new { cid = clientId });
        return rows;
    }

    // ── Links ─────────────────────────────────────────────────────────────────

    public int AddLink(int clientId, string envName, string url = "",
                       string username = "", string password = "", string notes = "")
    {
        RequireUnlock();
        using var conn = OpenConn();
        return conn.ExecuteScalar<int>(
            "INSERT INTO vault_links (client_id,env_name,url,username,password,notes,created_at) VALUES (@cid,@en,@u,@un,@p,@n,@ca); SELECT last_insert_rowid();",
            new { cid = clientId, en = envName, u = url, un = Enc(username), p = Enc(password), n = notes, ca = UtcNow() });
    }

    public void UpdateLink(int id, string envName, string url = "",
                           string username = "", string password = "", string notes = "")
    {
        RequireUnlock();
        using var conn = OpenConn();
        conn.Execute(
            "UPDATE vault_links SET env_name=@en,url=@u,username=@un,password=@p,notes=@n WHERE id=@id",
            new { en = envName, u = url, un = Enc(username), p = Enc(password), n = notes, id });
    }

    public void DeleteLink(int id)
    {
        using var conn = OpenConn();
        conn.Execute("DELETE FROM vault_links WHERE id=@id", new { id });
    }

    public List<VaultLink> GetLinks(int clientId)
    {
        RequireUnlock();
        using var conn = OpenConn();
        return conn.Query(
            "SELECT id,client_id,env_name,url,username,password,notes,created_at FROM vault_links WHERE client_id=@cid ORDER BY env_name",
            r => new VaultLink
            {
                Id = (int)(long)r["id"],
                ClientId = (int)(long)r["client_id"],
                EnvName = (string)r["env_name"],
                Url = (string)r["url"],
                Username = Dec((string)r["username"]),
                Password = Dec((string)r["password"]),
                Notes = (string)r["notes"],
                CreatedAt = (string)r["created_at"],
            },
            new { cid = clientId });
    }

    // ── Snippets e notas (aba Snippets do cliente) ────────────────────────────

    public int SaveSnippet(VaultSnippet s)
    {
        RequireUnlock();
        using var conn = OpenConn();
        var p = new { id = s.Id, cid = s.ClientId, en = s.EnvName, k = s.Kind, t = s.Title, c = Enc(s.Content), ua = UtcNow() };
        if (s.Id > 0)
        {
            conn.Execute("UPDATE vault_snippets SET env_name=@en,kind=@k,title=@t,content=@c,updated_at=@ua WHERE id=@id", p);
            return s.Id;
        }
        return conn.ExecuteScalar<int>(
            "INSERT INTO vault_snippets (client_id,env_name,kind,title,content,updated_at) VALUES (@cid,@en,@k,@t,@c,@ua); SELECT last_insert_rowid();", p);
    }

    public void DeleteSnippet(int id)
    {
        using var conn = OpenConn();
        conn.Execute("DELETE FROM vault_snippets WHERE id=@id", new { id });
    }

    public List<VaultSnippet> GetSnippets(int clientId)
    {
        RequireUnlock();
        using var conn = OpenConn();
        return conn.Query(
            "SELECT id,client_id,env_name,kind,title,content,updated_at FROM vault_snippets WHERE client_id=@cid ORDER BY env_name, title COLLATE NOCASE",
            r => new VaultSnippet
            {
                Id = (int)(long)r["id"],
                ClientId = (int)(long)r["client_id"],
                EnvName = (string)r["env_name"],
                Kind = (string)r["kind"],
                Title = (string)r["title"],
                Content = Dec((string)r["content"]),
                UpdatedAt = (string)r["updated_at"],
            },
            new { cid = clientId });
    }

    // ── Conexões (aba Conexões do cliente) ────────────────────────────────────

    public int SaveConnection(VaultConnection c)
    {
        RequireUnlock();
        using var conn = OpenConn();
        var p = new
        {
            id = c.Id, cid = c.ClientId, n = c.Name, en = c.EnvName, u = c.Url.Trim(), at = c.AuthType,
            ap = c.AppId, ru = c.RedirectUri, ti = c.TenantId, un = Enc(c.Username), s = Enc(c.Secret),
            no = c.Notes, ua = UtcNow(),
        };
        if (c.Id > 0)
        {
            conn.Execute("""
                UPDATE vault_connections SET name=@n,env_name=@en,url=@u,auth_type=@at,app_id=@ap,redirect_uri=@ru,
                       tenant_id=@ti,username=@un,secret=@s,notes=@no,updated_at=@ua WHERE id=@id
                """, p);
            return c.Id;
        }
        return conn.ExecuteScalar<int>("""
            INSERT INTO vault_connections (client_id,name,env_name,url,auth_type,app_id,redirect_uri,tenant_id,username,secret,notes,created_at,updated_at)
            VALUES (@cid,@n,@en,@u,@at,@ap,@ru,@ti,@un,@s,@no,@ua,@ua); SELECT last_insert_rowid();
            """, p);
    }

    public void DeleteConnection(int id)
    {
        using var conn = OpenConn();
        conn.Execute("DELETE FROM vault_connections WHERE id=@id", new { id });
    }

    /// <summary>Marca a conexão como a usada para a URL dela (vence as outras da mesma URL).</summary>
    public void MarkConnectionUsed(int id)
    {
        using var conn = OpenConn();
        conn.Execute("UPDATE vault_connections SET last_used_at=@t WHERE id=@id", new { t = UtcNow(), id });
    }

    public List<VaultConnection> GetConnections(int clientId)
    {
        RequireUnlock();
        using var conn = OpenConn();
        return conn.Query(ConnSelect + " WHERE client_id=@cid ORDER BY env_name, name COLLATE NOCASE", MapConnection, new { cid = clientId });
    }

    /// <summary>
    /// Conexão salva para a URL (a última usada, se houver várias). Null com o Cofre bloqueado:
    /// nesse caso as ferramentas usam o login interativo padrão.
    /// </summary>
    public VaultConnection? FindConnectionByUrl(string url)
    {
        if (!IsUnlocked) return null;
        var key = url.Trim().TrimEnd('/');
        using var conn = OpenConn();
        return conn.Query(ConnSelect + " WHERE rtrim(lower(url),'/')=lower(@u) ORDER BY last_used_at DESC, id LIMIT 1",
                          MapConnection, new { u = key }).FirstOrDefault();
    }

    private const string ConnSelect =
        "SELECT id,client_id,name,env_name,url,auth_type,app_id,redirect_uri,tenant_id,username,secret,notes,last_used_at FROM vault_connections";

    private VaultConnection MapConnection(Dictionary<string, object> r) => new()
    {
        Id = (int)(long)r["id"],
        ClientId = (int)(long)r["client_id"],
        Name = (string)r["name"],
        EnvName = (string)r["env_name"],
        Url = (string)r["url"],
        AuthType = (string)r["auth_type"],
        AppId = (string)r["app_id"],
        RedirectUri = (string)r["redirect_uri"],
        TenantId = (string)r["tenant_id"],
        Username = Dec((string)r["username"]),
        Secret = Dec((string)r["secret"]),
        Notes = (string)r["notes"],
        LastUsedAt = (string)r["last_used_at"],
    };

    // ── Criptografia AES-256-GCM ──────────────────────────────────────────────

    private string Enc(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext)) return "";

        var nonce = RandomBytes(NonceLen);
        var tag = new byte[TagLen];
        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var cipher = new byte[plainBytes.Length];

        using var aes = new AesGcm(_key!, TagLen);
        aes.Encrypt(nonce, plainBytes, cipher, tag);

        // Formato: nonce(12) | tag(16) | cipher
        var combined = new byte[NonceLen + TagLen + cipher.Length];
        nonce.CopyTo(combined, 0);
        tag.CopyTo(combined, NonceLen);
        cipher.CopyTo(combined, NonceLen + TagLen);

        return Convert.ToBase64String(combined);
    }

    private string Dec(string ciphertext)
    {
        if (string.IsNullOrEmpty(ciphertext)) return "";

        try
        {
            var combined = Convert.FromBase64String(ciphertext);
            var nonce = combined[..NonceLen];
            var tag = combined[NonceLen..(NonceLen + TagLen)];
            var cipher = combined[(NonceLen + TagLen)..];
            var plain = new byte[cipher.Length];

            using var aes = new AesGcm(_key!, TagLen);
            aes.Decrypt(nonce, cipher, tag, plain);
            return Encoding.UTF8.GetString(plain);
        }
        catch
        {
            return "⚠ Erro ao descriptografar";
        }
    }

    // ── PBKDF2 ────────────────────────────────────────────────────────────────

    private static byte[] DeriveKey(string password, byte[] salt)
        => Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password),
            salt,
            Pbkdf2Iterations,
            HashAlgorithmName.SHA256,
            KeyLen);

    private static string HashPassword(string password, byte[] salt)
        => HexEncode(Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password),
            salt,
            Pbkdf2Iterations,
            HashAlgorithmName.SHA256,
            32));

    // ── Schema ────────────────────────────────────────────────────────────────

    private void EnsureSchema()
    {
        using var conn = OpenConn();
        conn.Execute("""
            CREATE TABLE IF NOT EXISTS vault_master (
                id         INTEGER PRIMARY KEY,
                pwd_hash   TEXT NOT NULL,
                pwd_salt   TEXT NOT NULL,
                kdf_salt   TEXT NOT NULL,
                created_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS vault_clients (
                id         INTEGER PRIMARY KEY AUTOINCREMENT,
                name       TEXT NOT NULL,
                crm_url    TEXT DEFAULT '',
                notes      TEXT DEFAULT '',
                color      TEXT DEFAULT '#1A6CF5',
                created_at TEXT NOT NULL DEFAULT (datetime('now')),
                updated_at TEXT NOT NULL DEFAULT (datetime('now'))
            );
            CREATE TABLE IF NOT EXISTS vault_credentials (
                id         INTEGER PRIMARY KEY AUTOINCREMENT,
                client_id  INTEGER NOT NULL REFERENCES vault_clients(id) ON DELETE CASCADE,
                label      TEXT NOT NULL,
                username   TEXT DEFAULT '',
                password   TEXT DEFAULT '',
                extra      TEXT DEFAULT '',
                notes      TEXT DEFAULT '',
                created_at TEXT NOT NULL DEFAULT (datetime('now')),
                updated_at TEXT NOT NULL DEFAULT (datetime('now'))
            );
            CREATE TABLE IF NOT EXISTS vault_links (
                id         INTEGER PRIMARY KEY AUTOINCREMENT,
                client_id  INTEGER NOT NULL REFERENCES vault_clients(id) ON DELETE CASCADE,
                env_name   TEXT NOT NULL,
                url        TEXT DEFAULT '',
                username   TEXT DEFAULT '',
                password   TEXT DEFAULT '',
                notes      TEXT DEFAULT '',
                created_at TEXT NOT NULL DEFAULT (datetime('now'))
            );
            CREATE TABLE IF NOT EXISTS vault_connections (
                id           INTEGER PRIMARY KEY AUTOINCREMENT,
                client_id    INTEGER NOT NULL REFERENCES vault_clients(id) ON DELETE CASCADE,
                name         TEXT NOT NULL DEFAULT '',
                env_name     TEXT NOT NULL DEFAULT 'DEV',
                url          TEXT NOT NULL DEFAULT '',
                auth_type    TEXT NOT NULL DEFAULT 'OAuth',
                app_id       TEXT NOT NULL DEFAULT '',
                redirect_uri TEXT NOT NULL DEFAULT '',
                tenant_id    TEXT NOT NULL DEFAULT '',
                username     TEXT NOT NULL DEFAULT '',
                secret       TEXT NOT NULL DEFAULT '',
                notes        TEXT NOT NULL DEFAULT '',
                last_used_at TEXT NOT NULL DEFAULT '',
                created_at   TEXT NOT NULL DEFAULT (datetime('now')),
                updated_at   TEXT NOT NULL DEFAULT (datetime('now'))
            );
            CREATE TABLE IF NOT EXISTS vault_snippets (
                id         INTEGER PRIMARY KEY AUTOINCREMENT,
                client_id  INTEGER NOT NULL REFERENCES vault_clients(id) ON DELETE CASCADE,
                env_name   TEXT NOT NULL DEFAULT 'Geral',
                kind       TEXT NOT NULL DEFAULT 'Nota',
                title      TEXT NOT NULL DEFAULT '',
                content    TEXT NOT NULL DEFAULT '',
                updated_at TEXT NOT NULL DEFAULT (datetime('now'))
            );
            CREATE INDEX IF NOT EXISTS idx_vs_client ON vault_snippets(client_id);
            CREATE INDEX IF NOT EXISTS idx_vcn_client ON vault_connections(client_id);
            CREATE INDEX IF NOT EXISTS idx_vc_client ON vault_credentials(client_id);
            CREATE INDEX IF NOT EXISTS idx_vl_client ON vault_links(client_id);
            PRAGMA journal_mode=WAL;
            """);

        // Limpa credenciais/links órfãos deixados por versões em que o CASCADE não rodava.
        conn.Execute("""
            DELETE FROM vault_credentials WHERE client_id NOT IN (SELECT id FROM vault_clients);
            DELETE FROM vault_links       WHERE client_id NOT IN (SELECT id FROM vault_clients);
            DELETE FROM vault_connections WHERE client_id NOT IN (SELECT id FROM vault_clients);
            DELETE FROM vault_snippets    WHERE client_id NOT IN (SELECT id FROM vault_clients);
            """);
    }

    private bool CheckHasMaster()
    {
        using var conn = OpenConn();
        return conn.QueryOne("SELECT 1 FROM vault_master LIMIT 1") is not null;
    }

    // ── Helpers ───────────────────────────────────────────────────────────────

    private void RequireUnlock()
    {
        if (!IsUnlocked) throw new VaultLockedException();
    }

    private static byte[] RandomBytes(int len) { var b = new byte[len]; RandomNumberGenerator.Fill(b); return b; }
    private static string HexEncode(byte[] b) => Convert.ToHexString(b).ToLower();
    private static byte[] HexDecode(string s) => Convert.FromHexString(s);
    private static string UtcNow() => DateTime.UtcNow.ToString("o");

    private static VaultClient MapClient(Dictionary<string, object> r) => new()
    {
        Id = (int)(long)r["id"],
        Name = (string)r["name"],
        CrmUrl = (string)(r["crm_url"] ?? ""),
        Notes = (string)(r["notes"] ?? ""),
        Color = (string)(r["color"] ?? "#1A6CF5"),
        CreatedAt = (string)(r["created_at"] ?? ""),
        UpdatedAt = (string)(r["updated_at"] ?? ""),
    };

    // ── SQLite micro-ORM ──────────────────────────────────────────────────────

    private SimpleConn OpenConn() => new(_dbPath);

    private class SimpleConn(string path) : IDisposable
    {
        // Foreign Keys=True liga o PRAGMA em toda conexão (senão o ON DELETE CASCADE não roda)
        private readonly SqliteConnection _conn = new($"Data Source={path};Foreign Keys=True");

        private SqliteConnection Open() { if (_conn.State != System.Data.ConnectionState.Open) _conn.Open(); return _conn; }

        public void Execute(string sql, object? p = null)
        {
            using var cmd = Open().CreateCommand();
            cmd.CommandText = sql;
            BindParams(cmd, p);
            cmd.ExecuteNonQuery();
        }

        public T ExecuteScalar<T>(string sql, object? p = null)
        {
            using var cmd = Open().CreateCommand();
            cmd.CommandText = sql;
            BindParams(cmd, p);
            return (T)Convert.ChangeType(cmd.ExecuteScalar()!, typeof(T));
        }

        public Dictionary<string, object>? QueryOne(string sql, object? p = null)
        {
            using var cmd = Open().CreateCommand();
            cmd.CommandText = sql;
            BindParams(cmd, p);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return null;
            var d = new Dictionary<string, object>();
            for (int i = 0; i < reader.FieldCount; i++)
                d[reader.GetName(i)] = reader.GetValue(i);
            return d;
        }

        public List<T> Query<T>(string sql, Func<Dictionary<string, object>, T> map, object? p = null)
        {
            using var cmd = Open().CreateCommand();
            cmd.CommandText = sql;
            BindParams(cmd, p);
            using var reader = cmd.ExecuteReader();
            var result = new List<T>();
            while (reader.Read())
            {
                var d = new Dictionary<string, object>();
                for (int i = 0; i < reader.FieldCount; i++)
                    d[reader.GetName(i)] = reader.GetValue(i) ?? "";
                result.Add(map(d));
            }
            return result;
        }

        private static void BindParams(SqliteCommand cmd, object? p)
        {
            if (p is null) return;
            foreach (var prop in p.GetType().GetProperties())
                cmd.Parameters.AddWithValue("@" + prop.Name, prop.GetValue(p) ?? DBNull.Value);
        }

        public void Dispose() => _conn.Dispose();
    }

    public void Dispose()
    {
        Lock();
        _lock.Dispose();
    }
}